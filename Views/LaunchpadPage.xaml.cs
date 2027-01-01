using System;
using System.Collections.Generic;
using System.Linq;
using LaunchNow.Helpers;
using LaunchNow.Models;
using LaunchNow.Native;
using LaunchNow.Services;
using Microsoft.UI.Composition;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;
using Windows.System;

namespace LaunchNow.Views;

public sealed partial class LaunchpadPage : UserControl
{
    private const double PageSpacing = 72;
    private const double DragStartThresholdPx = 6.0;
    private const double EdgeFlipZonePx = 38.0;
    private const double EdgeFlipCooldownMs = 520.0;

    private LaunchpadStore? _store;
    private PageScrollController? _scrollController;
    private readonly List<Canvas> _pageCanvases = [];
    private readonly HashSet<int> _realizedPages = [];
    private readonly List<LaunchpadTileControl> _activeTiles = [];
    private bool _suppressPageChangeAnimation;
    private bool _unloadedForBackground;
    private DropShadow? _searchBarShadow;

    // Cached layout metrics for current viewport size
    private double _viewportWidth;
    private double _viewportHeight;
    private double _cellWidth;
    private double _cellHeight;
    private double _iconSize;
    private double _gridOffsetX;
    private double _gridOffsetY;
    private double _colGap = 16;
    private double _rowGap = 12;

    // Snap-back timer for horizontal touchpad finger-following preview
    private readonly DispatcherTimer _hSwipeSnapBackTimer;

    // Keyboard navigation
    private bool _keyboardNavActive;
    private int _selectedIndex = -1;

    // Drag & Drop state (local grid drag + external handoff drag from Folder + 2s spring-open Folder!)
    private bool _pointerDownOnTile;
    private Point _pointerDownPos;
    private LaunchpadItem? _pointerDownItem;
    private LaunchpadTileControl? _pointerDownTile;
    private Pointer? _activePointer;
    private uint _capturedPointerId;

    private bool _isDragging;
    private bool _isExternalHandoffDrag;
    private LaunchpadItem? _draggingItem;
    private LaunchpadTileControl? _dragPreviewTile;
    private Point _lastDragPosInViewport;
    private int _dragOriginalGlobalIndex = -1; // -1 for external detached app from a folder
    private int _dragPendingTargetSlot = -1;
    private int _reorderDwellCandidateSlot = -1;
    private readonly DispatcherTimer _reorderDwellTimer;
    private readonly DispatcherTimer _springRingCueDelayTimer;
    private readonly DispatcherTimer _folderSpringOpenTimer;
    private LaunchpadItem? _springOpenTargetItem;
    private LaunchpadTileControl? _springOpenTargetTile;
    private LaunchpadTileControl? _folderDropTargetTile;
    private LaunchpadItem? _folderDropTargetItem;
    private DateTime _lastEdgeFlipUtc = DateTime.MinValue;
    private bool _isAltLockActive;
    private bool _createdExtraDragPage;
    private bool _isSettlingLocalDrop;
    private bool _isImeComposing;

    public bool IsDragging => _isDragging;
    public bool IsImeComposing => _isImeComposing;

    public event Action? RequestDismissWindow;
    public event Action<AppItem, bool>? RequestLaunchApp;
    public event Action<FolderItem, bool>? RequestOpenFolder;
    public event Action? RequestOpenSettings;
    public event Action<bool>? AltLockModeChanged;

    /// <summary>
    /// Raised when dragging an App and hovering over a Folder for 2.0 seconds:
    /// asks MainWindow to open the folder while seamlessly continuing drag inside it!
    /// </summary>
    public event Action<AppItem, FolderItem, Pointer?, Point, double, double, double>? SpringOpenFolderRequested;

    /// <summary>
    /// Raised when dragging an App and hovering over another App for 2.0 seconds:
    /// asks MainWindow to create a new folder, open it immediately, and continue dragging inside it!
    /// </summary>
    public event Action<AppItem, AppItem, Pointer?, Point, double, double, double>? SpringCreateAndOpenFolderRequested;

    public LaunchpadPage()
    {
        InitializeComponent();
        CompositionAnimator.EnableTranslation(PagesStrip);

        _hSwipeSnapBackTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(120) };
        _hSwipeSnapBackTimer.Tick += (_, _) =>
        {
            _hSwipeSnapBackTimer.Stop();
            PositionPagesStrip(animate: true);
        };

        _reorderDwellTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(165) };
        _reorderDwellTimer.Tick += (_, _) =>
        {
            _reorderDwellTimer.Stop();
            if (_isDragging && !_isAltLockActive && _folderDropTargetTile is null && _reorderDwellCandidateSlot >= 0)
            {
                CommitLiveReorderPreview(_reorderDwellCandidateSlot);
            }
        };

        // 2-stage GPU spring-hover cue matching macOS LaunchNow v2.0.0:
        // 0.35s quiet grace (fast drop stays clean) -> 1.65s GPU progress ring fill -> 2.0s spring open!
        _springRingCueDelayTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(350) };
        _springRingCueDelayTimer.Tick += (_, _) =>
        {
            _springRingCueDelayTimer.Stop();
            if (_isDragging && _springOpenTargetTile is not null && ReferenceEquals(_springOpenTargetTile, _folderDropTargetTile))
            {
                _springOpenTargetTile.StartSpringHoverRing(1.65);
            }
        };

        _folderSpringOpenTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2.0) };
        _folderSpringOpenTimer.Tick += (_, _) => OnFolderSpringOpenTimerTick();

        Loaded += (_, _) => SetupSearchBarShadow();
        ActualThemeChanged += (_, _) =>
        {
            UpdateSearchBarShadowOpacity();
            RebuildPagesAndDots(animateStrip: false);
        };
    }

    private void SetupSearchBarShadow()
    {
        if (_searchBarShadow is not null) return;
        bool isDark = ActualTheme == ElementTheme.Dark;
        _searchBarShadow = CompositionAnimator.AttachRoundedRectShadow(
            SearchBarShadowHost,
            cornerRadius: 14f,
            blurRadius: 14f,
            offsetY: 3.5f,
            opacity: isDark ? 0.22f : 0.11f);
    }

    private void UpdateSearchBarShadowOpacity()
    {
        if (_searchBarShadow is null) return;
        _searchBarShadow.Opacity = ActualTheme == ElementTheme.Dark ? 0.22f : 0.11f;
    }

    public void Initialize(LaunchpadStore store, PageScrollController scrollController)
    {
        _store = store;
        _scrollController = scrollController;

        _scrollController.NavigatePageRequested += dir =>
        {
            _hSwipeSnapBackTimer.Stop();
            NavigatePage(dir);
        };
        _scrollController.HorizontalPreviewRequested += OnScrollHorizontalPreview;
        _scrollController.SnapBackRequested += () =>
        {
            _hSwipeSnapBackTimer.Stop();
            PositionPagesStrip(animate: true);
        };

        _store.ItemsChanged += OnStoreItemsChanged;
        _store.CurrentPageChanged += OnStoreCurrentPageChanged;
        _store.IconReady += OnIconReady;
        _store.WindowModeChanged += OnWindowModeChanged;
        _store.SettingsChanged += ApplyLocalizationAndModeVisuals;
        LocalizationService.Instance.LanguageChanged += ApplyLocalizationAndModeVisuals;

        ApplyLocalizationAndModeVisuals();
        RebuildPagesAndDots(animateStrip: false);
    }

    public Point ConvertGridViewportPointTo(UIElement target, Point posInGridViewport)
    {
        return GridViewport.TransformToVisual(target).TransformPoint(posInGridViewport);
    }

    public Point ConvertRootPointToGridViewport(UIElement root, Point posInRoot)
    {
        return root.TransformToVisual(GridViewport).TransformPoint(posInRoot);
    }

    public void OnWindowShown()
    {
        _keyboardNavActive = false;
        _selectedIndex = -1;
        _isImeComposing = false;
        ResetScrollState();
        if (_unloadedForBackground)
        {
            _unloadedForBackground = false;
            RebuildPagesAndDots(animateStrip: false);
        }
        else if (_pageCanvases.Count > 0 && !_realizedPages.Contains(_store?.CurrentPage ?? 0))
        {
            EnsurePageRealized(_store?.CurrentPage ?? 0);
        }
        UpdateSelectionVisuals();
        FocusSearchBox();
    }

    /// <summary>
    /// Realizes off-screen neighbor pages AFTER the show animation completes so zero tile construction
    /// steals frames during window open.
    /// </summary>
    public void OnWindowShowAnimationCompleted()
    {
        EnsureAdjacentPagesRealized();
    }

    /// <summary>
    /// Unloads only deep off-screen pages (page &gt; 1) while keeping Pages 0 &amp; 1 tiles and bitmaps
    /// warm in RAM so reopening LaunchNow and swiping to page 2 stay instant without rebuild stutter.
    /// </summary>
    public (HashSet<string> KeepIconPaths, int EvictedPages) UnloadOffscreenPagesForBackground()
    {
        var keepIconPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (_isDragging || _store is null) return (keepIconPaths, 0);

        var toEvict = new List<int>();
        foreach (int p in _realizedPages)
        {
            if (p > 1) toEvict.Add(p);
        }
        foreach (int p in toEvict)
        {
            if (p >= 0 && p < _pageCanvases.Count)
            {
                var canvas = _pageCanvases[p];
                foreach (var child in canvas.Children)
                {
                    if (child is LaunchpadTileControl t) _activeTiles.Remove(t);
                }
                canvas.Children.Clear();
            }
            _realizedPages.Remove(p);
        }

        int warmPageLimit = Math.Min(1, Math.Max(0, _pageCanvases.Count - 1));
        for (int p = 0; p <= warmPageLimit; p++)
        {
            var slice = _store.GetPageSlice(p);
            foreach (var item in slice)
            {
                if (item.IsApp && !string.IsNullOrEmpty(item.App?.CachedIconPath))
                {
                    keepIconPaths.Add(item.App.CachedIconPath);
                }
                else if (item.IsFolder && item.Folder is not null)
                {
                    int n = Math.Min(4, item.Folder.Apps.Count);
                    for (int i = 0; i < n; i++)
                    {
                        if (!string.IsNullOrEmpty(item.Folder.Apps[i].CachedIconPath))
                        {
                            keepIconPaths.Add(item.Folder.Apps[i].CachedIconPath!);
                        }
                    }
                }
            }
        }
        return (keepIconPaths, toEvict.Count);
    }

    public void OnWindowHidden()
    {
        CancelActiveDrag(restoreVisuals: true);
        ResetScrollState();
        _keyboardNavActive = false;
        _selectedIndex = -1;
        _isImeComposing = false;

        // Clear SearchBox focus before hiding so active Chinese IME composition closes cleanly
        // and the next open forces a fresh Unfocused -> Focused TSF IME re-attachment.
        if (SearchBox.FocusState != FocusState.Unfocused)
        {
            SettingsButton.Focus(FocusState.Programmatic);
        }

        if (_store is not null)
        {
            _suppressPageChangeAnimation = true;
            try
            {
                if (!string.IsNullOrEmpty(SearchBox.Text))
                {
                    SearchBox.Text = string.Empty;
                }
                if (!string.IsNullOrEmpty(_store.SearchText))
                {
                    _store.SearchText = string.Empty;
                }
                _store.CurrentPage = 0;
            }
            finally
            {
                _suppressPageChangeAnimation = false;
            }
            EnsurePageRealized(0);
        }
        PositionPagesStrip(animate: false);
    }

    public void SetFolderDimmed(bool dimmed)
    {
        MainContentLayer.IsHitTestVisible = !dimmed;
        CompositionAnimator.AnimateBackgroundDimForFolder(MainContentLayer, dimmed);
    }

    public void FocusSearchBox()
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            SearchBox.Focus(FocusState.Programmatic);
        });
    }

    private void ResetScrollState()
    {
        _hSwipeSnapBackTimer.Stop();
        _scrollController?.Reset();
    }

    private void OnScrollHorizontalPreview(double rawOffset, bool canFlipInDir)
    {
        if (_store is null || _viewportWidth <= 0) return;

        double pageStride = _viewportWidth + PageSpacing;
        double visualOffset = canFlipInDir
            ? Math.Clamp(rawOffset, -pageStride * 0.42, pageStride * 0.42)
            : RubberBand(rawOffset, pageStride);

        double baseOffset = -_store.CurrentPage * pageStride;
        CompositionAnimator.SetTranslationXImmediate(PagesStrip, (float)(baseOffset + visualOffset));
        _hSwipeSnapBackTimer.Stop();
        _hSwipeSnapBackTimer.Start();
    }

    private static double RubberBand(double x, double limit)
    {
        double d = Math.Abs(x);
        double res = (0.45 * d) / (d + limit) * limit;
        return x >= 0 ? res : -res;
    }

    // -------------------------------------------------------------------------
    // External Handoff Drag (Folder -> Outer Grid seamless continuation!)
    // -------------------------------------------------------------------------
    public void BeginExternalHandoffDrag(AppItem app, Pointer? pointer, Point posInViewport)
    {
        if (_store is null) return;

        _isDragging = true;
        _isExternalHandoffDrag = true;
        _activePointer = pointer;
        _draggingItem = LaunchpadItem.FromApp(app);
        _dragOriginalGlobalIndex = -1; // Detached from folder; not currently on grid
        _dragPendingTargetSlot = -1;
        _reorderDwellCandidateSlot = -1;
        _reorderDwellTimer.Stop();
        StopFolderSpringOpenTimer();
        _createdExtraDragPage = false;
        _keyboardNavActive = false;
        _selectedIndex = -1;
        _lastDragPosInViewport = posInViewport;

        RebuildPagesAndDots(animateStrip: false);
        foreach (var t in _activeTiles) t.AllowHover = false;

        UpdateDragCore(posInViewport);
    }

    public void UpdateExternalHandoffDrag(Point posInViewport)
    {
        if (!_isDragging || !_isExternalHandoffDrag) return;
        UpdateDragCore(posInViewport);
    }

    public void CommitExternalHandoffDrag(AppItem app, out LaunchpadItem? landedItem, out bool mergedIntoFolder)
    {
        landedItem = null;
        mergedIntoFolder = false;

        if (_store is null)
        {
            CleanupDragVisualsOnly();
            return;
        }

        var folderTarget = _folderDropTargetItem;
        int targetSlot = _dragPendingTargetSlot >= 0 ? _dragPendingTargetSlot : _reorderDwellCandidateSlot;
        bool wasAltLock = _isAltLockActive;

        CleanupDragVisualsOnly();

        if (folderTarget is not null)
        {
            if (folderTarget.IsApp && folderTarget.App is not null)
            {
                var created = _store.CreateFolder(app, folderTarget.App);
                if (created is not null)
                {
                    landedItem = LaunchpadItem.FromFolder(created);
                    mergedIntoFolder = true;
                }
                return;
            }
            if (folderTarget.IsFolder && folderTarget.Folder is not null)
            {
                _store.AddAppToFolder(app, folderTarget.Folder);
                landedItem = LaunchpadItem.FromFolder(folderTarget.Folder);
                mergedIntoFolder = true;
                return;
            }
        }

        if (!wasAltLock && targetSlot >= 0)
        {
            _store.InsertDetachedApp(app, targetSlot);
        }
        else
        {
            int pageEndSlot = (_store.CurrentPage + 1) * LaunchpadStore.ItemsPerPage - 1;
            _store.InsertDetachedApp(app, pageEndSlot);
        }
        landedItem = LaunchpadItem.FromApp(app);
    }

    public bool TryGetItemCellTopLeftInRoot(LaunchpadItem item, UIElement targetRoot, out Point topLeft)
    {
        topLeft = default;
        if (_store is null) return false;

        int globalIdx = -1;
        for (int i = 0; i < _store.FilteredItems.Count; i++)
        {
            if (_store.FilteredItems[i].Equals(item)) { globalIdx = i; break; }
        }
        if (globalIdx < 0) return false;

        int page = globalIdx / LaunchpadStore.ItemsPerPage;
        if (page != _store.CurrentPage) return false;

        var cellPt = GetCellTopLeft(globalIdx % LaunchpadStore.ItemsPerPage);
        try
        {
            topLeft = GridViewport.TransformToVisual(targetRoot).TransformPoint(cellPt);
            return true;
        }
        catch
        {
            return false;
        }
    }

    public void SetTileHiddenByItem(LaunchpadItem? item)
    {
        foreach (var tile in _activeTiles)
        {
            bool hide = item is not null && tile.Item.Equals(item);
            tile.Opacity = hide ? 0.0 : 1.0;
        }
    }

    // -------------------------------------------------------------------------
    // Keyboard Navigation
    // -------------------------------------------------------------------------
    public bool HandleWindowKeyDown(VirtualKey key, bool shiftDown, bool ctrlDown)
    {
        if (_store is null) return false;
        if (_store.OpenFolder is not null || _store.IsSettingsOpen || _store.IsWelcomeOpen) return false;

        if (_isDragging)
        {
            if (key == VirtualKey.Escape)
            {
                CancelActiveDrag(restoreVisuals: true);
                return true;
            }
            return false;
        }

        if (key == VirtualKey.Escape)
        {
            if (!string.IsNullOrEmpty(SearchBox.Text))
            {
                SearchBox.Text = string.Empty;
                _store.SearchText = string.Empty;
                return true;
            }
            RequestDismissWindow?.Invoke();
            return true;
        }

        if (ctrlDown)
        {
            if (key == VirtualKey.F)
            {
                FocusSearchBox();
                return true;
            }
            if ((int)key == 188) // Ctrl + , -> Settings (matches macOS Cmd+,)
            {
                RequestOpenSettings?.Invoke();
                return true;
            }
            if (key == VirtualKey.R) // Ctrl + R -> Refresh apps (matches macOS Cmd+R)
            {
                _ = _store.ScanApplicationsAsync();
                return true;
            }
            if (string.IsNullOrEmpty(_store.SearchText) && key >= VirtualKey.Number1 && key <= VirtualKey.Number9)
            {
                int targetPage = (int)key - (int)VirtualKey.Number1;
                if (targetPage < _store.PageCount)
                {
                    _store.CurrentPage = targetPage;
                    if (_keyboardNavActive) ActivateKeyboardSelectionAtCurrentPageStart();
                    return true;
                }
            }
        }

        if (_store.FilteredItems.Count == 0) return false;

        if (key == VirtualKey.Tab)
        {
            if (!_keyboardNavActive)
            {
                ActivateKeyboardSelectionAtCurrentPageStart();
                return true;
            }

            NavigatePage(shiftDown ? -1 : 1);
            ActivateKeyboardSelectionAtCurrentPageStart();
            return true;
        }

        if (key == VirtualKey.PageDown)
        {
            NavigatePage(1);
            if (_keyboardNavActive) ActivateKeyboardSelectionAtCurrentPageStart();
            return true;
        }

        if (key == VirtualKey.PageUp)
        {
            NavigatePage(-1);
            if (_keyboardNavActive) ActivateKeyboardSelectionAtCurrentPageStart();
            return true;
        }

        if (shiftDown && key == VirtualKey.Left)
        {
            NavigatePage(-1);
            if (_keyboardNavActive) ActivateKeyboardSelectionAtCurrentPageStart();
            return true;
        }

        if (shiftDown && key == VirtualKey.Right)
        {
            NavigatePage(1);
            if (_keyboardNavActive) ActivateKeyboardSelectionAtCurrentPageStart();
            return true;
        }

        if (key == VirtualKey.Down)
        {
            if (!_keyboardNavActive)
            {
                ActivateKeyboardSelectionAtCurrentPageStart();
                return true;
            }
            MoveKeyboardSelection(0, 1);
            return true;
        }

        if (key == VirtualKey.Up && _keyboardNavActive && SearchBox.FocusState == FocusState.Unfocused)
        {
            int local = _selectedIndex % LaunchpadStore.ItemsPerPage;
            if (local < LaunchpadStore.Columns)
            {
                _keyboardNavActive = false;
                _selectedIndex = -1;
                UpdateSelectionVisuals();
                FocusSearchBox();
                return true;
            }
            MoveKeyboardSelection(0, -1);
            return true;
        }

        if (key == VirtualKey.Left && _keyboardNavActive && SearchBox.FocusState == FocusState.Unfocused)
        {
            MoveKeyboardSelection(-1, 0);
            return true;
        }

        if (key == VirtualKey.Right && _keyboardNavActive && SearchBox.FocusState == FocusState.Unfocused)
        {
            MoveKeyboardSelection(1, 0);
            return true;
        }

        if (key == VirtualKey.Enter)
        {
            if (!_keyboardNavActive)
            {
                if (!string.IsNullOrWhiteSpace(_store.SearchText))
                {
                    var first = _store.FilteredItems.FirstOrDefault(i => !i.IsEmpty);
                    if (first is not null)
                    {
                        ActivateItem(first, byKeyboard: true);
                        return true;
                    }
                }
                ActivateKeyboardSelectionAtCurrentPageStart();
                return true;
            }

            if (_selectedIndex >= 0 && _selectedIndex < _store.FilteredItems.Count)
            {
                var item = _store.FilteredItems[_selectedIndex];
                if (!item.IsEmpty)
                {
                    ActivateItem(item, byKeyboard: true);
                    return true;
                }
            }
        }

        return false;
    }

    private void ActivateKeyboardSelectionAtCurrentPageStart()
    {
        if (_store is null) return;
        int start = _store.CurrentPage * LaunchpadStore.ItemsPerPage;
        int idx = FindNextNonEmptyIndex(start, 1);
        if (idx < 0) idx = FindNextNonEmptyIndex(Math.Min(start, _store.FilteredItems.Count - 1), -1);
        if (idx >= 0)
        {
            _keyboardNavActive = true;
            _selectedIndex = idx;
            SettingsButton.Focus(FocusState.Programmatic);
            UpdateSelectionVisuals();
        }
    }

    private void MoveKeyboardSelection(int dx, int dy)
    {
        if (_store is null || _selectedIndex < 0) return;

        int next = dy == 0 ? _selectedIndex + dx : _selectedIndex + dy * LaunchpadStore.Columns;
        if (next < 0 || next >= _store.FilteredItems.Count) return;

        if (_store.FilteredItems[next].IsEmpty)
        {
            int dir = (dx != 0 ? dx : dy) > 0 ? 1 : -1;
            next = FindNextNonEmptyIndex(next, dir);
            if (next < 0) return;
        }

        _selectedIndex = next;
        int targetPage = _selectedIndex / LaunchpadStore.ItemsPerPage;
        if (targetPage != _store.CurrentPage)
        {
            _store.CurrentPage = targetPage;
        }
        UpdateSelectionVisuals();
    }

    private int FindNextNonEmptyIndex(int start, int dir)
    {
        if (_store is null) return -1;
        for (int i = start; i >= 0 && i < _store.FilteredItems.Count; i += dir)
        {
            if (!_store.FilteredItems[i].IsEmpty) return i;
        }
        return -1;
    }

    private void UpdateSelectionVisuals()
    {
        for (int i = 0; i < _activeTiles.Count; i++)
        {
            var tile = _activeTiles[i];
            int globalIdx = tile.Tag is int g ? g : -1;
            tile.IsSelected = _keyboardNavActive && globalIdx == _selectedIndex;
        }
    }

    private void ApplyLocalizationAndModeVisuals()
    {
        if (_store is null) return;
        var loc = LocalizationService.Instance;
        bool isFullscreen = _store.Settings.IsFullscreenMode;

        SearchBox.PlaceholderText = loc["SearchPlaceholder"];
        LockModeText.Text = loc["LockModeActive"];
        ToolTipService.SetToolTip(SettingsButton, loc["SettingsTooltip"]);

        if (isFullscreen)
        {
            double hPad = Math.Max(48, ActualWidth * 0.065);
            double topPad = Math.Max(28, ActualHeight * 0.042);
            TopBarGrid.Margin = new Thickness(hPad, topPad, hPad, 14);
            SearchBarContainer.HorizontalAlignment = HorizontalAlignment.Center;
            SearchBarContainer.Width = 340;
            Grid.SetColumnSpan(SearchBarContainer, 2);
            HeaderDivider.Visibility = Visibility.Collapsed;
            PageDotsPanel.Margin = new Thickness(0, 14, 0, Math.Max(28, ActualHeight * 0.048));
        }
        else
        {
            TopBarGrid.Margin = new Thickness(24, 18, 24, 10);
            SearchBarContainer.HorizontalAlignment = HorizontalAlignment.Stretch;
            SearchBarContainer.Width = double.NaN;
            Grid.SetColumnSpan(SearchBarContainer, 1);
            HeaderDivider.Visibility = Visibility.Visible;
            PageDotsPanel.Margin = new Thickness(0, 8, 0, 16);
        }

        UpdateEmptyStateText();
    }

    private void UpdateEmptyStateText()
    {
        if (_store is null) return;
        var loc = LocalizationService.Instance;
        bool hasSearch = !string.IsNullOrWhiteSpace(_store.SearchText);
        EmptyStateIcon.Glyph = hasSearch ? "\uE721" : "\uE71D";
        EmptyStateText.Text = hasSearch ? loc["NoAppsFound"] : loc["NoAppsEmpty"];
    }

    private void OnWindowModeChanged(bool _)
    {
        ApplyLocalizationAndModeVisuals();
        RebuildPagesAndDots(animateStrip: false);
    }

    private void OnStoreItemsChanged()
    {
        if (_isDragging) return;
        RebuildPagesAndDots(animateStrip: false);
    }

    private void OnStoreCurrentPageChanged(int _)
    {
        UpdatePageDotsVisual();
        if (_suppressPageChangeAnimation)
        {
            PositionPagesStrip(animate: false);
            return;
        }
        // Zero-rebuild smooth slide: defer neighbor page construction until after GPU slide settles!
        PositionPagesStrip(animate: true, onCompleted: EnsureAdjacentPagesRealized);
    }

    private void OnIconReady(AppItem app)
    {
        if (_store is null) return;
        foreach (var tile in _activeTiles)
        {
            tile.RefreshIconIfMatching(app, _store.IconCache);
        }
    }

    private void GridViewport_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (e.NewSize.Width <= 0 || e.NewSize.Height <= 0) return;

        bool sizeChanged = Math.Abs(e.NewSize.Width - _viewportWidth) >= 0.5
            || Math.Abs(e.NewSize.Height - _viewportHeight) >= 0.5;
        if (!sizeChanged && _pageCanvases.Count > 0) return;

        _viewportWidth = e.NewSize.Width;
        _viewportHeight = e.NewSize.Height;

        PagesClipHost.Clip = new RectangleGeometry
        {
            Rect = new Rect(0, 0, _viewportWidth, _viewportHeight)
        };

        ApplyLocalizationAndModeVisuals();
        RebuildPagesAndDots(animateStrip: false);
    }

    private void ComputeGridMetrics()
    {
        if (_store is null || _viewportWidth <= 0 || _viewportHeight <= 0) return;

        bool isFullscreen = _store.Settings.IsFullscreenMode;
        double padX = isFullscreen ? Math.Max(48, _viewportWidth * 0.075) : 24;
        double padY = isFullscreen ? Math.Max(14, _viewportHeight * 0.025) : 10;

        _colGap = isFullscreen ? 20 : 12;
        _rowGap = isFullscreen ? 18 : 10;

        double usableW = Math.Max(280, _viewportWidth - padX * 2);
        double usableH = Math.Max(200, _viewportHeight - padY * 2);

        _cellWidth = Math.Max(64, (usableW - _colGap * (LaunchpadStore.Columns - 1)) / LaunchpadStore.Columns);
        _cellHeight = Math.Max(68, (usableH - _rowGap * (LaunchpadStore.Rows - 1)) / LaunchpadStore.Rows);

        double baseIcon = Math.Min(_cellWidth * 0.78, (_cellHeight - (_store.Settings.ShowAppNameBelowIcon ? 32 : 8)) * 0.94);
        _iconSize = Math.Clamp(baseIcon * _store.Settings.IconScale, 36, 120);

        double totalGridW = LaunchpadStore.Columns * _cellWidth + (LaunchpadStore.Columns - 1) * _colGap;
        double totalGridH = LaunchpadStore.Rows * _cellHeight + (LaunchpadStore.Rows - 1) * _rowGap;
        _gridOffsetX = Math.Max(0, (_viewportWidth - totalGridW) * 0.5);
        _gridOffsetY = Math.Max(0, (_viewportHeight - totalGridH) * 0.45);
    }

    private Point GetCellTopLeft(int localSlotIndex)
    {
        int col = localSlotIndex % LaunchpadStore.Columns;
        int row = localSlotIndex / LaunchpadStore.Columns;
        double x = _gridOffsetX + col * (_cellWidth + _colGap);
        double y = _gridOffsetY + row * (_cellHeight + _rowGap);
        return new Point(x, y);
    }

    private Point GetVisualIconCenter(int localSlotIndex)
    {
        var tl = GetCellTopLeft(localSlotIndex);
        bool showLabel = _store?.Settings.ShowAppNameBelowIcon ?? true;
        double approxLabelH = showLabel ? 28.0 : 0.0;
        double stackH = _iconSize + (showLabel ? 7.0 + approxLabelH : 0.0);
        double stackTop = tl.Y + Math.Max(0, (_cellHeight - stackH) * 0.5);
        return new Point(tl.X + _cellWidth * 0.5, stackTop + _iconSize * 0.5);
    }

    private void RebuildPagesAndDots(bool animateStrip)
    {
        if (_store is null || _viewportWidth <= 0 || _viewportHeight <= 0) return;

        ComputeGridMetrics();

        PagesStrip.Children.Clear();
        _pageCanvases.Clear();
        _realizedPages.Clear();
        _activeTiles.Clear();

        bool hasItems = _store.FilteredItems.Any(i => !i.IsEmpty);
        EmptyStatePanel.Visibility = hasItems ? Visibility.Collapsed : Visibility.Visible;
        UpdateEmptyStateText();

        int pageCount = _store.PageCount;

        for (int p = 0; p < pageCount; p++)
        {
            var pageCanvas = new Canvas
            {
                Width = _viewportWidth,
                Height = _viewportHeight,
                Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
                Margin = new Thickness(0, 0, p < pageCount - 1 ? PageSpacing : 0, 0)
            };

            _pageCanvases.Add(pageCanvas);
            PagesStrip.Children.Add(pageCanvas);
        }

        EnsureAdjacentPagesRealized();
        RebuildPageDots();
        PositionPagesStrip(animate: animateStrip);
    }

    private void EnsureAdjacentPagesRealized()
    {
        if (_store is null || _pageCanvases.Count == 0) return;

        int current = _store.CurrentPage;
        bool showLabel = _store.Settings.ShowAppNameBelowIcon;

        if (!_isDragging)
        {
            var toEvict = new List<int>();
            foreach (int p in _realizedPages)
            {
                if (Math.Abs(p - current) > 1) toEvict.Add(p);
            }

            foreach (int p in toEvict)
            {
                if (p >= 0 && p < _pageCanvases.Count)
                {
                    var canvas = _pageCanvases[p];
                    foreach (var child in canvas.Children)
                    {
                        if (child is LaunchpadTileControl t) _activeTiles.Remove(t);
                    }
                    canvas.Children.Clear();
                }
                _realizedPages.Remove(p);
            }
        }

        int startP = Math.Max(0, current - 1);
        int endP = Math.Min(_pageCanvases.Count - 1, current + 1);
        for (int p = startP; p <= endP; p++)
        {
            EnsurePageRealized(p);
        }
    }

    private void EnsurePageRealized(int p)
    {
        if (_store is null || p < 0 || p >= _pageCanvases.Count || _realizedPages.Contains(p)) return;

        bool showLabel = _store.Settings.ShowAppNameBelowIcon;
        var pageCanvas = _pageCanvases[p];
        var slice = _store.GetPageSlice(p);
        for (int localIdx = 0; localIdx < slice.Count; localIdx++)
        {
            var item = slice[localIdx];
            if (item.IsEmpty) continue;

            int globalIdx = p * LaunchpadStore.ItemsPerPage + localIdx;
            var tile = new LaunchpadTileControl(item, _store.IconCache, this, _iconSize, _cellWidth, _cellHeight, showLabel)
            {
                Tag = globalIdx,
                IsSelected = _keyboardNavActive && globalIdx == _selectedIndex
            };

            var pos = GetCellTopLeft(localIdx);
            Canvas.SetLeft(tile, pos.X);
            Canvas.SetTop(tile, pos.Y);

            AttachTileContextMenu(tile, item);

            pageCanvas.Children.Add(tile);
            _activeTiles.Add(tile);
        }

        _realizedPages.Add(p);
    }

    private void RebuildPageDots()
    {
        PageDotsPanel.Children.Clear();
        if (_store is null) return;

        int pageCount = _store.PageCount;
        if (pageCount <= 1)
        {
            PageDotsPanel.Visibility = Visibility.Collapsed;
            return;
        }

        PageDotsPanel.Visibility = Visibility.Visible;
        for (int i = 0; i < pageCount; i++)
        {
            int pageIdx = i;
            bool isActive = pageIdx == _store.CurrentPage;

            var dot = new Border
            {
                Width = isActive ? 20 : 7,
                Height = 7,
                CornerRadius = new CornerRadius(3.5),
                Background = ThemeBrushHelper.GetBrush(this, isActive ? "LaunchNowDotActiveBrush" : "LaunchNowDotInactiveBrush")
            };

            var hitHost = new Border
            {
                Padding = new Thickness(4, 6, 4, 6),
                Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
                Child = dot
            };
            hitHost.PointerEntered += (_, _) => CompositionAnimator.AnimateSpringScale(dot, 1.18f, 0.78f, 40);
            hitHost.PointerExited += (_, _) => CompositionAnimator.AnimateSpringScale(dot, 1.0f, 0.80f, 42);
            hitHost.Tapped += (_, e) =>
            {
                e.Handled = true;
                if (_store is not null) _store.CurrentPage = pageIdx;
            };
            PageDotsPanel.Children.Add(hitHost);
        }
    }

    private void UpdatePageDotsVisual()
    {
        if (_store is null) return;
        if (PageDotsPanel.Children.Count != _store.PageCount)
        {
            RebuildPageDots();
            return;
        }

        for (int i = 0; i < PageDotsPanel.Children.Count; i++)
        {
            if (PageDotsPanel.Children[i] is Border host && host.Child is Border dot)
            {
                bool active = i == _store.CurrentPage;
                dot.Width = active ? 20 : 7;
                dot.Background = ThemeBrushHelper.GetBrush(this, active ? "LaunchNowDotActiveBrush" : "LaunchNowDotInactiveBrush");
            }
        }
    }

    private void PositionPagesStrip(bool animate, Action? onCompleted = null)
    {
        if (_store is null || _viewportWidth <= 0) return;
        double targetX = -_store.CurrentPage * (_viewportWidth + PageSpacing);
        if (animate)
        {
            CompositionAnimator.AnimateTranslationX(PagesStrip, (float)targetX, useSpring: true, onCompleted: onCompleted);
        }
        else
        {
            CompositionAnimator.SetTranslationXImmediate(PagesStrip, (float)targetX);
            onCompleted?.Invoke();
        }
    }

    private void NavigatePage(int delta)
    {
        if (_store is null || _store.PageCount <= 1) return;
        int next = Math.Clamp(_store.CurrentPage + delta, 0, _store.PageCount - 1);
        _store.CurrentPage = next;
    }

    // -------------------------------------------------------------------------
    // Context Menus
    // -------------------------------------------------------------------------
    private void AttachTileContextMenu(LaunchpadTileControl tile, LaunchpadItem item)
    {
        if (_store is null) return;

        tile.RightTapped += (_, e) =>
        {
            e.Handled = true;
            if (_isDragging) return;

            var loc = LocalizationService.Instance;
            var flyout = new MenuFlyout();

            if (item.IsApp && item.App is not null)
            {
                var app = item.App;

                var openItem = new MenuFlyoutItem { Text = loc["Open"], Icon = new FontIcon { Glyph = "\uE8A7" } };
                openItem.Click += (_, _) => RequestLaunchApp?.Invoke(app, false);
                flyout.Items.Add(openItem);

                if (!app.IsPackagedApp)
                {
                    var adminItem = new MenuFlyoutItem { Text = loc["RunAsAdmin"], Icon = new FontIcon { Glyph = "\uE7EF" } };
                    adminItem.Click += (_, _) => RequestLaunchApp?.Invoke(app, true);
                    flyout.Items.Add(adminItem);

                    var locItem = new MenuFlyoutItem { Text = loc["OpenFileLocation"], Icon = new FontIcon { Glyph = "\uED25" } };
                    locItem.Click += (_, _) => LaunchpadStore.OpenFileLocation(app);
                    flyout.Items.Add(locItem);
                }

                var folders = _store.Folders;
                if (folders.Count > 0)
                {
                    flyout.Items.Add(new MenuFlyoutSeparator());
                    var moveSub = new MenuFlyoutSubItem
                    {
                        Text = loc["MoveToFolder"],
                        Icon = new FontIcon { Glyph = "\uE8B7" }
                    };
                    foreach (var folder in folders)
                    {
                        var f = folder;
                        var fItem = new MenuFlyoutItem { Text = f.Name, Icon = new FontIcon { Glyph = "\uE8B7" } };
                        fItem.Click += (_, _) => _store.AddAppToFolder(app, f);
                        moveSub.Items.Add(fItem);
                    }
                    flyout.Items.Add(moveSub);
                }

                flyout.Items.Add(new MenuFlyoutSeparator());
                var hideItem = new MenuFlyoutItem { Text = loc["HideApp"], Icon = new FontIcon { Glyph = "\uED1A" } };
                hideItem.Click += (_, _) => _store.SetAppHidden(app, true);
                flyout.Items.Add(hideItem);
            }
            else if (item.IsFolder && item.Folder is not null)
            {
                var folder = item.Folder;

                var openItem = new MenuFlyoutItem { Text = loc["OpenFolder"], Icon = new FontIcon { Glyph = "\uE838" } };
                openItem.Click += (_, _) => RequestOpenFolder?.Invoke(folder, false);
                flyout.Items.Add(openItem);

                var renameItem = new MenuFlyoutItem { Text = loc["RenameFolder"], Icon = new FontIcon { Glyph = "\uE8AC" } };
                renameItem.Click += (_, _) => RequestOpenFolder?.Invoke(folder, true);
                flyout.Items.Add(renameItem);

                flyout.Items.Add(new MenuFlyoutSeparator());
                var disbandItem = new MenuFlyoutItem { Text = loc["DisbandFolder"], Icon = new FontIcon { Glyph = "\uE74D" } };
                disbandItem.Click += (_, _) => _store.DisbandFolder(folder);
                flyout.Items.Add(disbandItem);
            }

            flyout.ShowAt(tile, e.GetPosition(tile));
        };
    }

    // -------------------------------------------------------------------------
    // Fullscreen Blank-Area Dismiss + Vertical Wheel + Local Grid Drag
    // -------------------------------------------------------------------------
    private void StopDismissPropagation_PointerPressed(object sender, PointerRoutedEventArgs e)
    {
        e.Handled = true;
    }

    private void MainContentLayer_PointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (e.Handled || _store is null || _isDragging) return;
        if (_store.OpenFolder is not null || _store.IsSettingsOpen || _store.IsWelcomeOpen) return;
        if (!e.GetCurrentPoint(MainContentLayer).Properties.IsLeftButtonPressed) return;

        if (_store.Settings.IsFullscreenMode)
        {
            RequestDismissWindow?.Invoke();
            e.Handled = true;
        }
    }

    private void MainContentLayer_PointerWheelChanged(object sender, PointerRoutedEventArgs e)
    {
        if (_store is null || _scrollController is null || _store.OpenFolder is not null || _store.IsSettingsOpen || _store.IsWelcomeOpen || _isDragging)
        {
            return;
        }
        if (_store.PageCount <= 1) return;

        var props = e.GetCurrentPoint(MainContentLayer).Properties;
        int delta = props.MouseWheelDelta;
        if (delta == 0) return;

        _scrollController.HandleWheel(
            delta,
            props.IsHorizontalMouseWheel,
            _store.Settings.ScrollSensitivity,
            _store.CurrentPage,
            _store.PageCount);

        e.Handled = true;
    }

    private void GridViewport_PointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (_store is null || _store.OpenFolder is not null || _store.IsSettingsOpen || _store.IsWelcomeOpen) return;
        if (_isExternalHandoffDrag) return;

        var point = e.GetCurrentPoint(GridViewport);
        if (!point.Properties.IsLeftButtonPressed) return;

        var pos = point.Position;
        var hitTile = FindTileOnCurrentPageAt(pos);

        if (hitTile is null)
        {
            if (_store.Settings.IsFullscreenMode)
            {
                RequestDismissWindow?.Invoke();
                e.Handled = true;
            }
            return;
        }

        e.Handled = true;
        _pointerDownOnTile = true;
        _pointerDownPos = pos;
        _pointerDownTile = hitTile;
        _pointerDownItem = hitTile.Item;
        _activePointer = e.Pointer;
        _capturedPointerId = e.Pointer.PointerId;
        GridViewport.CapturePointer(e.Pointer);
    }

    private void GridViewport_PointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (_isExternalHandoffDrag) return;
        if (!_pointerDownOnTile && !_isDragging) return;
        if (e.Pointer.PointerId != _capturedPointerId) return;
        if (_store is null) return;

        var pos = e.GetCurrentPoint(GridViewport).Position;

        if (!_isDragging)
        {
            if (!string.IsNullOrWhiteSpace(_store.SearchText)) return;

            double dx = pos.X - _pointerDownPos.X;
            double dy = pos.Y - _pointerDownPos.Y;
            if (Math.Sqrt(dx * dx + dy * dy) >= DragStartThresholdPx && _pointerDownItem is not null && _pointerDownTile is not null)
            {
                BeginLocalDrag(_pointerDownItem, _pointerDownTile, pos);
            }
            return;
        }

        UpdateDragCore(pos);
    }

    private void GridViewport_PointerReleased(object sender, PointerRoutedEventArgs e)
    {
        if (_isExternalHandoffDrag) return;
        if (e.Pointer.PointerId != _capturedPointerId && !_isDragging && !_pointerDownOnTile) return;

        try { GridViewport.ReleasePointerCapture(e.Pointer); } catch { }

        if (_isDragging)
        {
            CommitLocalDrag();
        }
        else if (_pointerDownOnTile && _pointerDownItem is not null)
        {
            var clicked = _pointerDownItem;
            ClearPointerDownState();
            ActivateItem(clicked, byKeyboard: false);
            return;
        }

        ClearPointerDownState();
    }

    private void GridViewport_PointerCanceled(object sender, PointerRoutedEventArgs e)
    {
        if (_isExternalHandoffDrag) return;
        if (_isDragging)
        {
            CancelActiveDrag(restoreVisuals: true);
        }
        ClearPointerDownState();
    }

    private void BeginLocalDrag(LaunchpadItem item, LaunchpadTileControl sourceTile, Point pos)
    {
        if (_store is null) return;

        _isDragging = true;
        _isExternalHandoffDrag = false;
        _draggingItem = item;
        int fallbackIdx = -1;
        for (int i = 0; i < _store.Items.Count; i++)
        {
            if (_store.Items[i].Equals(item)) { fallbackIdx = i; break; }
        }
        _dragOriginalGlobalIndex = sourceTile.Tag is int g ? g : fallbackIdx;
        _dragPendingTargetSlot = -1;
        _reorderDwellCandidateSlot = -1;
        _reorderDwellTimer.Stop();
        StopFolderSpringOpenTimer();
        _createdExtraDragPage = false;
        _keyboardNavActive = false;
        _selectedIndex = -1;

        foreach (var t in _activeTiles) t.AllowHover = false;
        sourceTile.Opacity = 0.0;

        _dragPreviewTile = LaunchpadTileControl.CreateDragPreview(
            item,
            _store.IconCache,
            this,
            _iconSize,
            _cellWidth,
            _cellHeight,
            _store.Settings.ShowAppNameBelowIcon);

        DragOverlayCanvas.Children.Clear();
        DragOverlayCanvas.Children.Add(_dragPreviewTile);
        DragOverlayCanvas.Visibility = Visibility.Visible;

        PositionDragPreview(pos);
        CompositionAnimator.AnimateSpringScale(_dragPreviewTile, 1.16f, dampingRatio: 0.7f, periodMs: 42);
    }

    private void UpdateDragCore(Point pos)
    {
        if (_store is null || _draggingItem is null) return;

        _lastDragPosInViewport = pos;
        if (!_isExternalHandoffDrag)
        {
            PositionDragPreview(pos);
        }

        // Live Alt Lock Mode detection (sync lock badge on drag preview + floating indicator)
        bool altDown = Win32Interop.IsAltKeyDown();
        if (altDown != _isAltLockActive)
        {
            _isAltLockActive = altDown;
            LockModeBanner.Visibility = altDown ? Visibility.Visible : Visibility.Collapsed;
            if (_dragPreviewTile is not null) _dragPreviewTile.ShowLockBadge = altDown;
            AltLockModeChanged?.Invoke(altDown);
            if (altDown)
            {
                _reorderDwellTimer.Stop();
                _reorderDwellCandidateSlot = -1;
                _dragPendingTargetSlot = -1;
                ResetCurrentPageTileShifts();
            }
        }

        // Edge page flip during drag
        TryDragEdgeFlip(pos);

        int page = _store.CurrentPage;
        int pageStart = page * LaunchpadStore.ItemsPerPage;
        int currentPageItemCount = _store.GetPageSlice(page).Count(x => !x.IsEmpty);

        // 1. Generous visual-icon-center hit-test against every currently displayed tile on this page
        LaunchpadTileControl? candidateFolderTarget = null;
        LaunchpadItem? candidateFolderItem = null;

        if (_draggingItem.IsApp)
        {
            double bestDist = double.MaxValue;
            foreach (var tile in _activeTiles)
            {
                if (tile.Tag is not int globalIdx) continue;
                if (globalIdx / LaunchpadStore.ItemsPerPage != page) continue;
                if (tile.Item.Equals(_draggingItem)) continue;

                int visualSlot = GetVisualSlotForTile(globalIdx, page);
                var iconCenter = GetVisualIconCenter(visualSlot);

                double dx = Math.Abs(pos.X - iconCenter.X);
                double dy = Math.Abs(pos.Y - iconCenter.Y);
                double dist = Math.Sqrt(dx * dx + dy * dy);

                double mergeRadius = _isAltLockActive
                    ? Math.Max(_iconSize * 0.90, _cellWidth * 0.48)
                    : (tile.Item.IsFolder ? _iconSize * 0.82 : _iconSize * 0.68);

                if (dist <= mergeRadius && dist < bestDist)
                {
                    bestDist = dist;
                    candidateFolderTarget = tile;
                    candidateFolderItem = tile.Item;
                }
            }
        }

        if (!ReferenceEquals(candidateFolderTarget, _folderDropTargetTile))
        {
            // ALWAYS stop & dispose any previous ring/timer immediately before switching targets!
            StopFolderSpringOpenTimer();

            if (_folderDropTargetTile is not null) _folderDropTargetTile.IsFolderDropTarget = false;
            _folderDropTargetTile = candidateFolderTarget;
            _folderDropTargetItem = candidateFolderItem;
            if (_folderDropTargetTile is not null) _folderDropTargetTile.IsFolderDropTarget = true;

            // Start 2-stage spring-open timer (0.35s grace -> 1.65s GPU progress ring -> 2.0s open)
            if (_folderDropTargetItem is not null && (_folderDropTargetItem.IsFolder || _folderDropTargetItem.IsApp) && _draggingItem.IsApp)
            {
                _springOpenTargetItem = _folderDropTargetItem;
                _springOpenTargetTile = _folderDropTargetTile;
                _springRingCueDelayTimer.Start();
                _folderSpringOpenTimer.Start();
            }
        }

        if (_folderDropTargetTile is not null)
        {
            _reorderDwellTimer.Stop();
            _reorderDwellCandidateSlot = -1;
            return;
        }

        if (_isAltLockActive)
        {
            _reorderDwellTimer.Stop();
            _reorderDwellCandidateSlot = -1;
            _dragPendingTargetSlot = -1;
            ResetCurrentPageTileShifts();
            return;
        }

        // 2. Reorder slot determination
        int localSlot = HitTestLocalSlot(pos);
        if (localSlot >= 0)
        {
            int maxLocal = Math.Max(0, Math.Min(LaunchpadStore.ItemsPerPage - 1, currentPageItemCount - 1));
            bool insertingExternalOrCrossPage = _dragOriginalGlobalIndex < 0 || (_dragOriginalGlobalIndex / LaunchpadStore.ItemsPerPage != page);
            if (insertingExternalOrCrossPage && currentPageItemCount < LaunchpadStore.ItemsPerPage)
            {
                maxLocal = currentPageItemCount;
            }
            int clampedLocal = Math.Clamp(localSlot, 0, maxLocal);
            int targetGlobal = pageStart + clampedLocal;

            if (targetGlobal == _dragPendingTargetSlot)
            {
                _reorderDwellTimer.Stop();
                _reorderDwellCandidateSlot = -1;
                return;
            }

            bool isOccupiedByOther = _draggingItem.IsApp && FindTileAtGlobalIndex(targetGlobal) is { } occ && !occ.Item.Equals(_draggingItem);
            if (!isOccupiedByOther)
            {
                _reorderDwellTimer.Stop();
                _reorderDwellCandidateSlot = -1;
                CommitLiveReorderPreview(targetGlobal);
            }
            else if (_reorderDwellCandidateSlot != targetGlobal)
            {
                _reorderDwellCandidateSlot = targetGlobal;
                _reorderDwellTimer.Stop();
                _reorderDwellTimer.Start();
            }
        }
    }

    private void OnFolderSpringOpenTimerTick()
    {
        _springRingCueDelayTimer.Stop();
        _folderSpringOpenTimer.Stop();
        _springOpenTargetTile?.CancelSpringHoverRing();
        if (!_isDragging || _draggingItem is not { IsApp: true, App: { } app } || _springOpenTargetItem is null)
        {
            return;
        }

        var targetItem = _springOpenTargetItem;
        var ptr = _activePointer;
        var pos = _lastDragPosInViewport;
        bool wasLocal = !_isExternalHandoffDrag;

        if (wasLocal && ptr is not null)
        {
            try { GridViewport.ReleasePointerCapture(ptr); } catch { }
        }

        CleanupDragVisualsOnly();
        ClearPointerDownState();

        if (targetItem.IsFolder && targetItem.Folder is not null)
        {
            // Hand off seamlessly to MainWindow -> opens existing folder and continues dragging inside it!
            SpringOpenFolderRequested?.Invoke(app, targetItem.Folder, ptr, pos, _iconSize, _cellWidth, _cellHeight);
        }
        else if (targetItem.IsApp && targetItem.App is not null)
        {
            // Hand off seamlessly to MainWindow -> creates new folder with targetApp, opens it immediately, and continues dragging inside it!
            SpringCreateAndOpenFolderRequested?.Invoke(app, targetItem.App, ptr, pos, _iconSize, _cellWidth, _cellHeight);
        }
    }

    private void StopFolderSpringOpenTimer()
    {
        _springRingCueDelayTimer.Stop();
        _folderSpringOpenTimer.Stop();
        _springOpenTargetTile?.CancelSpringHoverRing();
        _springOpenTargetTile = null;
        _springOpenTargetItem = null;
    }

    private void CommitLiveReorderPreview(int targetGlobal)
    {
        if (_store is null) return;
        _dragPendingTargetSlot = targetGlobal;
        ApplyLiveReorderShiftPreview();
    }

    private int GetVisualSlotForTile(int tileGlobalIdx, int page)
    {
        int pageStart = page * LaunchpadStore.ItemsPerPage;
        int localIdx = tileGlobalIdx - pageStart;
        if (_dragPendingTargetSlot < 0 || _dragPendingTargetSlot / LaunchpadStore.ItemsPerPage != page)
        {
            return localIdx;
        }

        int targetLocal = _dragPendingTargetSlot - pageStart;
        int sourcePage = _dragOriginalGlobalIndex >= 0 ? _dragOriginalGlobalIndex / LaunchpadStore.ItemsPerPage : -1;
        int sourceLocal = sourcePage == page ? _dragOriginalGlobalIndex - pageStart : -1;

        if (sourceLocal >= 0)
        {
            if (sourceLocal < targetLocal && localIdx > sourceLocal && localIdx <= targetLocal) return localIdx - 1;
            if (sourceLocal > targetLocal && localIdx >= targetLocal && localIdx < sourceLocal) return localIdx + 1;
        }
        else if (localIdx >= targetLocal && localIdx < LaunchpadStore.ItemsPerPage - 1)
        {
            return localIdx + 1;
        }

        return localIdx;
    }

    private void ApplyLiveReorderShiftPreview()
    {
        if (_store is null || _draggingItem is null) return;
        int page = _store.CurrentPage;
        int pageStart = page * LaunchpadStore.ItemsPerPage;

        foreach (var tile in _activeTiles)
        {
            if (tile.Tag is not int globalIdx) continue;
            if (globalIdx / LaunchpadStore.ItemsPerPage != page) continue;
            if (tile.Item.Equals(_draggingItem)) continue;

            int localIdx = globalIdx - pageStart;
            int visualLocal = GetVisualSlotForTile(globalIdx, page);

            var origPos = GetCellTopLeft(localIdx);
            var targetPos = GetCellTopLeft(visualLocal);
            var visual = Microsoft.UI.Xaml.Hosting.ElementCompositionPreview.GetElementVisual(tile);
            var compositor = visual.Compositor;

            var spring = compositor.CreateSpringVector3Animation();
            spring.FinalValue = new System.Numerics.Vector3((float)(targetPos.X - origPos.X), (float)(targetPos.Y - origPos.Y), 0f);
            spring.DampingRatio = 0.85f;
            spring.Period = TimeSpan.FromMilliseconds(45);
            visual.StartAnimation("Translation", spring);
        }
    }

    private void ResetCurrentPageTileShifts()
    {
        foreach (var tile in _activeTiles)
        {
            var visual = Microsoft.UI.Xaml.Hosting.ElementCompositionPreview.GetElementVisual(tile);
            var compositor = visual.Compositor;
            var spring = compositor.CreateSpringVector3Animation();
            spring.FinalValue = System.Numerics.Vector3.Zero;
            spring.DampingRatio = 0.85f;
            spring.Period = TimeSpan.FromMilliseconds(45);
            visual.StartAnimation("Translation", spring);
        }
    }

    private void TryDragEdgeFlip(Point pos)
    {
        if (_store is null) return;
        var now = DateTime.UtcNow;
        if ((now - _lastEdgeFlipUtc).TotalMilliseconds < EdgeFlipCooldownMs) return;

        if (pos.X <= EdgeFlipZonePx && _store.CurrentPage > 0)
        {
            _lastEdgeFlipUtc = now;
            _reorderDwellTimer.Stop();
            StopFolderSpringOpenTimer();
            _reorderDwellCandidateSlot = -1;
            _dragPendingTargetSlot = -1;
            ResetCurrentPageTileShifts();
            _store.CurrentPage--;
        }
        else if (pos.X >= _viewportWidth - EdgeFlipZonePx)
        {
            _lastEdgeFlipUtc = now;
            _reorderDwellTimer.Stop();
            StopFolderSpringOpenTimer();
            _reorderDwellCandidateSlot = -1;
            _dragPendingTargetSlot = -1;
            ResetCurrentPageTileShifts();

            if (_store.CurrentPage >= _store.PageCount - 1 && !_createdExtraDragPage)
            {
                if (_store.EnsureExtraPageForDrag())
                {
                    _createdExtraDragPage = true;
                    var blank = new Canvas
                    {
                        Width = _viewportWidth,
                        Height = _viewportHeight,
                        Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent)
                    };
                    if (_pageCanvases.Count > 0)
                    {
                        _pageCanvases[^1].Margin = new Thickness(0, 0, PageSpacing, 0);
                    }
                    _pageCanvases.Add(blank);
                    PagesStrip.Children.Add(blank);
                    RebuildPageDots();
                }
            }

            if (_store.CurrentPage < _store.PageCount - 1)
            {
                _store.CurrentPage++;
            }
        }
    }

    private void CommitLocalDrag()
    {
        if (_store is null || _draggingItem is null || _isSettlingLocalDrop)
        {
            CancelActiveDrag(restoreVisuals: true);
            return;
        }

        var dragged = _draggingItem;
        var folderTarget = _folderDropTargetItem;
        int originalIdx = _dragOriginalGlobalIndex;
        int targetSlot = _dragPendingTargetSlot >= 0 ? _dragPendingTargetSlot : _reorderDwellCandidateSlot;
        bool wasAltLock = _isAltLockActive;
        bool hadExtraPage = _createdExtraDragPage;

        // Keep floating preview alive for continuous GPU spring landing glide!
        var landingPreview = _dragPreviewTile;
        double startLeft = landingPreview is not null ? Canvas.GetLeft(landingPreview) : 0;
        double startTop = landingPreview is not null ? Canvas.GetTop(landingPreview) : 0;

        _dragPreviewTile = null;
        CleanupDragVisualsOnly(preserveOverlayCanvas: landingPreview is not null);
        if (landingPreview is not null) landingPreview.ShowLockBadge = false;

        LaunchpadItem? landingTargetItem = dragged;
        bool fadeIntoFolder = false;

        if (folderTarget is not null && dragged.IsApp && dragged.App is not null)
        {
            if (folderTarget.IsApp && folderTarget.App is not null)
            {
                var created = _store.CreateFolder(dragged.App, folderTarget.App);
                if (created is not null)
                {
                    landingTargetItem = LaunchpadItem.FromFolder(created);
                    fadeIntoFolder = true;
                }
            }
            else if (folderTarget.IsFolder && folderTarget.Folder is not null)
            {
                _store.AddAppToFolder(dragged.App, folderTarget.Folder);
                landingTargetItem = LaunchpadItem.FromFolder(folderTarget.Folder);
                fadeIntoFolder = true;
            }
        }
        else if (!wasAltLock && targetSlot >= 0)
        {
            int srcPage = originalIdx / LaunchpadStore.ItemsPerPage;
            int dstPage = targetSlot / LaunchpadStore.ItemsPerPage;
            if (srcPage == dstPage)
            {
                _store.ReorderWithinPage(dragged, targetSlot);
            }
            else
            {
                _store.MoveItemAcrossPages(dragged, targetSlot);
            }
        }
        else if (hadExtraPage)
        {
            _store.CleanupTrailingEmptyPages();
        }
        else
        {
            RebuildPagesAndDots(animateStrip: false);
        }

        // Smooth continuous landing glide from mouse-release position directly into final cell/folder!
        if (landingPreview is not null && landingTargetItem is not null && TryGetItemCellTopLeftInViewport(landingTargetItem, out var destTopLeft))
        {
            _isSettlingLocalDrop = true;
            if (!fadeIntoFolder)
            {
                SetTileHiddenByItem(landingTargetItem);
            }

            float dx = (float)(destTopLeft.X - startLeft);
            float dy = (float)(destTopLeft.Y - startTop);
            CompositionAnimator.AnimateDragPreviewLanding(landingPreview, dx, dy, fadeIntoFolder, () =>
            {
                _isSettlingLocalDrop = false;
                DragOverlayCanvas.Children.Clear();
                DragOverlayCanvas.Visibility = Visibility.Collapsed;
                SetTileHiddenByItem(null);
            });
        }
        else
        {
            DragOverlayCanvas.Children.Clear();
            DragOverlayCanvas.Visibility = Visibility.Collapsed;
        }
    }

    private bool TryGetItemCellTopLeftInViewport(LaunchpadItem item, out Point topLeft)
    {
        topLeft = default;
        if (_store is null) return false;
        int globalIdx = -1;
        for (int i = 0; i < _store.FilteredItems.Count; i++)
        {
            if (_store.FilteredItems[i].Equals(item)) { globalIdx = i; break; }
        }
        if (globalIdx < 0) return false;
        if (globalIdx / LaunchpadStore.ItemsPerPage != _store.CurrentPage) return false;
        topLeft = GetCellTopLeft(globalIdx % LaunchpadStore.ItemsPerPage);
        return true;
    }

    private void CancelActiveDrag(bool restoreVisuals)
    {
        _isSettlingLocalDrop = false;
        CleanupDragVisualsOnly(preserveOverlayCanvas: false);
        if (restoreVisuals && _store is not null)
        {
            if (_createdExtraDragPage) _store.CleanupTrailingEmptyPages();
            else RebuildPagesAndDots(animateStrip: false);
        }
    }

    private void CleanupDragVisualsOnly(bool preserveOverlayCanvas = false)
    {
        _reorderDwellTimer.Stop();
        StopFolderSpringOpenTimer();
        _reorderDwellCandidateSlot = -1;
        _isDragging = false;
        _isExternalHandoffDrag = false;
        _draggingItem = null;
        _dragOriginalGlobalIndex = -1;
        _dragPendingTargetSlot = -1;
        _isAltLockActive = false;
        LockModeBanner.Visibility = Visibility.Collapsed;
        AltLockModeChanged?.Invoke(false);

        if (_folderDropTargetTile is not null)
        {
            _folderDropTargetTile.IsFolderDropTarget = false;
            _folderDropTargetTile = null;
        }
        _folderDropTargetItem = null;

        if (!preserveOverlayCanvas)
        {
            DragOverlayCanvas.Children.Clear();
            DragOverlayCanvas.Visibility = Visibility.Collapsed;
            _dragPreviewTile = null;
        }

        foreach (var t in _activeTiles)
        {
            t.CancelSpringHoverRing();
            t.IsFolderDropTarget = false;
            t.AllowHover = true;
            t.Opacity = 1.0;
        }
    }

    private void ClearPointerDownState()
    {
        _pointerDownOnTile = false;
        _pointerDownTile = null;
        _pointerDownItem = null;
        _activePointer = null;
    }

    private void PositionDragPreview(Point pos)
    {
        if (_dragPreviewTile is null) return;
        Canvas.SetLeft(_dragPreviewTile, pos.X - _cellWidth * 0.5);
        Canvas.SetTop(_dragPreviewTile, pos.Y - _cellHeight * 0.5);
    }

    private int HitTestLocalSlot(Point pos)
    {
        double rx = pos.X - _gridOffsetX;
        double ry = pos.Y - _gridOffsetY;
        if (rx < -20 || ry < -20) return -1;

        int col = (int)Math.Floor((rx + _colGap * 0.5) / (_cellWidth + _colGap));
        int row = (int)Math.Floor((ry + _rowGap * 0.5) / (_cellHeight + _rowGap));

        col = Math.Clamp(col, 0, LaunchpadStore.Columns - 1);
        row = Math.Clamp(row, 0, LaunchpadStore.Rows - 1);
        return row * LaunchpadStore.Columns + col;
    }

    private LaunchpadTileControl? FindTileOnCurrentPageAt(Point pos)
    {
        if (_store is null) return null;
        int currentPage = _store.CurrentPage;
        foreach (var tile in _activeTiles)
        {
            if (tile.Tag is not int globalIdx) continue;
            if (globalIdx / LaunchpadStore.ItemsPerPage != currentPage) continue;

            double x = Canvas.GetLeft(tile);
            double y = Canvas.GetTop(tile);
            if (pos.X >= x && pos.X <= x + tile.Width && pos.Y >= y && pos.Y <= y + tile.Height)
            {
                return tile;
            }
        }
        return null;
    }

    private LaunchpadTileControl? FindTileAtGlobalIndex(int globalIndex)
    {
        foreach (var tile in _activeTiles)
        {
            if (tile.Tag is int g && g == globalIndex) return tile;
        }
        return null;
    }

    private void ActivateItem(LaunchpadItem item, bool byKeyboard)
    {
        if (item.IsApp && item.App is not null)
        {
            RequestLaunchApp?.Invoke(item.App, false);
        }
        else if (item.IsFolder && item.Folder is not null)
        {
            RequestOpenFolder?.Invoke(item.Folder, false);
        }
    }

    // -------------------------------------------------------------------------
    // Top bar controls
    // -------------------------------------------------------------------------
    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_store is null) return;
        string text = SearchBox.Text ?? string.Empty;
        _store.SearchText = text;

        // Auto-select first matching result while searching so pressing Enter launches immediately (macOS v2.0.0)
        if (!string.IsNullOrWhiteSpace(text))
        {
            int first = FindNextNonEmptyIndex(0, 1);
            _selectedIndex = first;
            _keyboardNavActive = first >= 0;
        }
        else
        {
            _keyboardNavActive = false;
            _selectedIndex = -1;
        }
        UpdateSelectionVisuals();
    }

    private void SearchBox_GotFocus(object sender, RoutedEventArgs e)
    {
        SearchBarBorder.BorderBrush = ThemeBrushHelper.GetBrush(this, "LaunchNowSearchFocusBorderBrush");
        _keyboardNavActive = false;
        _selectedIndex = -1;
        UpdateSelectionVisuals();
    }

    private void SearchBox_LostFocus(object sender, RoutedEventArgs e)
    {
        SearchBarBorder.BorderBrush = ThemeBrushHelper.GetBrush(this, "LaunchNowSearchBorderBrush");
    }

    private void SearchBox_TextCompositionStarted(TextBox sender, TextCompositionStartedEventArgs args)
    {
        _isImeComposing = true;
    }

    private void SearchBox_TextCompositionEnded(TextBox sender, TextCompositionEndedEventArgs args)
    {
        _isImeComposing = false;
    }

    private void SearchBox_PreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        // Never hijack Enter/Down/Tab/Escape while Chinese/CJK IME is actively composing!
        if (_isImeComposing || (int)e.Key == 229) return;

        bool ctrl = InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Control).HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);
        if (e.Key is VirtualKey.Down or VirtualKey.Enter or VirtualKey.Tab or VirtualKey.Escape
            || (ctrl && ((int)e.Key == 188 || e.Key == VirtualKey.R || (e.Key >= VirtualKey.Number1 && e.Key <= VirtualKey.Number9))))
        {
            bool shift = InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Shift).HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);
            if (HandleWindowKeyDown(e.Key, shift, ctrl))
            {
                e.Handled = true;
            }
        }
    }

    private void SettingsButton_Click(object sender, RoutedEventArgs e)
    {
        RequestOpenSettings?.Invoke();
    }
}
