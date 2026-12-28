using System;
using System.Collections.Generic;
using LaunchNow.Helpers;
using LaunchNow.Models;
using LaunchNow.Services;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;

namespace LaunchNow.Views;

/// <summary>
/// Ultra-lightweight code-constructed tile for a Launchpad App or 2x2 live-preview Folder,
/// with subtle GPU-accelerated per-icon ambient DropShadow for clean tactile depth.
/// </summary>
public sealed partial class LaunchpadTileControl : Grid
{
    private readonly Border _selectionBackdrop;
    private readonly Grid _springHoverRingHost;
    private readonly Border? _lockBadge;
    private readonly Grid _iconHost;
    private readonly Image? _appImage;
    private readonly Border? _placeholderBadge;
    private readonly TextBlock _label;
    private readonly List<(AppItem App, Image Img)> _folderPreviewImages = [];
    private readonly bool _isDark;

    private bool _isHovered;
    private bool _isSelected;
    private bool _isFolderDropTarget;
    private bool _allowHover = true;
    private bool _showLockBadge;
    private CompositionAnimator.SpringHoverRingHandle? _activeSpringRing;

    public LaunchpadItem Item { get; }
    public double IconSize { get; }

    public bool AllowHover
    {
        get => _allowHover;
        set
        {
            _allowHover = value;
            if (!value && _isHovered)
            {
                _isHovered = false;
                UpdateVisualScale();
            }
        }
    }

    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (_isSelected == value) return;
            _isSelected = value;
            _selectionBackdrop.Opacity = value ? 1.0 : 0.0;
            UpdateVisualScale();
        }
    }

    public bool IsFolderDropTarget
    {
        get => _isFolderDropTarget;
        set
        {
            if (_isFolderDropTarget == value) return;
            _isFolderDropTarget = value;
            if (!value) CancelSpringHoverRing();
            UpdateVisualScale();
        }
    }

    public bool ShowLockBadge
    {
        get => _showLockBadge;
        set
        {
            if (_showLockBadge == value) return;
            _showLockBadge = value;
            if (_lockBadge is not null)
            {
                _lockBadge.Visibility = value ? Visibility.Visible : Visibility.Collapsed;
            }
        }
    }

    public void StartSpringHoverRing(double durationSeconds)
    {
        CancelSpringHoverRing();
        float ringSize = (float)(IconSize * 0.96);
        float corner = (float)(IconSize * 0.23);
        _activeSpringRing = CompositionAnimator.StartSpringHoverRing(
            _springHoverRingHost,
            ringSize,
            corner,
            durationSeconds,
            _isDark);
    }

    public void CancelSpringHoverRing()
    {
        if (_activeSpringRing is not null)
        {
            _activeSpringRing.Dispose();
            _activeSpringRing = null;
        }
        else
        {
            CompositionAnimator.StopSpringHoverRing(_springHoverRingHost);
        }
    }

    public LaunchpadTileControl(
        LaunchpadItem item,
        IconCacheService iconCache,
        FrameworkElement themeScope,
        double iconSize,
        double cellWidth,
        double cellHeight,
        bool showLabel,
        bool isDragPreview = false)
    {
        Item = item;
        IconSize = iconSize;

        Width = cellWidth;
        Height = cellHeight;
        Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        HorizontalAlignment = HorizontalAlignment.Center;
        VerticalAlignment = VerticalAlignment.Center;

        bool isDark = themeScope.ActualTheme == ElementTheme.Dark;
        _isDark = isDark;
        CompositionAnimator.EnableTranslation(this);

        // Keyboard / focus selection backdrop pill
        _selectionBackdrop = new Border
        {
            CornerRadius = new CornerRadius(16),
            Margin = new Thickness(4, 2, 4, 2),
            BorderThickness = new Thickness(1),
            Opacity = 0.0,
            IsHitTestVisible = false,
            Background = ThemeBrushHelper.GetBrush(themeScope, "LaunchNowSelectionBgBrush"),
            BorderBrush = ThemeBrushHelper.GetBrush(themeScope, "LaunchNowSelectionBorderBrush")
        };

        // Complete unclipped rounded-rectangle GPU progress ring strictly inside _iconHost (shown ONLY during 2s hold)
        double frameSide = iconSize * 0.96;

        _springHoverRingHost = new Grid
        {
            Width = frameSide,
            Height = frameSide,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Visibility = Visibility.Collapsed,
            IsHitTestVisible = false
        };

        var stack = new StackPanel
        {
            Orientation = Orientation.Vertical,
            Spacing = 7,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };

        _iconHost = new Grid
        {
            Width = iconSize,
            Height = iconSize,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };

        if (item.IsApp && item.App is not null)
        {
            double imgSide = iconSize * 0.82;

            _placeholderBadge = new Border
            {
                Width = iconSize * 0.76,
                Height = iconSize * 0.76,
                CornerRadius = new CornerRadius(iconSize * 0.19),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Background = ThemeBrushHelper.GetBrush(themeScope, "LaunchNowPlaceholderIconBgBrush"),
                Child = new FontIcon
                {
                    Glyph = "\uE74C",
                    FontSize = Math.Max(16, iconSize * 0.36),
                    Opacity = 0.55
                }
            };

            var shadowHost = new Grid
            {
                Width = imgSide,
                Height = imgSide,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                IsHitTestVisible = false
            };

            _appImage = new Image
            {
                Width = imgSide,
                Height = imgSide,
                Stretch = Stretch.Uniform,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };

            // Subtle alpha-hugging ambient shadow around the icon (just a touch of depth, never heavy)
            float shadowBlur = isDragPreview ? 18f : 11f;
            float shadowOffsetY = isDragPreview ? 7f : 3.5f;
            float shadowOpacity = isDragPreview
                ? (isDark ? 0.38f : 0.24f)
                : (isDark ? 0.28f : 0.16f);
            CompositionAnimator.AttachImageAlphaShadow(shadowHost, _appImage, shadowBlur, shadowOffsetY, shadowOpacity);

            _iconHost.Children.Add(_placeholderBadge);
            _iconHost.Children.Add(shadowHost);
            _iconHost.Children.Add(_appImage);
            RefreshAppImage(iconCache, item.App);
        }
        else if (item.IsFolder && item.Folder is not null)
        {
            double boxSize = iconSize * 0.82;
            double corner = boxSize * 0.23;
            double innerPad = Math.Max(5, boxSize * 0.11);
            double gap = Math.Max(3, boxSize * 0.06);

            var folderShadowHost = new Grid
            {
                Width = boxSize,
                Height = boxSize,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                IsHitTestVisible = false
            };

            float shadowBlur = isDragPreview ? 18f : 12f;
            float shadowOffsetY = isDragPreview ? 7f : 3.5f;
            float shadowOpacity = isDragPreview
                ? (isDark ? 0.36f : 0.22f)
                : (isDark ? 0.25f : 0.14f);
            CompositionAnimator.AttachRoundedRectShadow(folderShadowHost, (float)corner, shadowBlur, shadowOffsetY, shadowOpacity);

            var folderBox = new Border
            {
                Width = boxSize,
                Height = boxSize,
                CornerRadius = new CornerRadius(corner),
                BorderThickness = new Thickness(1.2),
                Padding = new Thickness(innerPad),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Background = ThemeBrushHelper.GetBrush(themeScope, "LaunchNowFolderTileBgBrush"),
                BorderBrush = ThemeBrushHelper.GetBrush(themeScope, "LaunchNowFolderTileBorderBrush")
            };

            var miniGrid = new Grid
            {
                ColumnSpacing = gap,
                RowSpacing = gap
            };
            miniGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            miniGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            miniGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            miniGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

            int count = Math.Min(4, item.Folder.Apps.Count);
            for (int i = 0; i < count; i++)
            {
                var subApp = item.Folder.Apps[i];
                var miniImg = new Image
                {
                    Stretch = Stretch.Uniform,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                };
                Grid.SetRow(miniImg, i / 2);
                Grid.SetColumn(miniImg, i % 2);
                miniGrid.Children.Add(miniImg);
                _folderPreviewImages.Add((subApp, miniImg));

                var bmp = iconCache.GetOrCreateBitmap(subApp.CachedIconPath);
                if (bmp is not null) miniImg.Source = bmp;
            }

            folderBox.Child = miniGrid;
            _iconHost.Children.Add(folderShadowHost);
            _iconHost.Children.Add(folderBox);
        }

        _iconHost.Children.Add(_springHoverRingHost);

        if (isDragPreview)
        {
            double badgeSize = Math.Max(20, iconSize * 0.30);
            _lockBadge = new Border
            {
                Width = badgeSize,
                Height = badgeSize,
                CornerRadius = new CornerRadius(badgeSize * 0.5),
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(0, 1, 1, 0),
                Background = ThemeBrushHelper.GetBrush(themeScope, "LaunchNowLockBadgeBgBrush"),
                BorderThickness = new Thickness(1),
                BorderBrush = new SolidColorBrush(Microsoft.UI.ColorHelper.FromArgb(90, 255, 255, 255)),
                Visibility = Visibility.Collapsed,
                IsHitTestVisible = false,
                Child = new FontIcon
                {
                    Glyph = "\uE72E",
                    FontSize = Math.Max(10, badgeSize * 0.52),
                    Foreground = new SolidColorBrush(Microsoft.UI.Colors.White),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                }
            };
            _iconHost.Children.Add(_lockBadge);
        }

        _label = new TextBlock
        {
            Text = item.DisplayName,
            FontSize = 12,
            FontWeight = FontWeights.Normal,
            TextAlignment = TextAlignment.Center,
            MaxLines = 2,
            TextWrapping = TextWrapping.Wrap,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Width = Math.Max(48, cellWidth - 10),
            HorizontalAlignment = HorizontalAlignment.Center,
            Visibility = showLabel ? Visibility.Visible : Visibility.Collapsed,
            Foreground = ThemeBrushHelper.GetBrush(themeScope, "LaunchNowTextPrimaryBrush")
        };

        stack.Children.Add(_iconHost);
        stack.Children.Add(_label);

        Children.Add(_selectionBackdrop);
        Children.Add(stack);

        PointerEntered += OnPointerEntered;
        PointerExited += OnPointerExited;
        Loaded += (_, _) => CompositionAnimator.SetCenterPoint(_iconHost);
    }

    public void RefreshIconIfMatching(AppItem updatedApp, IconCacheService iconCache)
    {
        if (Item.IsApp && Item.App is not null && Item.App.Equals(updatedApp))
        {
            RefreshAppImage(iconCache, updatedApp);
            return;
        }

        if (_folderPreviewImages.Count > 0)
        {
            foreach (var (subApp, img) in _folderPreviewImages)
            {
                if (subApp.Equals(updatedApp))
                {
                    var bmp = iconCache.GetOrCreateBitmap(updatedApp.CachedIconPath);
                    if (bmp is not null) img.Source = bmp;
                }
            }
        }
    }

    private void RefreshAppImage(IconCacheService iconCache, AppItem app)
    {
        if (_appImage is null) return;
        var bmp = iconCache.GetOrCreateBitmap(app.CachedIconPath);
        if (bmp is not null)
        {
            _appImage.Source = bmp;
            if (_placeholderBadge is not null) _placeholderBadge.Visibility = Visibility.Collapsed;
        }
    }

    private void OnPointerEntered(object sender, PointerRoutedEventArgs e)
    {
        if (!_allowHover) return;
        _isHovered = true;
        UpdateVisualScale();
    }

    private void OnPointerExited(object sender, PointerRoutedEventArgs e)
    {
        if (!_isHovered) return;
        _isHovered = false;
        UpdateVisualScale();
    }

    private void UpdateVisualScale()
    {
        float scale = 1.0f;
        if (_isFolderDropTarget) scale = 1.20f;
        else if (_isSelected) scale = 1.18f;
        else if (_isHovered && _allowHover) scale = 1.18f;

        CompositionAnimator.AnimateSpringScale(_iconHost, scale);
    }

    public static LaunchpadTileControl CreateDragPreview(
        LaunchpadItem item,
        IconCacheService iconCache,
        FrameworkElement themeScope,
        double iconSize,
        double cellWidth,
        double cellHeight,
        bool showLabel)
    {
        var preview = new LaunchpadTileControl(
            item,
            iconCache,
            themeScope,
            iconSize,
            cellWidth,
            cellHeight,
            showLabel,
            isDragPreview: true)
        {
            AllowHover = false,
            IsHitTestVisible = false
        };
        return preview;
    }
}
