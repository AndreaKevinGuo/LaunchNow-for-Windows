using System;
using System.Runtime.InteropServices;
using LaunchNow.Helpers;
using LaunchNow.Models;
using LaunchNow.Native;
using LaunchNow.Services;
using Microsoft.UI.Composition;
using Microsoft.UI.Input;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.Foundation;
using Windows.UI.Core;
using WinRT.Interop;

namespace LaunchNow.Views;

public sealed partial class MainWindow : Window
{
    private const nuint SubclassId = 0x4C4E01;
    private const int ResizeBorderPx = 8;

    private enum GlobalDragSurface
    {
        None,
        OuterGrid,
        InsideFolder
    }

    private readonly nint _hwnd;
    private readonly AppWindow _appWindow;
    private readonly LaunchpadStore _store;
    private readonly WindowBackdropHelper _backdropHelper;
    private readonly WindowModeHelper _modeHelper;
    private readonly SystemTrayService _trayService;
    private readonly PageScrollController _scrollController = new();
    private readonly Win32Interop.SUBCLASSPROC _subclassProc;
    private readonly Win32Interop.WINEVENTPROC _winEventProc;
    private readonly uint _toggleMessageId;
    private readonly DispatcherTimer _idleMemoryTrimTimer;
    private readonly DispatcherTimer _deactivationCheckTimer;
    private readonly DispatcherTimer _foregroundWatchdogTimer;
    private readonly DispatcherTimer _taskbarMouseUpTimer;

    private nint _foregroundWinEventHook;
    private nint _foregroundHwndAtShow;
    private bool _hasEverHeldForegroundThisShow;
    private DropShadow? _windowAmbientShadow;
    private DropShadow? _windowContactShadow;

    private bool _isShown;
    private bool _isHiding;
    private bool _isAnimatingTransition;
    private int _transitionGeneration;
    private bool _waitingForShowFirstFrame;
    private EventHandler<object>? _showFirstFrameHandler;
    private DispatcherTimer? _showFirstFrameFallbackTimer;
    private bool _backdropDirty = true;
    private bool _suspendAutoHide;
    private bool _isQuitting;
    private DateTime _lastShowUtc = DateTime.MinValue;
    private DateTime _lastToggleUtc = DateTime.MinValue;

    // Taskbar pinned-icon & system-tray toggle coordination (prevents focus-loss auto-hide from
    // fighting with the immediately following WM_LBUTTONUP / second-instance toggle signal!)
    private long _lastTaskbarAutoHideTick64;
    private long _lastTaskbarClickEndTick64;
    private long _taskbarMouseUpWatchStartTick64;
    private long _lastExternalToggleTick64;
    private bool _suppressNextTrayClickShow;

    // Unified cross-surface drag handoff state (Grid <-> Folder seamless continuous drag!)
    private GlobalDragSurface _globalDragSurface = GlobalDragSurface.None;
    private AppItem? _globalDragApp;
    private FolderItem? _globalDragFolder;
    private bool _globalDragFolderWasSpringCreated;
    private LaunchpadTileControl? _globalDragPreview;
    private Pointer? _globalDragPointer;
    private double _globalDragTileW;
    private double _globalDragTileH;
    private Point _lastGlobalDragPosInRoot;

    public MainWindow(bool startHiddenInBackground)
    {
        InitializeComponent();

        _hwnd = WindowNative.GetWindowHandle(this);
        var windowId = Microsoft.UI.Win32Interop.GetWindowIdFromWindow(_hwnd);
        _appWindow = AppWindow.GetFromWindowId(windowId);

        _store = new LaunchpadStore(DispatcherQueue);
        _backdropHelper = new WindowBackdropHelper(this, _hwnd, RoundedBackdropElement);
        _modeHelper = new WindowModeHelper(_hwnd, _appWindow);
        _trayService = new SystemTrayService
        {
            GetIsFullscreen = () => _store.Settings.IsFullscreenMode,
            Localize = key => LocalizationService.Instance[key]
        };

        _toggleMessageId = Win32Interop.RegisterWindowMessageW(Program.ToggleWindowMessageName);
        if (_toggleMessageId != 0)
        {
            Win32Interop.ChangeWindowMessageFilterEx(_hwnd, _toggleMessageId, Win32Interop.MSGFLT_ALLOW, nint.Zero);
        }
        _subclassProc = WindowSubclassProc;
        _winEventProc = OnSystemForegroundChanged;
        Win32Interop.SetWindowSubclass(_hwnd, _subclassProc, SubclassId, 0);
        _scrollController.RegisterRawInput(_hwnd);

        _idleMemoryTrimTimer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(2) };
        _idleMemoryTrimTimer.Tick += (_, _) =>
        {
            _idleMemoryTrimTimer.Stop();
            if (!_isShown && !_isQuitting)
            {
                // Keep Pages 0 & 1 tiles and bitmaps warm so reopening LaunchNow and swiping to page 2
                // stay instant with zero rebuild stutter. Never call K32EmptyWorkingSet here: purging the
                // working set forces thousands of page faults on the next wake-up and stalls animations.
                var (keepPaths, evictedPages) = Launchpad.UnloadOffscreenPagesForBackground();
                int evictedBitmaps = _store.IconCache.TrimMemoryCache(keepPaths);
                if (evictedPages > 0 || evictedBitmaps > 0)
                {
                    GC.Collect(2, GCCollectionMode.Optimized, blocking: false);
                }
            }
        };

        _deactivationCheckTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(35) };
        _deactivationCheckTimer.Tick += (_, _) =>
        {
            _deactivationCheckTimer.Stop();
            CheckDeactivationAndAutoHide();
        };

        // Runs ONLY while LaunchNow is visible (0% CPU when hidden): catches any case where
        // LaunchNow was topmost-inactive and the user interacted with another application!
        _foregroundWatchdogTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(140) };
        _foregroundWatchdogTimer.Tick += (_, _) => CheckDeactivationAndAutoHide();

        // Runs ONLY during the brief mouse-down -> mouse-up duration of a Taskbar click that triggered
        // auto-hide, so even a slow press-and-hold on a pinned Taskbar icon stays hidden cleanly.
        _taskbarMouseUpTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(16) };
        _taskbarMouseUpTimer.Tick += (_, _) =>
        {
            long now = Environment.TickCount64;
            _lastTaskbarClickEndTick64 = now;
            if (!Win32Interop.IsLeftMouseButtonDown() || (now - _taskbarMouseUpWatchStartTick64) >= 3000)
            {
                _taskbarMouseUpTimer.Stop();
            }
        };

        WireComponents();
        ApplyBackdropAndFrame();
        RegisterHotkeyAndNotifySettings();

        _modeHelper.ApplyModeGeometry(
            _store.Settings.IsFullscreenMode,
            _store.Settings,
            useCursorMonitor: true);

        _trayService.Initialize("LaunchNow", initiallyVisible: _store.Settings.ShowTrayIcon);

        _appWindow.Closing += (_, args) =>
        {
            if (!_isQuitting)
            {
                args.Cancel = true;
                HideLaunchpad(animate: true);
            }
        };

        _appWindow.Changed += OnAppWindowChanged;

        Activated += (_, args) =>
        {
            if (args.WindowActivationState == WindowActivationState.Deactivated)
            {
                ScheduleDeactivationCheck();
            }
        };

        RootHost.ActualThemeChanged += (_, _) => ApplyBackdropAndFrame();

        _ = InitializeStoreAsync(startHiddenInBackground);
    }

    private void WireComponents()
    {
        Launchpad.Initialize(_store, _scrollController);
        FolderModal.Initialize(_store);
        SettingsModal.Initialize(_store, _hwnd);

        Launchpad.RequestDismissWindow += () => HideLaunchpad(animate: true);
        Launchpad.RequestLaunchApp += LaunchAppAndDismiss;
        Launchpad.RequestOpenFolder += OpenFolderOverlay;
        Launchpad.RequestOpenSettings += OpenSettingsOverlay;
        Launchpad.SpringOpenFolderRequested += OnSpringOpenFolderDuringDrag;
        Launchpad.SpringCreateAndOpenFolderRequested += OnSpringCreateAndOpenFolderDuringDrag;
        Launchpad.AltLockModeChanged += active =>
        {
            if (_globalDragPreview is not null) _globalDragPreview.ShowLockBadge = active;
        };

        FolderModal.DragStartedInFolder += OnDragStartedInFolder;
        FolderModal.Closing += () =>
        {
            _store.OpenFolder = null;
            Launchpad.SetFolderDimmed(false);
        };
        FolderModal.Closed += () =>
        {
            _store.OpenFolder = null;
            Launchpad.SetFolderDimmed(false);
            if (_globalDragSurface == GlobalDragSurface.None)
            {
                DispatcherQueue.TryEnqueue(RestoreActiveFocusAfterOverlay);
            }
        };
        FolderModal.RequestLaunchApp += LaunchAppAndDismiss;

        SettingsModal.Closing += () =>
        {
            _store.IsSettingsOpen = false;
        };
        SettingsModal.Closed += () =>
        {
            _store.IsSettingsOpen = false;
            DispatcherQueue.TryEnqueue(RestoreActiveFocusAfterOverlay);
        };
        SettingsModal.ShowWelcomeRequested += () =>
        {
            _store.IsSettingsOpen = false;
            _store.IsWelcomeOpen = true;
            WelcomeModal.Open();
        };
        SettingsModal.QuitRequested += QuitApplication;
        SettingsModal.HotkeyRecordingChanged += recording =>
        {
            if (recording) _modeHelper.UnregisterGlobalHotkey();
            else RegisterHotkeyAndNotifySettings();
        };
        SettingsModal.PickerActiveChanged += active =>
        {
            _suspendAutoHide = active;
            if (!active && _isShown)
            {
                Win32Interop.ForceForegroundWindow(_hwnd);
            }
        };

        WelcomeModal.Closing += () =>
        {
            _store.IsWelcomeOpen = false;
        };
        WelcomeModal.Closed += () =>
        {
            _store.IsWelcomeOpen = false;
            DispatcherQueue.TryEnqueue(RestoreActiveFocusAfterOverlay);
        };

        _store.WindowModeChanged += isFullscreen =>
        {
            bool wasSuspended = _suspendAutoHide;
            _suspendAutoHide = true;
            _deactivationCheckTimer.Stop();
            try
            {
                ApplyBackdropAndFrame();
                _modeHelper.ApplyModeGeometry(
                    isFullscreen,
                    _store.Settings,
                    useCursorMonitor: false);
                if (_isShown)
                {
                    _lastShowUtc = DateTime.UtcNow;
                    Win32Interop.ForceForegroundWindow(_hwnd);
                    Activate();
                }
            }
            finally
            {
                DispatcherQueue.TryEnqueue(() =>
                {
                    _suspendAutoHide = wasSuspended;
                    if (_isShown && !_isHiding && !_isQuitting && Win32Interop.GetForegroundWindow() != _hwnd)
                    {
                        Win32Interop.ForceForegroundWindow(_hwnd);
                        Activate();
                    }
                });
            }
        };
        _store.BackdropSettingsChanged += ApplyBackdropAndFrame;
        _store.HotkeySettingsChanged += RegisterHotkeyAndNotifySettings;
        _store.TrayVisibilityChanged += visible => _trayService.SetVisible(visible);

        _trayService.LeftButtonDown += HandleTrayLeftButtonDown;
        _trayService.LeftButtonUp += HandleTrayLeftButtonUp;
        _trayService.ExternalToggleRequested += spawnTick64 =>
            DispatcherQueue.TryEnqueue(() => HandleExternalToggleSignal(spawnTick64));
        _trayService.ToggleRequested += () => DispatcherQueue.TryEnqueue(ToggleLaunchpad);
        _trayService.ModeChangeRequested += isFullscreen => DispatcherQueue.TryEnqueue(() =>
        {
            _store.SetFullscreenMode(isFullscreen);
            if (!_isShown) ShowLaunchpad();
        });
        _trayService.RefreshRequested += () => DispatcherQueue.TryEnqueue(() => _ = _store.ScanApplicationsAsync());
        _trayService.SettingsRequested += () => DispatcherQueue.TryEnqueue(() =>
        {
            if (!_isShown) ShowLaunchpad();
            OpenSettingsOverlay();
        });
        _trayService.QuitRequested += () => DispatcherQueue.TryEnqueue(QuitApplication);
    }

    // -------------------------------------------------------------------------
    // Unified Cross-Surface Drag Handoff (Grid <-> Folder seamless drag!)
    // -------------------------------------------------------------------------
    private void OnDragStartedInFolder(
        AppItem app,
        FolderItem folder,
        int sourceIndex,
        Pointer pointer,
        Point posInFolderOverlay,
        double iconSize,
        double cellWidth,
        double cellHeight)
    {
        var transform = FolderModal.TransformToVisual(RootHost);
        var posInRoot = transform.TransformPoint(posInFolderOverlay);

        StartGlobalDragPreview(app, pointer, posInRoot, iconSize, cellWidth, cellHeight);
        _globalDragFolder = folder;
        _globalDragFolderWasSpringCreated = false;
        _globalDragSurface = GlobalDragSurface.InsideFolder;

        FolderModal.BeginExternalFolderDrag(folder, app, sourceIndex);
    }

    private void OnSpringOpenFolderDuringDrag(
        AppItem draggedApp,
        FolderItem targetFolder,
        Pointer? pointer,
        Point posInGridViewport,
        double iconSize,
        double cellWidth,
        double cellHeight)
    {
        var posInRoot = Launchpad.ConvertGridViewportPointTo(RootHost, posInGridViewport);

        // Detach app cleanly from top-level grid (or keep detached if already from another folder)
        _store.DetachAppFromGridForDrag(draggedApp);

        // Create or keep floating preview on topmost GlobalDragCanvas
        if (_globalDragPreview is null)
        {
            StartGlobalDragPreview(draggedApp, pointer, posInRoot, iconSize, cellWidth, cellHeight);
        }
        else
        {
            _globalDragApp = draggedApp;
            PositionGlobalDragPreview(posInRoot);
        }

        _globalDragFolder = targetFolder;
        _globalDragFolderWasSpringCreated = false;
        _globalDragSurface = GlobalDragSurface.InsideFolder;

        // Open target folder directly in active external-drag mode so user keeps dragging inside it!
        _store.PreloadFolderIcons(targetFolder);
        _store.OpenFolder = targetFolder;
        Launchpad.SetFolderDimmed(true);
        FolderModal.OpenForExternalDrag(targetFolder, draggedApp);
    }

    private void OnSpringCreateAndOpenFolderDuringDrag(
        AppItem draggedApp,
        AppItem targetApp,
        Pointer? pointer,
        Point posInGridViewport,
        double iconSize,
        double cellWidth,
        double cellHeight)
    {
        var posInRoot = Launchpad.ConvertGridViewportPointTo(RootHost, posInGridViewport);

        // Create new folder containing targetApp while keeping draggedApp detached under cursor
        var newFolder = _store.CreateFolderForSpringOpenDrag(draggedApp, targetApp);
        if (newFolder is null) return;

        // Create or keep floating preview on topmost GlobalDragCanvas
        if (_globalDragPreview is null)
        {
            StartGlobalDragPreview(draggedApp, pointer, posInRoot, iconSize, cellWidth, cellHeight);
        }
        else
        {
            _globalDragApp = draggedApp;
            PositionGlobalDragPreview(posInRoot);
        }

        _globalDragFolder = newFolder;
        _globalDragFolderWasSpringCreated = true;
        _globalDragSurface = GlobalDragSurface.InsideFolder;

        // Open the brand-new folder immediately so user continues dragging inside it!
        _store.PreloadFolderIcons(newFolder);
        _store.OpenFolder = newFolder;
        Launchpad.SetFolderDimmed(true);
        FolderModal.OpenForExternalDrag(newFolder, draggedApp);
    }

    private void StartGlobalDragPreview(
        AppItem app,
        Pointer? pointer,
        Point posInRoot,
        double iconSize,
        double cellWidth,
        double cellHeight)
    {
        _globalDragApp = app;
        _globalDragTileW = cellWidth;
        _globalDragTileH = cellHeight;
        _lastGlobalDragPosInRoot = posInRoot;

        _globalDragPreview = LaunchpadTileControl.CreateDragPreview(
            LaunchpadItem.FromApp(app),
            _store.IconCache,
            RootHost,
            iconSize,
            cellWidth,
            cellHeight,
            _store.Settings.ShowAppNameBelowIcon);

        GlobalDragCanvas.Children.Clear();
        GlobalDragCanvas.Children.Add(_globalDragPreview);
        GlobalDragCanvas.Visibility = Visibility.Visible;

        PositionGlobalDragPreview(posInRoot);
        CompositionAnimator.AnimateSpringScale(_globalDragPreview, 1.16f, dampingRatio: 0.7f, periodMs: 42);

        if (pointer is not null)
        {
            _globalDragPointer = pointer;
            try { RootHost.CapturePointer(pointer); } catch { }
        }
    }

    private void PositionGlobalDragPreview(Point posInRoot)
    {
        _lastGlobalDragPosInRoot = posInRoot;
        if (_globalDragPreview is null) return;
        Canvas.SetLeft(_globalDragPreview, posInRoot.X - _globalDragTileW * 0.5);
        Canvas.SetTop(_globalDragPreview, posInRoot.Y - _globalDragTileH * 0.5);
    }

    private void RootHost_PointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (e.Handled || _store.Settings.IsFullscreenMode || _globalDragSurface != GlobalDragSurface.None || Launchpad.IsDragging)
        {
            return;
        }

        // Clicking inside the transparent outer shadow gutter outside WindowCardHost dismisses LaunchNow
        if (WindowCardHost.ActualWidth > 0 && WindowCardHost.ActualHeight > 0)
        {
            var pt = e.GetCurrentPoint(RootHost).Position;
            var cardOrigin = WindowCardHost.TransformToVisual(RootHost).TransformPoint(new Point(0, 0));
            bool insideCard = pt.X >= cardOrigin.X && pt.X <= cardOrigin.X + WindowCardHost.ActualWidth &&
                              pt.Y >= cardOrigin.Y && pt.Y <= cardOrigin.Y + WindowCardHost.ActualHeight;
            if (!insideCard)
            {
                e.Handled = true;
                HideLaunchpad(animate: true);
            }
        }
    }

    private void RootHost_PointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (_globalDragSurface == GlobalDragSurface.None || _globalDragApp is null) return;
        if (_globalDragPointer is not null && e.Pointer.PointerId != _globalDragPointer.PointerId) return;

        var posInRoot = e.GetCurrentPoint(RootHost).Position;
        PositionGlobalDragPreview(posInRoot);

        // Safety check: if left mouse button was somehow released outside window without PointerReleased firing
        if (!e.GetCurrentPoint(RootHost).Properties.IsLeftButtonPressed)
        {
            CommitGlobalDrag();
            return;
        }

        if (_globalDragSurface == GlobalDragSurface.InsideFolder && _globalDragFolder is not null)
        {
            var posInFolder = RootHost.TransformToVisual(FolderModal).TransformPoint(posInRoot);
            bool exitedFolder = FolderModal.UpdateExternalFolderDrag(posInFolder);
            if (exitedFolder)
            {
                // Seamless handoff from Folder -> Outer Launchpad Grid (WITHOUT dropping the app!)
                var app = _globalDragApp;
                var folder = _globalDragFolder;
                bool wasSpringCreated = _globalDragFolderWasSpringCreated;
                _globalDragFolder = null;
                _globalDragFolderWasSpringCreated = false;
                _globalDragSurface = GlobalDragSurface.OuterGrid;

                FolderModal.EndExternalFolderDragWithoutCommit();
                if (wasSpringCreated && folder.Apps.Count == 1)
                {
                    _store.DissolveSingleAppFolder(folder);
                }
                else
                {
                    _store.DetachAppFromFolderForDrag(app, folder);
                }
                FolderModal.Close(animate: true);

                var posInGrid = Launchpad.ConvertRootPointToGridViewport(RootHost, posInRoot);
                Launchpad.BeginExternalHandoffDrag(app, _globalDragPointer, posInGrid);
            }
        }
        else if (_globalDragSurface == GlobalDragSurface.OuterGrid)
        {
            var posInGrid = Launchpad.ConvertRootPointToGridViewport(RootHost, posInRoot);
            Launchpad.UpdateExternalHandoffDrag(posInGrid);
        }
    }

    private void RootHost_PointerReleased(object sender, PointerRoutedEventArgs e)
    {
        if (_globalDragSurface == GlobalDragSurface.None) return;
        CommitGlobalDrag();
    }

    private void RootHost_PointerCanceled(object sender, PointerRoutedEventArgs e)
    {
        if (_globalDragSurface == GlobalDragSurface.None) return;
        CommitGlobalDrag();
    }

    private void CommitGlobalDrag()
    {
        if (_globalDragSurface == GlobalDragSurface.None || _globalDragApp is null)
        {
            CleanupGlobalDrag(preservePreview: false);
            return;
        }

        var surface = _globalDragSurface;
        var app = _globalDragApp;
        var folder = _globalDragFolder;
        var landingPreview = _globalDragPreview;
        double startLeft = landingPreview is not null ? Canvas.GetLeft(landingPreview) : 0;
        double startTop = landingPreview is not null ? Canvas.GetTop(landingPreview) : 0;

        CleanupGlobalDrag(preservePreview: landingPreview is not null);
        if (landingPreview is not null) landingPreview.ShowLockBadge = false;

        if (surface == GlobalDragSurface.InsideFolder && folder is not null)
        {
            int targetIdx = FolderModal.CommitExternalFolderDrag();
            _store.InsertDetachedAppIntoFolder(app, folder, targetIdx);

            int landedIdx = folder.Apps.FindIndex(a => a.Equals(app));
            if (landingPreview is not null && landedIdx >= 0 && FolderModal.TryGetCellTopLeftInRoot(landedIdx, RootHost, out var destTopLeft))
            {
                FolderModal.SetTileHiddenByApp(app);
                float dx = (float)(destTopLeft.X - startLeft);
                float dy = (float)(destTopLeft.Y - startTop);
                CompositionAnimator.AnimateDragPreviewLanding(landingPreview, dx, dy, fadeIntoFolder: false, () =>
                {
                    GlobalDragCanvas.Children.Clear();
                    GlobalDragCanvas.Visibility = Visibility.Collapsed;
                    FolderModal.SetTileHiddenByApp(null);
                });
                return;
            }
        }
        else if (surface == GlobalDragSurface.OuterGrid)
        {
            Launchpad.CommitExternalHandoffDrag(app, out var landedItem, out bool mergedIntoFolder);
            if (landingPreview is not null && landedItem is not null && Launchpad.TryGetItemCellTopLeftInRoot(landedItem, RootHost, out var destTopLeft))
            {
                if (!mergedIntoFolder) Launchpad.SetTileHiddenByItem(landedItem);
                float dx = (float)(destTopLeft.X - startLeft);
                float dy = (float)(destTopLeft.Y - startTop);
                CompositionAnimator.AnimateDragPreviewLanding(landingPreview, dx, dy, fadeIntoFolder: mergedIntoFolder, () =>
                {
                    GlobalDragCanvas.Children.Clear();
                    GlobalDragCanvas.Visibility = Visibility.Collapsed;
                    Launchpad.SetTileHiddenByItem(null);
                });
                return;
            }
        }

        GlobalDragCanvas.Children.Clear();
        GlobalDragCanvas.Visibility = Visibility.Collapsed;
    }

    private void CleanupGlobalDrag(bool preservePreview = false)
    {
        if (_globalDragPointer is not null)
        {
            try { RootHost.ReleasePointerCapture(_globalDragPointer); } catch { }
            _globalDragPointer = null;
        }

        _globalDragSurface = GlobalDragSurface.None;
        _globalDragApp = null;
        _globalDragFolder = null;
        _globalDragFolderWasSpringCreated = false;
        _globalDragPreview = null;

        if (!preservePreview)
        {
            GlobalDragCanvas.Children.Clear();
            GlobalDragCanvas.Visibility = Visibility.Collapsed;
        }
    }

    // -------------------------------------------------------------------------
    // Window Lifecycle & Bulletproof Auto-Hide (WinEventHook + Foreground Watchdog)
    // -------------------------------------------------------------------------
    private void StartForegroundTracking()
    {
        if (_foregroundWinEventHook == nint.Zero)
        {
            _foregroundWinEventHook = Win32Interop.SetWinEventHook(
                Win32Interop.EVENT_SYSTEM_FOREGROUND,
                Win32Interop.EVENT_SYSTEM_FOREGROUND,
                nint.Zero,
                _winEventProc,
                0,
                0,
                Win32Interop.WINEVENT_OUTOFCONTEXT | Win32Interop.WINEVENT_SKIPOWNPROCESS);
        }
        _foregroundWatchdogTimer.Start();
    }

    private void StopForegroundTracking()
    {
        _foregroundWatchdogTimer.Stop();
        if (_foregroundWinEventHook != nint.Zero)
        {
            Win32Interop.UnhookWinEvent(_foregroundWinEventHook);
            _foregroundWinEventHook = nint.Zero;
        }
    }

    private void OnSystemForegroundChanged(
        nint hWinEventHook,
        uint eventType,
        nint hwnd,
        int idObject,
        int idChild,
        uint dwEventThread,
        uint dwmsEventTime)
    {
        if (!_isShown || _isQuitting || hwnd == _hwnd) return;
        DispatcherQueue.TryEnqueue(CheckDeactivationAndAutoHide);
    }

    private void RestoreActiveFocusAfterOverlay()
    {
        if (!_isShown || _isHiding || _isQuitting) return;
        if (Win32Interop.GetForegroundWindow() != _hwnd)
        {
            Win32Interop.ForceForegroundWindow(_hwnd);
            Activate();
        }
        Launchpad.FocusSearchBox();
    }

    private void ScheduleDeactivationCheck()
    {
        if (!_isShown || _suspendAutoHide || _isQuitting) return;
        if (_globalDragSurface != GlobalDragSurface.None || Launchpad.IsDragging) return;

        _deactivationCheckTimer.Stop();
        _deactivationCheckTimer.Start();
    }

    private void RecordTaskbarAutoHide()
    {
        long now = Environment.TickCount64;
        _lastTaskbarAutoHideTick64 = now;
        _lastTaskbarClickEndTick64 = now;
        _taskbarMouseUpWatchStartTick64 = now;

        if (Win32Interop.IsLeftMouseButtonDown())
        {
            _taskbarMouseUpTimer.Start();
        }
        else
        {
            _taskbarMouseUpTimer.Stop();
        }
    }

    private void ClearTaskbarAutoHideLatch()
    {
        _lastTaskbarAutoHideTick64 = 0;
        _lastTaskbarClickEndTick64 = 0;
        _taskbarMouseUpTimer.Stop();
    }

    private void HandleTrayLeftButtonDown()
    {
        if (_isQuitting) return;

        long now = Environment.TickCount64;
        bool wasVisible = _isShown && !_isHiding;
        bool wasJustHiddenByTaskbar = _lastTaskbarAutoHideTick64 != 0
            && (now - _lastTaskbarAutoHideTick64) <= 250;

        if (wasVisible || wasJustHiddenByTaskbar)
        {
            // Window was visible when the user pressed the tray icon: hide it and suppress re-showing on WM_LBUTTONUP.
            _suppressNextTrayClickShow = true;
            ClearTaskbarAutoHideLatch();
            if (wasVisible)
            {
                DispatcherQueue.TryEnqueue(() => HideLaunchpad(animate: true));
            }
        }
        else
        {
            _suppressNextTrayClickShow = false;
        }
    }

    private void HandleTrayLeftButtonUp()
    {
        if (_isQuitting) return;

        if (_suppressNextTrayClickShow)
        {
            _suppressNextTrayClickShow = false;
            if (_isShown && !_isHiding)
            {
                DispatcherQueue.TryEnqueue(() => HideLaunchpad(animate: true));
            }
            return;
        }

        DispatcherQueue.TryEnqueue(() =>
        {
            if (_isShown && !_isHiding)
            {
                HideLaunchpad(animate: true);
            }
            else
            {
                ShowLaunchpad();
            }
        });
    }

    private void HandleExternalToggleSignal(long spawnTick64)
    {
        if (_isQuitting) return;

        // Deduplicate in case a HWND_BROADCAST fallback delivered the same spawn event twice.
        if (spawnTick64 != 0)
        {
            if (spawnTick64 == _lastExternalToggleTick64) return;
            _lastExternalToggleTick64 = spawnTick64;
        }

        // Case 1: LaunchNow is currently visibly shown -> hide immediately!
        if (_isShown && !_isHiding && Win32Interop.IsWindowVisible(_hwnd))
        {
            ClearTaskbarAutoHideLatch();
            HideLaunchpad(animate: true);
            return;
        }

        // Case 2: LaunchNow was JUST auto-hidden because clicking the pinned Taskbar icon gave
        // focus to Shell_TrayWnd before Explorer spawned the second LaunchNow.exe instance.
        // Compare the second process's exact kernel creation tick against that taskbar click!
        if (_lastTaskbarAutoHideTick64 != 0)
        {
            long now = Environment.TickCount64;
            long effectiveSpawnTick = spawnTick64 > 0 ? spawnTick64 : now;
            long clickEnd = _taskbarMouseUpTimer.IsEnabled ? now : _lastTaskbarClickEndTick64;

            bool spawnedByThatTaskbarClick =
                effectiveSpawnTick >= _lastTaskbarAutoHideTick64 - 350 &&
                effectiveSpawnTick <= clickEnd + 400;

            if (spawnedByThatTaskbarClick)
            {
                ClearTaskbarAutoHideLatch();
                return;
            }
        }

        // Case 3: LaunchNow was hidden -> show immediately!
        ShowLaunchpad();
    }

    private void CheckDeactivationAndAutoHide()
    {
        if (!_isShown || _isHiding || _isAnimatingTransition || _suspendAutoHide || _isQuitting) return;
        if (_globalDragSurface != GlobalDragSurface.None || Launchpad.IsDragging) return;
        if ((DateTime.UtcNow - _lastShowUtc).TotalMilliseconds <= 220) return;

        nint fg = Win32Interop.GetForegroundWindow();
        if (fg == nint.Zero)
        {
            // Transient foreground handoff (no window owns foreground yet)
            return;
        }
        if (fg == _hwnd)
        {
            _hasEverHeldForegroundThisShow = true;
            return;
        }

        if (fg != nint.Zero)
        {
            _ = Win32Interop.GetWindowThreadProcessId(fg, out uint fgPid);
            if (fgPid == (uint)Environment.ProcessId)
            {
                _hasEverHeldForegroundThisShow = true;
                return;
            }
            if (Win32Interop.IsImeCandidateOrHostWindow(fg))
            {
                return;
            }
        }

        // If LaunchNow held focus and lost it, OR user switched foreground to a different window -> hide immediately!
        if (_hasEverHeldForegroundThisShow || fg != _foregroundHwndAtShow)
        {
            if (Win32Interop.IsTaskbarOrTrayWindow(fg) || Win32Interop.IsCursorOverTaskbarOrTray())
            {
                RecordTaskbarAutoHide();
            }
            else
            {
                ClearTaskbarAutoHideLatch();
            }
            HideLaunchpad(animate: true);
            return;
        }

        // Edge case: opened on top of an elevated Admin window (UIPI blocked SetForegroundWindow).
        // Stay visible until user either clicks outside LaunchNow's glass card or switches apps!
        bool mouseDown = (Win32Interop.GetAsyncKeyState(Win32Interop.VK_LBUTTON) & 0x8000) != 0
            || (Win32Interop.GetAsyncKeyState(Win32Interop.VK_RBUTTON) & 0x8000) != 0;
        if (mouseDown && Win32Interop.GetCursorPos(out var pt) && Win32Interop.GetWindowRect(_hwnd, out var rc))
        {
            double scale = _modeHelper.GetDpiScale();
            int padL = _store.Settings.IsFullscreenMode ? 0 : (int)Math.Round(WindowModeHelper.WindowShadowPadLeftDip * scale);
            int padT = _store.Settings.IsFullscreenMode ? 0 : (int)Math.Round(WindowModeHelper.WindowShadowPadTopDip * scale);
            int padR = _store.Settings.IsFullscreenMode ? 0 : (int)Math.Round(WindowModeHelper.WindowShadowPadRightDip * scale);
            int padB = _store.Settings.IsFullscreenMode ? 0 : (int)Math.Round(WindowModeHelper.WindowShadowPadBottomDip * scale);
            bool insideCard = pt.X >= rc.Left + padL && pt.X <= rc.Right - padR &&
                              pt.Y >= rc.Top + padT && pt.Y <= rc.Bottom - padB;
            if (!insideCard)
            {
                if (Win32Interop.IsTaskbarOrTrayWindow(fg) || Win32Interop.IsCursorOverTaskbarOrTray())
                {
                    RecordTaskbarAutoHide();
                }
                else
                {
                    ClearTaskbarAutoHideLatch();
                }
                HideLaunchpad(animate: true);
            }
        }
    }

    private async System.Threading.Tasks.Task InitializeStoreAsync(bool startHiddenArg)
    {
        await _store.InitializeAsync();

        bool shouldStartHidden = startHiddenArg && _store.Settings.StartInBackground;
        if (shouldStartHidden)
        {
            if (!_isShown)
            {
                _appWindow.Hide();
                _isShown = false;
                _idleMemoryTrimTimer.Start();
            }
        }
        else if (!_isShown)
        {
            ShowLaunchpad();
        }
    }

    public void ToggleLaunchpad()
    {
        var now = DateTime.UtcNow;
        if ((now - _lastToggleUtc).TotalMilliseconds < 150) return;
        _lastToggleUtc = now;

        if (_isShown && !_isHiding && Win32Interop.IsWindowVisible(_hwnd))
        {
            HideLaunchpad(animate: true);
        }
        else
        {
            ShowLaunchpad();
        }
    }

    private void CancelPendingShowAnimationStart()
    {
        if (_showFirstFrameHandler is not null)
        {
            Microsoft.UI.Xaml.Media.CompositionTarget.Rendering -= _showFirstFrameHandler;
            _showFirstFrameHandler = null;
        }
        if (_showFirstFrameFallbackTimer is not null)
        {
            _showFirstFrameFallbackTimer.Stop();
            _showFirstFrameFallbackTimer = null;
        }
        _waitingForShowFirstFrame = false;
    }

    public void ShowLaunchpad()
    {
        if (_isQuitting) return;
        if (_isShown && !_isHiding && Win32Interop.IsWindowVisible(_hwnd)) return;

        int gen = ++_transitionGeneration;
        CancelPendingShowAnimationStart();
        ClearTaskbarAutoHideLatch();
        _suppressNextTrayClickShow = false;
        StopForegroundTracking();
        _idleMemoryTrimTimer.Stop();
        _deactivationCheckTimer.Stop();

        bool wasAlreadyVisible = _isHiding && Win32Interop.IsWindowVisible(_hwnd);

        if (_backdropDirty)
        {
            ApplyBackdropAndFrame();
        }
        _modeHelper.EnsureModeGeometryForShow(
            _store.Settings.IsFullscreenMode,
            _store.Settings);

        _isHiding = false;
        _isShown = true;
        _isAnimatingTransition = true;
        _lastShowUtc = DateTime.UtcNow;
        _foregroundHwndAtShow = Win32Interop.GetForegroundWindow();
        _hasEverHeldForegroundThisShow = false;

        if (!wasAlreadyVisible)
        {
            // Pre-position RootHost at Opacity=0 + start scale BEFORE revealing the window (eliminates 1-frame flash!)
            CompositionAnimator.PrepareWindowShowStart(RootHost, _store.Settings.IsFullscreenMode);

            // Reveal via native AppWindow.Show + Activate LAST so WinUI 3 InputSite & Windows TSF Chinese IME attach cleanly!
            _appWindow.Show(true);
        }

        if (Win32Interop.GetForegroundWindow() != _hwnd)
        {
            Win32Interop.ForceForegroundWindow(_hwnd);
        }
        Activate();

        if (Win32Interop.GetForegroundWindow() == _hwnd)
        {
            _hasEverHeldForegroundThisShow = true;
        }

        Launchpad.OnWindowShown();
        StartForegroundTracking();

        void StartShowAnimation()
        {
            if (_transitionGeneration != gen) return;
            CancelPendingShowAnimationStart();
            CompositionAnimator.AnimateWindowShow(
                RootHost,
                _store.Settings.IsFullscreenMode,
                onCompleted: () =>
                {
                    if (_transitionGeneration != gen) return;
                    _isAnimatingTransition = false;
                    Launchpad.OnWindowShowAnimationCompleted();
                    // Catch any switch-to-other-app that happened while show animation was playing!
                    CheckDeactivationAndAutoHide();
                },
                fromCurrentPose: wasAlreadyVisible);
        }

        if (wasAlreadyVisible)
        {
            // Interrupting a hide animation: reverse smoothly from current pose immediately with zero blink.
            StartShowAnimation();
            return;
        }

        // Wait 1 compositor frame after reveal so DWM allocates/warms the swap chain and Acrylic surface
        // while RootHost is still at Opacity=0; then the show animation plays all frames smoothly from t=0.
        _waitingForShowFirstFrame = true;
        _showFirstFrameHandler = (_, _) =>
        {
            if (!_waitingForShowFirstFrame) return;
            StartShowAnimation();
        };
        Microsoft.UI.Xaml.Media.CompositionTarget.Rendering += _showFirstFrameHandler;

        _showFirstFrameFallbackTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(45) };
        _showFirstFrameFallbackTimer.Tick += (_, _) =>
        {
            if (!_waitingForShowFirstFrame) return;
            StartShowAnimation();
        };
        _showFirstFrameFallbackTimer.Start();
    }

    public void HideLaunchpad(bool animate)
    {
        if (!_isShown || _isHiding || _isQuitting) return;

        int gen = ++_transitionGeneration;
        CancelPendingShowAnimationStart();
        _isHiding = true;
        _deactivationCheckTimer.Stop();

        if (_globalDragSurface != GlobalDragSurface.None)
        {
            CommitGlobalDrag();
        }

        SaveCurrentWindowedSizeIfApplicable();

        if (FolderModal.Visibility == Visibility.Visible)
        {
            FolderModal.Close(animate: false);
            _store.OpenFolder = null;
            Launchpad.SetFolderDimmed(false);
        }
        if (SettingsModal.Visibility == Visibility.Visible)
        {
            SettingsModal.Close(animate: false);
            _store.IsSettingsOpen = false;
        }
        if (WelcomeModal.Visibility == Visibility.Visible)
        {
            WelcomeModal.Close(animate: false);
            _store.IsWelcomeOpen = false;
        }

        if (!animate)
        {
            FinalizeHidden(gen);
            return;
        }

        _isAnimatingTransition = true;
        CompositionAnimator.AnimateWindowHide(RootHost, _store.Settings.IsFullscreenMode, () => FinalizeHidden(gen));
    }

    private void FinalizeHidden(int generation)
    {
        if (_transitionGeneration != generation) return;
        CancelPendingShowAnimationStart();
        StopForegroundTracking();
        _isAnimatingTransition = false;
        _isHiding = false;
        _isShown = false;
        _appWindow.Hide();
        Launchpad.OnWindowHidden();
        // Pre-commit the next show's starting pose while hidden so DWM never flashes the last visible frame.
        CompositionAnimator.PrepareWindowShowStart(RootHost, _store.Settings.IsFullscreenMode);
        _idleMemoryTrimTimer.Stop();
        _idleMemoryTrimTimer.Start();
    }

    private void LaunchAppAndDismiss(AppItem app, bool runAsAdmin)
    {
        HideLaunchpad(animate: true);
        LaunchpadStore.LaunchApp(app, runAsAdmin);
    }

    private void OpenFolderOverlay(FolderItem folder, bool startRename)
    {
        _store.PreloadFolderIcons(folder);
        _store.OpenFolder = folder;
        Launchpad.SetFolderDimmed(true);
        FolderModal.Open(folder, startRename: startRename, openedByKeyboard: false);
    }

    private void OpenSettingsOverlay()
    {
        if (FolderModal.Visibility == Visibility.Visible)
        {
            FolderModal.Close(animate: false);
            Launchpad.SetFolderDimmed(false);
        }
        _store.IsSettingsOpen = true;
        SettingsModal.Open();
    }

    private void ApplyBackdropAndFrame()
    {
        _backdropDirty = false;
        bool isFullscreen = _store.Settings.IsFullscreenMode;
        _backdropHelper.Apply(
            _store.Settings.BackdropStyle,
            _store.Settings.Theme,
            _store.Settings.MaterialOpacity,
            isFullscreen);

        bool isDark = WindowBackdropHelper.ResolveIsDark(RootHost, _store.Settings.Theme);

        if (isFullscreen)
        {
            WindowCardHost.Margin = new Thickness(0);
            WindowShadowHost.Visibility = Visibility.Collapsed;
            WindowFrameBorder.CornerRadius = new CornerRadius(0);
            WindowFrameBorder.BorderThickness = new Thickness(0);
            WindowFrameBorder.BorderBrush = null;
        }
        else
        {
            WindowCardHost.Margin = new Thickness(
                WindowModeHelper.WindowShadowPadLeftDip,
                WindowModeHelper.WindowShadowPadTopDip,
                WindowModeHelper.WindowShadowPadRightDip,
                WindowModeHelper.WindowShadowPadBottomDip);
            WindowShadowHost.Visibility = Visibility.Visible;
            WindowFrameBorder.CornerRadius = new CornerRadius(WindowBackdropHelper.WindowedCornerRadiusDip);
            WindowFrameBorder.BorderThickness = new Thickness(1);
            WindowFrameBorder.BorderBrush = ThemeBrushHelper.GetBrush(RootHost, "LaunchNowWindowBorderBrush");

            if (_windowAmbientShadow is null)
            {
                (_windowAmbientShadow, _windowContactShadow) = CompositionAnimator.AttachWindowElevationShadow(
                    WindowShadowHost,
                    WindowBackdropHelper.WindowedCornerRadiusDip,
                    isDark);
            }
            else
            {
                _windowAmbientShadow.Opacity = isDark ? 0.56f : 0.28f;
                if (_windowContactShadow is not null) _windowContactShadow.Opacity = isDark ? 0.34f : 0.16f;
            }
        }
    }

    private void RegisterHotkeyAndNotifySettings()
    {
        var shortcut = _store.Settings.ResolveEffectiveHotkey();
        bool ok = _modeHelper.RegisterGlobalHotkey(shortcut);
        SettingsModal.SetHotkeyConflictWarning(!ok && shortcut is not null && shortcut.IsValid);
    }

    private void SaveCurrentWindowedSizeIfApplicable()
    {
        if (_store.Settings.IsFullscreenMode || !_isShown) return;
        if (Win32Interop.GetWindowRect(_hwnd, out var rc))
        {
            double scale = _modeHelper.GetDpiScale();
            if (scale > 0)
            {
                double cardW = (rc.Width / scale) - WindowModeHelper.WindowShadowPadHorizontalDip;
                double cardH = (rc.Height / scale) - WindowModeHelper.WindowShadowPadVerticalDip;
                _store.SaveWindowSize(cardW, cardH);
            }
        }
    }

    private void OnAppWindowChanged(AppWindow sender, AppWindowChangedEventArgs args)
    {
        if (args.DidSizeChange && !_store.Settings.IsFullscreenMode)
        {
            if (_isShown && !_isAnimatingTransition)
            {
                SaveCurrentWindowedSizeIfApplicable();
            }
        }
    }

    private void RootHost_PreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        // Never intercept active IME composition keys (VK_PROCESSKEY = 229)
        if ((int)e.Key == 229) return;

        if (_globalDragSurface != GlobalDragSurface.None && e.Key == Windows.System.VirtualKey.Escape)
        {
            CommitGlobalDrag();
            e.Handled = true;
            return;
        }

        if (WelcomeModal.Visibility == Visibility.Visible)
        {
            if (WelcomeModal.IsOpen && WelcomeModal.HandleKeyDown(e.Key)) e.Handled = true;
            else if (e.Key == Windows.System.VirtualKey.Escape) e.Handled = true;
            return;
        }
        if (SettingsModal.Visibility == Visibility.Visible)
        {
            if (SettingsModal.IsOpen && SettingsModal.HandleKeyDown(e.Key)) e.Handled = true;
            else if (e.Key == Windows.System.VirtualKey.Escape) e.Handled = true;
            return;
        }
        if (FolderModal.Visibility == Visibility.Visible)
        {
            if (FolderModal.IsOpen && FolderModal.HandleKeyDown(e.Key)) e.Handled = true;
            else if (e.Key == Windows.System.VirtualKey.Escape) e.Handled = true;
            return;
        }

        if (Launchpad.IsImeComposing)
        {
            return;
        }

        bool shift = InputKeyboardSource.GetKeyStateForCurrentThread(Windows.System.VirtualKey.Shift).HasFlag(CoreVirtualKeyStates.Down);
        bool ctrl = InputKeyboardSource.GetKeyStateForCurrentThread(Windows.System.VirtualKey.Control).HasFlag(CoreVirtualKeyStates.Down);
        if (Launchpad.HandleWindowKeyDown(e.Key, shift, ctrl))
        {
            e.Handled = true;
        }
    }

    public void QuitApplication()
    {
        if (_isQuitting) return;
        _isQuitting = true;

        CancelPendingShowAnimationStart();
        StopForegroundTracking();
        _idleMemoryTrimTimer.Stop();
        _deactivationCheckTimer.Stop();
        _taskbarMouseUpTimer.Stop();
        SaveCurrentWindowedSizeIfApplicable();
        _store.SaveLayout();
        _store.SaveSettings();

        _modeHelper.UnregisterGlobalHotkey();
        Win32Interop.RemoveWindowSubclass(_hwnd, _subclassProc, SubclassId);
        _trayService.Dispose();
        _backdropHelper.Dispose();
        _store.Dispose();

        Close();
        Application.Current.Exit();
    }

    private nint WindowSubclassProc(nint hWnd, uint uMsg, nuint wParam, nint lParam, nuint uIdSubclass, nuint dwRefData)
    {
        if (uMsg == Win32Interop.WM_NCCALCSIZE && !_store.Settings.IsFullscreenMode)
        {
            // Eliminate Windows 11's 6px dark top non-client resize strip on captionless WS_THICKFRAME windows
            return nint.Zero;
        }

        if (uMsg == Win32Interop.WM_INPUT)
        {
            bool pagingActive = _isShown
                && _store.OpenFolder is null
                && !_store.IsSettingsOpen
                && !_store.IsWelcomeOpen
                && _globalDragSurface == GlobalDragSurface.None;
            _scrollController.ProcessRawInput(lParam, pagingActive, _store.Settings.ScrollSensitivity);
        }

        if (uMsg == Win32Interop.WM_ERASEBKGND)
        {
            if (!_store.Settings.IsFullscreenMode)
            {
                Win32Interop.ClearClientBackgroundToAlphaZero(hWnd, (nint)wParam);
            }
            return new nint(1);
        }

        if (uMsg == Win32Interop.WM_DISPLAYCHANGE && _isShown)
        {
            DispatcherQueue.TryEnqueue(() =>
            {
                _modeHelper.InvalidateGeometryCache();
                _modeHelper.ApplyModeGeometry(
                    _store.Settings.IsFullscreenMode,
                    _store.Settings,
                    useCursorMonitor: false);
            });
        }

        if (uMsg == Win32Interop.WM_DWMCOMPOSITIONCHANGED && !_store.Settings.IsFullscreenMode)
        {
            Win32Interop.EnableTrueWindowTransparency(hWnd, enable: true);
            return nint.Zero;
        }

        if (uMsg == Win32Interop.WM_HOTKEY && (int)wParam == WindowModeHelper.GlobalHotkeyId)
        {
            DispatcherQueue.TryEnqueue(ToggleLaunchpad);
            return nint.Zero;
        }

        if (_toggleMessageId != 0 && uMsg == _toggleMessageId)
        {
            long spawnTick64 = wParam == new nuint(1) ? lParam.ToInt64() : 0L;
            DispatcherQueue.TryEnqueue(() => HandleExternalToggleSignal(spawnTick64));
            return nint.Zero;
        }

        if (uMsg == Win32Interop.WM_ACTIVATE)
        {
            int state = (int)(wParam.ToUInt64() & 0xFFFF);
            if (state == Win32Interop.WA_INACTIVE)
            {
                DispatcherQueue.TryEnqueue(ScheduleDeactivationCheck);
            }
            else
            {
                _hasEverHeldForegroundThisShow = true;
            }
        }

        if (uMsg == Win32Interop.WM_GETMINMAXINFO && !_store.Settings.IsFullscreenMode)
        {
            var mmi = Marshal.PtrToStructure<Win32Interop.MINMAXINFO>(lParam);
            double scale = _modeHelper.GetDpiScale();
            mmi.ptMinTrackSize.X = (int)Math.Round((WindowModeHelper.MinWindowWidthDip + WindowModeHelper.WindowShadowPadHorizontalDip) * scale);
            mmi.ptMinTrackSize.Y = (int)Math.Round((WindowModeHelper.MinWindowHeightDip + WindowModeHelper.WindowShadowPadVerticalDip) * scale);
            Marshal.StructureToPtr(mmi, lParam, fDeleteOld: false);
            return nint.Zero;
        }

        if (uMsg == Win32Interop.WM_NCHITTEST && !_store.Settings.IsFullscreenMode)
        {
            if (Win32Interop.GetWindowRect(hWnd, out var rc))
            {
                int x = Win32Interop.GetLowWord(lParam);
                int y = Win32Interop.GetHighWord(lParam);
                double scale = _modeHelper.GetDpiScale();
                int border = (int)Math.Round(ResizeBorderPx * scale);

                // Align resize hit zones directly to the visible 30px glass card edge (inset by shadow gutter)
                int cardL = rc.Left + (int)Math.Round(WindowModeHelper.WindowShadowPadLeftDip * scale);
                int cardT = rc.Top + (int)Math.Round(WindowModeHelper.WindowShadowPadTopDip * scale);
                int cardR = rc.Right - (int)Math.Round(WindowModeHelper.WindowShadowPadRightDip * scale);
                int cardB = rc.Bottom - (int)Math.Round(WindowModeHelper.WindowShadowPadBottomDip * scale);

                bool withinCardBandX = x >= cardL - border && x <= cardR + border;
                bool withinCardBandY = y >= cardT - border && y <= cardB + border;

                if (withinCardBandX && withinCardBandY)
                {
                    bool left = x >= cardL - border && x < cardL + border;
                    bool right = x <= cardR + border && x > cardR - border;
                    bool top = y >= cardT - border && y < cardT + border;
                    bool bottom = y <= cardB + border && y > cardB - border;

                    if (top && left) return new nint(Win32Interop.HTTOPLEFT);
                    if (top && right) return new nint(Win32Interop.HTTOPRIGHT);
                    if (bottom && left) return new nint(Win32Interop.HTBOTTOMLEFT);
                    if (bottom && right) return new nint(Win32Interop.HTBOTTOMRIGHT);
                    if (left) return new nint(Win32Interop.HTLEFT);
                    if (right) return new nint(Win32Interop.HTRIGHT);
                    if (top) return new nint(Win32Interop.HTTOP);
                    if (bottom) return new nint(Win32Interop.HTBOTTOM);
                }
            }
        }

        return Win32Interop.DefSubclassProc(hWnd, uMsg, wParam, lParam);
    }
}
