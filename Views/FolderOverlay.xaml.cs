using System;
using System.Collections.Generic;
using LaunchNow.Helpers;
using LaunchNow.Models;
using LaunchNow.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.Foundation;
using Windows.System;

namespace LaunchNow.Views;

public sealed partial class FolderOverlay : UserControl
{
    private const int FolderColumns = 6;
    private const double ColGap = 14;
    private const double RowGap = 14;
    private const double DragThresholdPx = 6.0;
    private const double AutoScrollZonePx = 44.0;
    private const double AutoScrollStepPx = 10.0;

    private LaunchpadStore? _store;
    private FolderItem? _folder;
    private readonly List<LaunchpadTileControl> _tiles = [];
    private double _lastBuiltAvailWidth;
    private int _openAnimationGen;

    private double _cellWidth = 96;
    private double _cellHeight = 108;
    private double _iconSize = 62;
    private bool _isEditingName;
    private bool _isTitleImeComposing;
    private bool _isAnimatingOut;

    // Keyboard navigation inside folder
    private bool _keyboardNavActive;
    private int _selectedIndex = -1;

    // Pointer press detection before escalating drag to MainWindow's GlobalDragCanvas
    private bool _pointerDown;
    private Point _downPosInCanvas;
    private AppItem? _downApp;
    private int _downIndex = -1;
    private uint _capturedPointerId;

    // External drag state (driven by MainWindow while floating tile lives on GlobalDragCanvas!)
    private bool _isExternalDragging;
    private AppItem? _externalDragApp;
    private int _externalSourceIndex = -1; // -1 if dragged in from outer grid (not yet in folder.Apps)
    private int _externalTargetIndex = -1;
    private bool _hasCursorEnteredFolderCard;
    private double _minDistToCardWhileApproaching = double.MaxValue;

    public event Action? Closing;
    public event Action? Closed;
    public event Action<AppItem, bool>? RequestLaunchApp;

    /// <summary>
    /// Raised the instant user drags an app inside the folder >= 6px so MainWindow hosts the preview on
    /// GlobalDragCanvas and maintains seamless pointer capture even if dragged outside the folder!
    /// </summary>
    public event Action<AppItem, FolderItem, int, Pointer, Point, double, double, double>? DragStartedInFolder;

    public bool IsOpen => Visibility == Visibility.Visible && !_isAnimatingOut;

    public FolderOverlay()
    {
        InitializeComponent();
        FolderTitleEditor.TextCompositionStarted += (_, _) => _isTitleImeComposing = true;
        FolderTitleEditor.TextCompositionEnded += (_, _) => _isTitleImeComposing = false;
        SizeChanged += OnOverlaySizeChanged;
        ActualThemeChanged += (_, _) =>
        {
            if (Visibility == Visibility.Visible)
            {
                ApplyFolderBackdrop();
                if (_folder is not null && !_isExternalDragging)
                {
                    RebuildFolderTiles();
                }
            }
        };
    }

    public void Initialize(LaunchpadStore store)
    {
        _store = store;
        _store.IconReady += OnIconReady;
        _store.ItemsChanged += OnStoreItemsChanged;
        _store.BackdropSettingsChanged += OnBackdropSettingsChanged;
        LocalizationService.Instance.LanguageChanged += UpdateLocalization;
        UpdateLocalization();
    }

    private void OnBackdropSettingsChanged()
    {
        if (Visibility == Visibility.Visible)
        {
            ApplyFolderBackdrop();
        }
    }

    private void ApplyFolderBackdrop()
    {
        if (_store is null) return;
        // Keep the folder card completely transparent (zero extra color or gray veil) so it displays
        // MainWindow's exact live translucent backdrop & MaterialOpacity cleanly with a crisp glass rim.
        FolderFrameBorder.Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Transparent);
        FolderFrameBorder.BorderBrush = ThemeBrushHelper.GetBrush(this, "LaunchNowWindowBorderBrush");
    }

    public void Open(FolderItem folder, bool startRename = false, bool openedByKeyboard = false)
    {
        if (_store is null) return;
        _folder = folder;
        _isAnimatingOut = false;
        _isEditingName = false;
        _isExternalDragging = false;
        _externalDragApp = null;
        _keyboardNavActive = openedByKeyboard;
        _selectedIndex = openedByKeyboard && folder.Apps.Count > 0 ? 0 : -1;

        UpdateCardSize();
        UpdateLocalization();
        ApplyFolderBackdrop();

        FolderTitleText.Text = folder.Name;
        FolderTitleText.Visibility = Visibility.Visible;
        FolderTitleEditor.Visibility = Visibility.Collapsed;

        int gen = ++_openAnimationGen;
        Visibility = Visibility.Visible;
        IsHitTestVisible = true;
        FolderScrollViewer.ChangeView(null, 0, null, disableAnimation: true);
        RebuildFolderTiles();

        DispatcherQueue.TryEnqueue(() =>
        {
            if (_openAnimationGen != gen || Visibility != Visibility.Visible) return;
            UpdateCardSize();
            double currentAvail = FolderScrollViewer.ActualWidth > 0 ? FolderScrollViewer.ActualWidth - 8 : FolderCard.Width - 64;
            if (Math.Abs(currentAvail - _lastBuiltAvailWidth) > 2.0)
            {
                RebuildFolderTiles();
            }
            CompositionAnimator.AnimateOverlayEnter(Scrim, FolderCard, startScale: 0.86f, durationMs: 240);
            if (startRename)
            {
                BeginRename();
            }
        });
    }

    /// <summary>
    /// Opens this folder via 2-second spring-open while user is actively dragging an app from the outer grid!
    /// </summary>
    public void OpenForExternalDrag(FolderItem folder, AppItem incomingApp)
    {
        if (_store is null) return;
        _folder = folder;
        _isAnimatingOut = false;
        _isEditingName = false;
        _keyboardNavActive = false;
        _selectedIndex = -1;

        _isExternalDragging = true;
        _externalDragApp = incomingApp;
        _externalSourceIndex = -1; // Incoming from outside; not yet in folder.Apps
        _externalTargetIndex = folder.Apps.Count;
        _hasCursorEnteredFolderCard = false;
        _minDistToCardWhileApproaching = double.MaxValue;

        UpdateCardSize();
        UpdateLocalization();
        ApplyFolderBackdrop();

        FolderTitleText.Text = folder.Name;
        FolderTitleText.Visibility = Visibility.Visible;
        FolderTitleEditor.Visibility = Visibility.Collapsed;

        int gen = ++_openAnimationGen;
        Visibility = Visibility.Visible;
        IsHitTestVisible = true;
        FolderScrollViewer.ChangeView(null, 0, null, disableAnimation: true);
        RebuildFolderTiles();
        foreach (var t in _tiles) t.AllowHover = false;

        DispatcherQueue.TryEnqueue(() =>
        {
            if (_openAnimationGen != gen || Visibility != Visibility.Visible) return;
            UpdateCardSize();
            double currentAvail = FolderScrollViewer.ActualWidth > 0 ? FolderScrollViewer.ActualWidth - 8 : FolderCard.Width - 64;
            if (Math.Abs(currentAvail - _lastBuiltAvailWidth) > 2.0)
            {
                RebuildFolderTiles();
                foreach (var t in _tiles) t.AllowHover = false;
            }
            CompositionAnimator.AnimateOverlayEnter(Scrim, FolderCard, startScale: 0.86f, durationMs: 240);
        });
    }

    /// <summary>
    /// Begins external drag tracking when user initiated dragging an app already inside this folder.
    /// </summary>
    public void BeginExternalFolderDrag(FolderItem folder, AppItem app, int sourceIndex)
    {
        _folder = folder;
        _isExternalDragging = true;
        _externalDragApp = app;
        _externalSourceIndex = sourceIndex;
        _externalTargetIndex = sourceIndex;
        _hasCursorEnteredFolderCard = true;
        _minDistToCardWhileApproaching = 0;

        for (int i = 0; i < _tiles.Count; i++)
        {
            _tiles[i].AllowHover = false;
            if (i == sourceIndex) _tiles[i].Opacity = 0.0;
        }
    }

    /// <summary>
    /// Updates live reorder slot shifts inside the folder during an active GlobalDragCanvas drag.
    /// Returns true if the cursor has moved outside the FolderCard boundary (requesting seamless handoff to outer grid!).
    /// </summary>
    public bool UpdateExternalFolderDrag(Point posInOverlay)
    {
        if (!_isExternalDragging || _folder is null) return false;

        // Check bounds of FolderCard
        if (FolderCard.ActualWidth > 0 && FolderCard.ActualHeight > 0)
        {
            var cardTopLeft = FolderCard.TransformToVisual(OverlayRoot).TransformPoint(new Point(0, 0));
            var cardRect = new Rect(cardTopLeft.X, cardTopLeft.Y, FolderCard.ActualWidth, FolderCard.ActualHeight);

            const double outMargin = 12.0;
            bool isOutside = posInOverlay.X < cardRect.Left - outMargin ||
                             posInOverlay.X > cardRect.Right + outMargin ||
                             posInOverlay.Y < cardRect.Top - outMargin ||
                             posInOverlay.Y > cardRect.Bottom + outMargin;

            if (!isOutside)
            {
                _hasCursorEnteredFolderCard = true;
                _minDistToCardWhileApproaching = 0;
            }
            else if (_hasCursorEnteredFolderCard)
            {
                // Cursor was inside FolderCard and intentionally dragged outside -> hand off to outer grid!
                return true;
            }
            else
            {
                // Spring-opened from an icon near the edge/corner of the screen:
                // Allow user to freely move cursor TOWARD the centered FolderCard without slamming shut;
                // only exit if user deliberately drags AWAY from FolderCard by > 55px!
                double dx = posInOverlay.X < cardRect.Left ? cardRect.Left - posInOverlay.X
                    : (posInOverlay.X > cardRect.Right ? posInOverlay.X - cardRect.Right : 0);
                double dy = posInOverlay.Y < cardRect.Top ? cardRect.Top - posInOverlay.Y
                    : (posInOverlay.Y > cardRect.Bottom ? posInOverlay.Y - cardRect.Bottom : 0);
                double distToCard = Math.Sqrt(dx * dx + dy * dy);

                if (distToCard < _minDistToCardWhileApproaching)
                {
                    _minDistToCardWhileApproaching = distToCard;
                }
                else if (distToCard > _minDistToCardWhileApproaching + 55.0)
                {
                    return true;
                }

                // Wait until cursor approaches card before shifting slots inside
                return false;
            }
        }

        // Auto-scroll folder viewport smoothly near top/bottom edges during drag (matching macOS v2.0.0)
        if (FolderScrollViewer.ScrollableHeight > 0 && FolderScrollViewer.ActualHeight > AutoScrollZonePx * 2)
        {
            try
            {
                var svPos = OverlayRoot.TransformToVisual(FolderScrollViewer).TransformPoint(posInOverlay);
                if (svPos.Y >= 0 && svPos.Y < AutoScrollZonePx)
                {
                    FolderScrollViewer.ChangeView(null, Math.Max(0, FolderScrollViewer.VerticalOffset - AutoScrollStepPx), null, disableAnimation: true);
                }
                else if (svPos.Y > FolderScrollViewer.ActualHeight - AutoScrollZonePx && svPos.Y <= FolderScrollViewer.ActualHeight)
                {
                    FolderScrollViewer.ChangeView(null, Math.Min(FolderScrollViewer.ScrollableHeight, FolderScrollViewer.VerticalOffset + AutoScrollStepPx), null, disableAnimation: true);
                }
            }
            catch { }
        }

        // Convert overlay position to FolderGridCanvas coordinates for live slot shifting
        Point canvasPos;
        try
        {
            canvasPos = OverlayRoot.TransformToVisual(FolderGridCanvas).TransformPoint(posInOverlay);
        }
        catch
        {
            return false;
        }

        int col = Math.Clamp((int)Math.Floor((canvasPos.X + ColGap * 0.5) / (_cellWidth + ColGap)), 0, FolderColumns - 1);
        int row = Math.Max(0, (int)Math.Floor((canvasPos.Y + RowGap * 0.5) / (_cellHeight + RowGap)));
        int maxIdx = _externalSourceIndex >= 0
            ? Math.Max(0, _folder.Apps.Count - 1)
            : _folder.Apps.Count;
        int targetIdx = Math.Clamp(row * FolderColumns + col, 0, maxIdx);

        if (targetIdx != _externalTargetIndex)
        {
            _externalTargetIndex = targetIdx;
            ApplyFolderShiftPreview(targetIdx);
        }

        return false;
    }

    public int CommitExternalFolderDrag()
    {
        int finalIdx = _externalTargetIndex >= 0 ? _externalTargetIndex : (_folder?.Apps.Count ?? 0);
        _isExternalDragging = false;
        _externalDragApp = null;
        _externalSourceIndex = -1;
        _externalTargetIndex = -1;
        return finalIdx;
    }

    /// <summary>
    /// Computes the exact landing top-left of a folder cell in targetRoot's coordinates for smooth glide animation.
    /// </summary>
    public bool TryGetCellTopLeftInRoot(int slotIndex, UIElement targetRoot, out Point topLeft)
    {
        topLeft = default;
        if (_folder is null || FolderGridCanvas.ActualWidth <= 0) return false;
        try
        {
            var cellPt = GetCellTopLeft(Math.Max(0, slotIndex));
            topLeft = FolderGridCanvas.TransformToVisual(targetRoot).TransformPoint(cellPt);
            return true;
        }
        catch
        {
            return false;
        }
    }

    public void SetTileHiddenByApp(AppItem? app)
    {
        for (int i = 0; i < _tiles.Count; i++)
        {
            bool hide = app is not null && _tiles[i].Item.IsApp && _tiles[i].Item.App!.Equals(app);
            _tiles[i].Opacity = hide ? 0.0 : 1.0;
        }
    }

    public void EndExternalFolderDragWithoutCommit()
    {
        _isExternalDragging = false;
        _externalDragApp = null;
        _externalSourceIndex = -1;
        _externalTargetIndex = -1;
    }

    public void Close(bool animate = true)
    {
        if (Visibility != Visibility.Visible || _isAnimatingOut) return;

        CommitRenameIfActive();
        _pointerDown = false;
        _downApp = null;
        EndExternalFolderDragWithoutCommit();
        IsHitTestVisible = false;
        Closing?.Invoke();

        int gen = ++_openAnimationGen;
        if (!animate)
        {
            Visibility = Visibility.Collapsed;
            _folder = null;
            FolderGridCanvas.Children.Clear();
            _tiles.Clear();
            Closed?.Invoke();
            return;
        }

        _isAnimatingOut = true;
        CompositionAnimator.AnimateOverlayExit(Scrim, FolderCard, () =>
        {
            if (_openAnimationGen != gen) return;
            _isAnimatingOut = false;
            Visibility = Visibility.Collapsed;
            _folder = null;
            FolderGridCanvas.Children.Clear();
            _tiles.Clear();
            Closed?.Invoke();
        }, endScale: 0.88f, durationMs: 170);
    }

    public bool HandleKeyDown(VirtualKey key)
    {
        if (!IsOpen || _folder is null) return false;

        if (_isEditingName)
        {
            if (key == VirtualKey.Escape)
            {
                CancelRename();
                return true;
            }
            return false;
        }

        if (key == VirtualKey.Escape)
        {
            Close(animate: true);
            return true;
        }

        if (_folder.Apps.Count == 0) return false;

        if (key == VirtualKey.Enter)
        {
            if (!_keyboardNavActive)
            {
                _keyboardNavActive = true;
                _selectedIndex = 0;
                UpdateSelectionVisuals();
                return true;
            }
            if (_selectedIndex >= 0 && _selectedIndex < _folder.Apps.Count)
            {
                RequestLaunchApp?.Invoke(_folder.Apps[_selectedIndex], false);
                return true;
            }
        }

        if (key is VirtualKey.Down or VirtualKey.Up or VirtualKey.Left or VirtualKey.Right or VirtualKey.Tab)
        {
            if (!_keyboardNavActive)
            {
                _keyboardNavActive = true;
                _selectedIndex = 0;
                UpdateSelectionVisuals();
                return true;
            }

            int next = key switch
            {
                VirtualKey.Left => _selectedIndex - 1,
                VirtualKey.Right or VirtualKey.Tab => _selectedIndex + 1,
                VirtualKey.Up => _selectedIndex - FolderColumns,
                VirtualKey.Down => _selectedIndex + FolderColumns,
                _ => _selectedIndex
            };

            if (next >= 0 && next < _folder.Apps.Count)
            {
                _selectedIndex = next;
                UpdateSelectionVisuals();
            }
            return true;
        }

        return false;
    }

    private void UpdateLocalization()
    {
        FolderTitleEditor.PlaceholderText = LocalizationService.Instance["FolderNamePlaceholder"];
        ToolTipService.SetToolTip(FolderTitleText, LocalizationService.Instance["DoubleClickRename"]);
    }

    private void OnOverlaySizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (Visibility == Visibility.Visible)
        {
            UpdateCardSize();
        }
    }

    private void UpdateCardSize()
    {
        double hostW = ActualWidth > 0 ? ActualWidth : (Parent as FrameworkElement)?.ActualWidth ?? 0;
        double hostH = ActualHeight > 0 ? ActualHeight : (Parent as FrameworkElement)?.ActualHeight ?? 0;
        if (hostW <= 0 || hostH <= 0) return;
        double w = Math.Clamp(hostW * 0.72, 520, 940);
        double h = Math.Clamp(hostH * 0.68, 360, 640);
        FolderCard.Width = w;
        FolderCard.Height = h;
    }

    private void FolderScrollViewer_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (Visibility == Visibility.Visible && _folder is not null && !_isExternalDragging)
        {
            double availW = Math.Max(320, FolderScrollViewer.ActualWidth > 0 ? FolderScrollViewer.ActualWidth - 8 : FolderCard.Width - 64);
            if (Math.Abs(availW - _lastBuiltAvailWidth) > 2.0)
            {
                RebuildFolderTiles();
            }
        }
    }

    private void OnStoreItemsChanged()
    {
        if (Visibility != Visibility.Visible || _folder is null || _isExternalDragging) return;
        FolderTitleText.Text = _folder.Name;
        RebuildFolderTiles();
    }

    private void OnIconReady(AppItem app)
    {
        if (_store is null || Visibility != Visibility.Visible) return;
        foreach (var t in _tiles)
        {
            t.RefreshIconIfMatching(app, _store.IconCache);
        }
    }

    private void RebuildFolderTiles()
    {
        if (_store is null || _folder is null) return;

        FolderGridCanvas.Children.Clear();
        _tiles.Clear();

        double availW = Math.Max(320, FolderScrollViewer.ActualWidth > 0 ? FolderScrollViewer.ActualWidth - 8 : FolderCard.Width - 64);
        _lastBuiltAvailWidth = availW;
        _cellWidth = Math.Max(70, (availW - ColGap * (FolderColumns - 1)) / FolderColumns);
        bool showLabel = _store.Settings.ShowAppNameBelowIcon;
        _iconSize = Math.Clamp(_cellWidth * 0.68 * _store.Settings.IconScale, 36, 92);
        _cellHeight = _iconSize + (showLabel ? 46 : 20);

        int count = _folder.Apps.Count;
        int displaySlots = _isExternalDragging && _externalSourceIndex < 0 ? count + 1 : count;
        int rows = Math.Max(1, (displaySlots + FolderColumns - 1) / FolderColumns);
        FolderGridCanvas.Width = availW;
        FolderGridCanvas.Height = rows * _cellHeight + Math.Max(0, rows - 1) * RowGap + 12;

        for (int i = 0; i < count; i++)
        {
            var app = _folder.Apps[i];
            var tile = new LaunchpadTileControl(
                LaunchpadItem.FromApp(app),
                _store.IconCache,
                this,
                _iconSize,
                _cellWidth,
                _cellHeight,
                showLabel)
            {
                Tag = i,
                IsSelected = _keyboardNavActive && i == _selectedIndex
            };

            var pos = GetCellTopLeft(i);
            Canvas.SetLeft(tile, pos.X);
            Canvas.SetTop(tile, pos.Y);

            AttachFolderAppContextMenu(tile, app);

            FolderGridCanvas.Children.Add(tile);
            _tiles.Add(tile);
        }
    }

    private Point GetCellTopLeft(int index)
    {
        int col = index % FolderColumns;
        int row = index / FolderColumns;
        return new Point(col * (_cellWidth + ColGap), row * (_cellHeight + RowGap));
    }

    private void UpdateSelectionVisuals()
    {
        for (int i = 0; i < _tiles.Count; i++)
        {
            _tiles[i].IsSelected = _keyboardNavActive && i == _selectedIndex;
        }
    }

    private void AttachFolderAppContextMenu(LaunchpadTileControl tile, AppItem app)
    {
        tile.RightTapped += (_, e) =>
        {
            e.Handled = true;
            if (_store is null || _folder is null || _isExternalDragging) return;
            var loc = LocalizationService.Instance;
            var flyout = new MenuFlyout();

            var open = new MenuFlyoutItem { Text = loc["Open"], Icon = new FontIcon { Glyph = "\uE8A7" } };
            open.Click += (_, _) => RequestLaunchApp?.Invoke(app, false);
            flyout.Items.Add(open);

            if (!app.IsPackagedApp)
            {
                var admin = new MenuFlyoutItem { Text = loc["RunAsAdmin"], Icon = new FontIcon { Glyph = "\uE7EF" } };
                admin.Click += (_, _) => RequestLaunchApp?.Invoke(app, true);
                flyout.Items.Add(admin);

                var locItem = new MenuFlyoutItem { Text = loc["OpenFileLocation"], Icon = new FontIcon { Glyph = "\uED25" } };
                locItem.Click += (_, _) => LaunchpadStore.OpenFileLocation(app);
                flyout.Items.Add(locItem);
            }

            flyout.Items.Add(new MenuFlyoutSeparator());

            var remove = new MenuFlyoutItem { Text = loc["RemoveFromFolder"], Icon = new FontIcon { Glyph = "\uE8DE" } };
            remove.Click += (_, _) =>
            {
                if (_folder is not null) _store.RemoveAppFromFolder(app, _folder);
            };
            flyout.Items.Add(remove);

            var hide = new MenuFlyoutItem { Text = loc["HideApp"], Icon = new FontIcon { Glyph = "\uED1A" } };
            hide.Click += (_, _) => _store.SetAppHidden(app, true);
            flyout.Items.Add(hide);

            flyout.ShowAt(tile, e.GetPosition(tile));
        };
    }

    // -------------------------------------------------------------------------
    // Inline Folder Rename
    // -------------------------------------------------------------------------
    private void FolderTitleText_Tapped(object sender, TappedRoutedEventArgs e)
    {
        e.Handled = true;
        BeginRename();
    }

    private void FolderTitleText_DoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
    {
        e.Handled = true;
        BeginRename();
    }

    private void BeginRename()
    {
        if (_folder is null) return;
        _isEditingName = true;
        FolderTitleEditor.Text = _folder.Name;
        FolderTitleText.Visibility = Visibility.Collapsed;
        FolderTitleEditor.Visibility = Visibility.Visible;
        FolderTitleEditor.Focus(FocusState.Programmatic);
        FolderTitleEditor.SelectAll();
    }

    private void CommitRenameIfActive()
    {
        if (!_isEditingName || _folder is null || _store is null) return;
        _isEditingName = false;
        string trimmed = (FolderTitleEditor.Text ?? string.Empty).Trim();
        if (!string.IsNullOrEmpty(trimmed))
        {
            _store.RenameFolder(_folder, trimmed);
            FolderTitleText.Text = _folder.Name;
        }
        FolderTitleEditor.Visibility = Visibility.Collapsed;
        FolderTitleText.Visibility = Visibility.Visible;
    }

    private void CancelRename()
    {
        _isEditingName = false;
        FolderTitleEditor.Visibility = Visibility.Collapsed;
        FolderTitleText.Visibility = Visibility.Visible;
    }

    private void FolderTitleEditor_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (_isTitleImeComposing || (int)e.Key == 229) return;
        if (e.Key == VirtualKey.Enter)
        {
            CommitRenameIfActive();
            e.Handled = true;
        }
        else if (e.Key == VirtualKey.Escape)
        {
            CancelRename();
            e.Handled = true;
        }
    }

    private void FolderTitleEditor_LostFocus(object sender, RoutedEventArgs e)
    {
        CommitRenameIfActive();
    }

    private void Scrim_PointerPressed(object sender, PointerRoutedEventArgs e)
    {
        e.Handled = true;
        if (_isEditingName)
        {
            CommitRenameIfActive();
            return;
        }
        Close(animate: true);
    }

    // -------------------------------------------------------------------------
    // Pointer Press -> Escalate seamlessly to MainWindow's GlobalDragCanvas!
    // -------------------------------------------------------------------------
    private void FolderGridCanvas_PointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (_folder is null || _isEditingName || _isExternalDragging) return;
        var pt = e.GetCurrentPoint(FolderGridCanvas);
        if (!pt.Properties.IsLeftButtonPressed) return;

        var pos = pt.Position;
        var hit = FindTileAt(pos);
        if (hit is null || hit.Tag is not int idx || idx < 0 || idx >= _folder.Apps.Count) return;

        e.Handled = true;
        _pointerDown = true;
        _downPosInCanvas = pos;
        _downApp = _folder.Apps[idx];
        _downIndex = idx;
        _capturedPointerId = e.Pointer.PointerId;
        FolderGridCanvas.CapturePointer(e.Pointer);
    }

    private void FolderGridCanvas_PointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (!_pointerDown || _isExternalDragging) return;
        if (e.Pointer.PointerId != _capturedPointerId) return;
        if (_folder is null || _downApp is null) return;

        var canvasPos = e.GetCurrentPoint(FolderGridCanvas).Position;
        double dist = Math.Sqrt(Math.Pow(canvasPos.X - _downPosInCanvas.X, 2) + Math.Pow(canvasPos.Y - _downPosInCanvas.Y, 2));
        if (dist >= DragThresholdPx)
        {
            var app = _downApp;
            var folder = _folder;
            int idx = _downIndex;
            var posInOverlay = e.GetCurrentPoint(OverlayRoot).Position;

            _pointerDown = false;
            _downApp = null;
            try { FolderGridCanvas.ReleasePointerCapture(e.Pointer); } catch { }

            // Hand off to MainWindow so the preview floats smoothly on GlobalDragCanvas across folder close!
            DragStartedInFolder?.Invoke(app, folder, idx, e.Pointer, posInOverlay, _iconSize, _cellWidth, _cellHeight);
        }
    }

    private void FolderGridCanvas_PointerReleased(object sender, PointerRoutedEventArgs e)
    {
        if (!_pointerDown) return;
        try { FolderGridCanvas.ReleasePointerCapture(e.Pointer); } catch { }

        var clicked = _downApp;
        _pointerDown = false;
        _downApp = null;
        if (clicked is not null)
        {
            RequestLaunchApp?.Invoke(clicked, false);
        }
    }

    private void FolderGridCanvas_PointerCanceled(object sender, PointerRoutedEventArgs e)
    {
        _pointerDown = false;
        _downApp = null;
    }

    private void ApplyFolderShiftPreview(int targetIndex)
    {
        for (int i = 0; i < _tiles.Count; i++)
        {
            if (i == _externalSourceIndex) continue;

            int visualIdx = i;
            if (_externalSourceIndex >= 0)
            {
                if (_externalSourceIndex < targetIndex && i > _externalSourceIndex && i <= targetIndex) visualIdx = i - 1;
                else if (_externalSourceIndex > targetIndex && i >= targetIndex && i < _externalSourceIndex) visualIdx = i + 1;
            }
            else
            {
                // Incoming dragged app from outer grid: push items at >= targetIndex forward by 1!
                if (i >= targetIndex) visualIdx = i + 1;
            }

            var orig = GetCellTopLeft(i);
            var dst = GetCellTopLeft(visualIdx);
            var visual = Microsoft.UI.Xaml.Hosting.ElementCompositionPreview.GetElementVisual(_tiles[i]);
            var spring = visual.Compositor.CreateSpringVector3Animation();
            spring.FinalValue = new System.Numerics.Vector3((float)(dst.X - orig.X), (float)(dst.Y - orig.Y), 0f);
            spring.DampingRatio = 0.85f;
            spring.Period = TimeSpan.FromMilliseconds(45);
            visual.StartAnimation("Translation", spring);
        }
    }

    private LaunchpadTileControl? FindTileAt(Point pos)
    {
        foreach (var tile in _tiles)
        {
            double x = Canvas.GetLeft(tile);
            double y = Canvas.GetTop(tile);
            if (pos.X >= x && pos.X <= x + tile.Width && pos.Y >= y && pos.Y <= y + tile.Height)
            {
                return tile;
            }
        }
        return null;
    }
}
