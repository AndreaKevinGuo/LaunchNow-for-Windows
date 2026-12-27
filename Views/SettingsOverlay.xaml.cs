using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using LaunchNow.Helpers;
using LaunchNow.Models;
using LaunchNow.Native;
using LaunchNow.Services;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.Storage.Pickers;
using Windows.System;
using Windows.UI.Core;
using WinRT.Interop;

namespace LaunchNow.Views;

public sealed partial class SettingsOverlay : UserControl
{
    private enum FeedbackTone
    {
        Info,
        Success,
        Warning,
        Danger
    }

    private readonly UpdaterService _updater = new();
    private LaunchpadStore? _store;
    private nint _windowHwnd;
    private bool _suppressEvents;
    private bool _isAnimatingOut;
    private bool _isRecordingHotkey;
    private bool _justRecordedHotkey;
    private bool _isCheckingUpdates;
    private bool _isFeedbackModalAnimatingOut;
    private bool _isHiddenPickerAnimatingOut;
    private bool _feedbackIsDestructive;
    private Action? _pendingFeedbackAction;
    private readonly HashSet<string> _pendingHideIds = new(StringComparer.OrdinalIgnoreCase);

    public event Action? Closing;
    public event Action? Closed;
    public event Action? ShowWelcomeRequested;
    public event Action? QuitRequested;
    public event Action<bool>? PickerActiveChanged;
    public event Action<bool>? HotkeyRecordingChanged;

    public bool IsOpen => Visibility == Visibility.Visible && !_isAnimatingOut;

    public SettingsOverlay()
    {
        InitializeComponent();
        ActualThemeChanged += (_, _) =>
        {
            if (Visibility == Visibility.Visible) SyncFromStore();
        };
    }

    public void Initialize(LaunchpadStore store, nint windowHwnd)
    {
        _store = store;
        _windowHwnd = windowHwnd;
        _store.SettingsChanged += SyncFromStore;
        LocalizationService.Instance.LanguageChanged += SyncFromStore;
    }

    public void SetHotkeyConflictWarning(bool hasConflict)
    {
        HotkeyWarningText.Visibility = hasConflict ? Visibility.Visible : Visibility.Collapsed;
        HotkeyWarningText.Text = LocalizationService.Instance["HotkeyFailed"];
        if (hasConflict && _justRecordedHotkey && IsOpen)
        {
            _justRecordedHotkey = false;
            var loc = LocalizationService.Instance;
            ShowFeedbackDialog(loc["HotkeyConflictTitle"], loc["HotkeyConflictDesc"], FeedbackTone.Warning);
        }
        else if (!hasConflict)
        {
            _justRecordedHotkey = false;
        }
    }

    public void Open()
    {
        _isAnimatingOut = false;
        _justRecordedHotkey = false;
        StopHotkeyRecording();
        CloseFeedbackDialog(animate: false);
        CloseHiddenPickerModal(animate: false);
        SyncFromStore();

        Visibility = Visibility.Visible;
        IsHitTestVisible = true;
        DispatcherQueue.TryEnqueue(() =>
        {
            CompositionAnimator.AnimateOverlayEnter(Scrim, SettingsCard, startScale: 0.93f, durationMs: 220);
        });
    }

    public void Close(bool animate = true)
    {
        if (Visibility != Visibility.Visible || _isAnimatingOut) return;
        StopHotkeyRecording();
        CloseFeedbackDialog(animate: false);
        CloseHiddenPickerModal(animate: false);
        IsHitTestVisible = false;
        Closing?.Invoke();

        if (!animate)
        {
            Visibility = Visibility.Collapsed;
            Closed?.Invoke();
            return;
        }

        _isAnimatingOut = true;
        CompositionAnimator.AnimateOverlayExit(Scrim, SettingsCard, () =>
        {
            _isAnimatingOut = false;
            Visibility = Visibility.Collapsed;
            Closed?.Invoke();
        }, endScale: 0.94f, durationMs: 165);
    }

    public bool HandleKeyDown(VirtualKey key)
    {
        if (!IsOpen) return false;
        if ((int)key == 229) return false; // Active IME composition key (VK_PROCESSKEY)

        if (FeedbackModalLayer.Visibility == Visibility.Visible)
        {
            if (key == VirtualKey.Escape)
            {
                CloseFeedbackDialog(animate: true);
                return true;
            }
            if (key == VirtualKey.Enter && !_feedbackIsDestructive)
            {
                CloseFeedbackDialog(animate: true);
                return true;
            }
            return true;
        }

        if (HiddenPickerModalLayer.Visibility == Visibility.Visible)
        {
            if (key == VirtualKey.Escape)
            {
                CloseHiddenPickerModal(animate: true);
                return true;
            }
            return false;
        }

        if (_isRecordingHotkey)
        {
            uint vk = (uint)key;

            // Escape cancels recording without changing existing shortcut
            if (key == VirtualKey.Escape)
            {
                StopHotkeyRecording();
                return true;
            }

            // Wait for non-modifier key
            if (HotKeyShortcut.IsModifierVirtualKey(vk))
            {
                return true;
            }

            uint mods = ReadActiveModifiers();

            // Backspace/Delete without modifiers clears shortcut
            if ((key == VirtualKey.Back || key == VirtualKey.Delete) && mods == 0)
            {
                _justRecordedHotkey = false;
                _store?.SetCustomHotkey(null);
                StopHotkeyRecording();
                return true;
            }

            // Require at least one modifier OR a Function key (F1..F24)
            if (mods == 0 && !HotKeyShortcut.IsFunctionKey(vk))
            {
                return true;
            }

            _justRecordedHotkey = true;
            _store?.SetCustomHotkey(new HotKeyShortcut { Modifiers = mods, VirtualKey = vk });
            StopHotkeyRecording();
            return true;
        }

        if (key == VirtualKey.Escape)
        {
            Close(animate: true);
            return true;
        }
        return false;
    }

    private static uint ReadActiveModifiers()
    {
        uint mods = 0;
        if (IsKeyDown(VirtualKey.Control)) mods |= Win32Interop.MOD_CONTROL;
        if (IsKeyDown(VirtualKey.Menu)) mods |= Win32Interop.MOD_ALT;
        if (IsKeyDown(VirtualKey.Shift)) mods |= Win32Interop.MOD_SHIFT;
        if (IsKeyDown(VirtualKey.LeftWindows) || IsKeyDown(VirtualKey.RightWindows)) mods |= Win32Interop.MOD_WIN;
        return mods;
    }

    private static bool IsKeyDown(VirtualKey key) =>
        InputKeyboardSource.GetKeyStateForCurrentThread(key).HasFlag(CoreVirtualKeyStates.Down);

    private void StartHotkeyRecording()
    {
        if (_isRecordingHotkey) return;
        _isRecordingHotkey = true;
        HotkeyRecordingChanged?.Invoke(true);
        UpdateHotkeyRecorderVisuals();
    }

    private void StopHotkeyRecording()
    {
        if (!_isRecordingHotkey) return;
        _isRecordingHotkey = false;
        HotkeyRecordingChanged?.Invoke(false);
        UpdateHotkeyRecorderVisuals();
    }

    private void UpdateHotkeyRecorderVisuals()
    {
        var loc = LocalizationService.Instance;
        var shortcut = _store?.Settings.ResolveEffectiveHotkey();

        if (_isRecordingHotkey)
        {
            BtnRecordHotkey.Content = loc["PressShortcut"];
            BtnRecordHotkey.BorderBrush = ThemeBrushHelper.GetBrush(this, "LaunchNowFolderDropBorderBrush");
            BtnClearHotkey.Visibility = Visibility.Collapsed;
        }
        else if (shortcut is not null && shortcut.IsValid)
        {
            BtnRecordHotkey.Content = shortcut.DisplayString;
            BtnRecordHotkey.ClearValue(BorderBrushProperty);
            BtnClearHotkey.Visibility = Visibility.Visible;
            ToolTipService.SetToolTip(BtnClearHotkey, loc["ClearShortcut"]);
        }
        else
        {
            BtnRecordHotkey.Content = loc["RecordShortcut"];
            BtnRecordHotkey.ClearValue(BorderBrushProperty);
            BtnClearHotkey.Visibility = Visibility.Collapsed;
        }
    }

    private void SyncFromStore()
    {
        if (_store is null) return;
        _suppressEvents = true;
        try
        {
            var loc = LocalizationService.Instance;
            var s = _store.Settings;

            SecAppearanceTitle.Text = loc["SectionAppearance"];
            LblFullscreen.Text = loc["ClassicFullscreen"];
            LblFullscreenDesc.Text = loc["ClassicFullscreenDesc"];
            LblShowAppName.Text = loc["ShowAppName"];
            LblBackdrop.Text = loc["BackdropMaterial"];
            LblTheme.Text = loc["Theme"];
            LblOpacity.Text = loc["MaterialOpacity"];
            LblIconSize.Text = loc["IconSize"];
            BtnDefaultIconSize.Content = loc["DefaultSize"];
            LblScrollSens.Text = loc["ScrollSensitivity"];

            SecSystemTitle.Text = loc["SectionSystem"];
            LblHotkey.Text = loc["GlobalHotkey"];
            HotkeyWarningText.Text = loc["HotkeyFailed"];
            LblShowTrayIcon.Text = loc["ShowTrayIcon"];
            LblStartup.Text = loc["LaunchAtStartup"];
            LblStartupDesc.Text = loc["LaunchAtStartupDesc"];
            LblStartInBackground.Text = loc["StartInBackground"];
            LblStartInBackgroundDesc.Text = loc["StartInBackgroundDesc"];
            LblLanguage.Text = loc["Language"];

            SecScanningTitle.Text = loc["SectionScanning"];
            LblScanStoreApps.Text = loc["ScanStoreApps"];
            LblScanStoreAppsDesc.Text = loc["ScanStoreAppsDesc"];
            LblFilterNoise.Text = loc["FilterNoise"];
            LblFilterNoiseDesc.Text = loc["FilterNoiseDesc"];
            BtnAddFolder.Content = loc["AddFolder"];
            BtnResetFolders.Content = loc["ResetToDefault"];

            SecHiddenTitle.Text = loc["SectionHiddenApps"];
            BtnAddHidden.Content = loc["AddHidden"];
            BtnClearHidden.Content = loc["ClearHidden"];
            LblSelectToHide.Text = loc["SelectAppsToHide"];
            HiddenPickerSearchBox.PlaceholderText = loc["SearchPlaceholder"];
            BtnCancelAddHidden.Content = loc["Cancel"];
            BtnConfirmAddHidden.Content = loc["Confirm"];

            SecDataTitle.Text = loc["SectionData"];
            BtnExport.Content = loc["ExportData"];
            BtnImport.Content = loc["ImportData"];
            BtnRefresh.Content = loc["Refresh"];
            LblCheckUpdates.Text = _isCheckingUpdates ? loc["CheckingUpdates"] : loc["CheckUpdates"];
            BtnWelcome.Content = loc["About"];
            BtnResetLayout.Content = loc["ResetLayout"];
            BtnQuit.Content = loc["Quit"];
            BtnFeedbackOk.Content = loc["OK"];
            BtnFeedbackCancel.Content = loc["Cancel"];

            FullscreenToggle.IsOn = s.IsFullscreenMode;
            ShowNameToggle.IsOn = s.ShowAppNameBelowIcon;
            ShowTrayToggle.IsOn = s.ShowTrayIcon;
            StartupToggle.IsOn = s.LaunchAtStartup;
            StartInBgToggle.IsOn = s.StartInBackground;
            ScanStoreAppsToggle.IsOn = _store.IsAppsFolderScanEnabled;
            FilterNoiseToggle.IsOn = s.FilterSystemNoise;

            OpacitySlider.Value = s.MaterialOpacity;
            ValOpacity.Text = $"{(int)Math.Round(s.MaterialOpacity * 100)}%";
            IconScaleSlider.Value = s.IconScale;
            ScrollSensSlider.Value = s.ScrollSensitivity;
            ValScrollSens.Text = $"{(int)Math.Round(s.ScrollSensitivity * 100)}%";

            UpdateHotkeyRecorderVisuals();

            BackdropCombo.ItemsSource = new[]
            {
                loc["MaterialAcrylicThin"],
                loc["MaterialAcrylicBase"],
                loc["MaterialMica"],
                loc["MaterialMicaAlt"]
            };
            BackdropCombo.SelectedIndex = s.BackdropStyle switch
            {
                BackdropStyle.AcrylicThin => 0,
                BackdropStyle.AcrylicBase => 1,
                BackdropStyle.Mica => 2,
                BackdropStyle.MicaAlt => 3,
                _ => 0
            };

            ThemeCombo.ItemsSource = new[]
            {
                loc["ThemeSystem"],
                loc["ThemeDark"],
                loc["ThemeLight"]
            };
            ThemeCombo.SelectedIndex = s.Theme switch
            {
                AppThemePreference.System => 0,
                AppThemePreference.Dark => 1,
                AppThemePreference.Light => 2,
                _ => 0
            };

            LanguageCombo.ItemsSource = new[]
            {
                loc["LanguageSystem"],
                loc["LanguageZh"],
                loc["LanguageEn"]
            };
            LanguageCombo.SelectedIndex = s.Language switch
            {
                AppLanguagePreference.System => 0,
                AppLanguagePreference.ZhHans => 1,
                AppLanguagePreference.En => 2,
                _ => 0
            };

            RebuildScanFoldersList();
            RebuildHiddenAppsList();
        }
        finally
        {
            _suppressEvents = false;
        }
    }

    private void RebuildScanFoldersList()
    {
        if (_store is null) return;
        ScanFoldersListPanel.Children.Clear();
        var loc = LocalizationService.Instance;

        var defaultPaths = _store.Settings.DefaultScanFolders;
        var customPaths = _store.Settings.CustomScanFolders;

        if (defaultPaths.Count == 0 && customPaths.Count == 0)
        {
            ScanFoldersListPanel.Children.Add(new TextBlock
            {
                Text = loc["NoFolders"],
                FontSize = 12,
                Foreground = ThemeBrushHelper.GetBrush(this, "LaunchNowTextTertiaryBrush")
            });
            return;
        }

        foreach (var path in defaultPaths)
        {
            ScanFoldersListPanel.Children.Add(CreateFolderRow(path, isDefault: true));
        }
        foreach (var path in customPaths)
        {
            ScanFoldersListPanel.Children.Add(CreateFolderRow(path, isDefault: false));
        }
    }

    private Grid CreateFolderRow(string path, bool isDefault)
    {
        bool isAppsFolder = StartMenuScanner.IsShellAppsFolderPath(path);
        var loc = LocalizationService.Instance;
        string displayText = isAppsFolder ? loc["ShellAppsFolderDisplay"] : path;

        var row = new Grid { ColumnSpacing = 8 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var icon = new FontIcon
        {
            Glyph = isAppsFolder ? "\uE71D" : "\uE8B7",
            FontSize = 13,
            Foreground = ThemeBrushHelper.GetBrush(this, "LaunchNowTextSecondaryBrush"),
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(icon, 0);

        var tb = new TextBlock
        {
            Text = displayText,
            FontSize = 12,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
            Foreground = ThemeBrushHelper.GetBrush(this, "LaunchNowTextSecondaryBrush")
        };
        ToolTipService.SetToolTip(tb, isAppsFolder ? loc["ScanStoreAppsDesc"] : path);
        Grid.SetColumn(tb, 1);

        var delBtn = new Button
        {
            Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Transparent),
            BorderThickness = new Thickness(0),
            Padding = new Thickness(6),
            CornerRadius = new CornerRadius(6),
            Content = new FontIcon
            {
                Glyph = "\uE74D",
                FontSize = 12,
                Foreground = ThemeBrushHelper.GetBrush(this, "LaunchNowTextTertiaryBrush")
            }
        };
        delBtn.Click += (_, _) => _store?.RemoveScanFolder(path, isDefault);
        Grid.SetColumn(delBtn, 2);

        row.Children.Add(icon);
        row.Children.Add(tb);
        row.Children.Add(delBtn);
        return row;
    }

    private void RebuildHiddenAppsList()
    {
        if (_store is null) return;
        HiddenAppsListPanel.Children.Clear();
        var loc = LocalizationService.Instance;

        var hiddenApps = _store.AllScannedApps
            .Where(a => _store.IsAppHidden(a.Id))
            .OrderBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();

        BtnClearHidden.IsEnabled = hiddenApps.Count > 0;

        if (hiddenApps.Count == 0)
        {
            HiddenAppsListPanel.Children.Add(new TextBlock
            {
                Text = loc["NoHiddenApps"],
                FontSize = 12,
                Foreground = ThemeBrushHelper.GetBrush(this, "LaunchNowTextTertiaryBrush")
            });
            return;
        }

        foreach (var app in hiddenApps)
        {
            var captured = app;
            var row = new Grid { ColumnSpacing = 10 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var img = new Image
            {
                Width = 20,
                Height = 20,
                Stretch = Microsoft.UI.Xaml.Media.Stretch.Uniform,
                Source = _store.IconCache.GetOrCreateBitmap(captured.CachedIconPath)
            };
            Grid.SetColumn(img, 0);

            var tb = new TextBlock
            {
                Text = captured.Name,
                FontSize = 13,
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Foreground = ThemeBrushHelper.GetBrush(this, "LaunchNowTextPrimaryBrush")
            };
            Grid.SetColumn(tb, 1);

            var unhideBtn = new Button
            {
                Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Transparent),
                BorderThickness = new Thickness(0),
                Padding = new Thickness(6),
                CornerRadius = new CornerRadius(6),
                Content = new FontIcon
                {
                    Glyph = "\uE74D",
                    FontSize = 12,
                    Foreground = ThemeBrushHelper.GetBrush(this, "LaunchNowTextSecondaryBrush")
                }
            };
            unhideBtn.Click += (_, _) => _store.SetAppHidden(captured, false);
            Grid.SetColumn(unhideBtn, 2);

            row.Children.Add(img);
            row.Children.Add(tb);
            row.Children.Add(unhideBtn);
            HiddenAppsListPanel.Children.Add(row);
        }
    }

    private void RebuildHiddenPickerCandidates()
    {
        if (_store is null) return;
        HiddenPickerCandidatesPanel.Children.Clear();
        string q = (HiddenPickerSearchBox.Text ?? string.Empty).Trim();

        var candidates = _store.AllScannedApps
            .Where(a => !_store.IsAppHidden(a.Id))
            .Where(a => string.IsNullOrEmpty(q) || SearchService.MatchesSimple(a, q))
            .OrderBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase)
            .Take(80)
            .ToList();

        foreach (var app in candidates)
        {
            var captured = app;
            var row = new Grid { ColumnSpacing = 10 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var img = new Image
            {
                Width = 20,
                Height = 20,
                Stretch = Microsoft.UI.Xaml.Media.Stretch.Uniform,
                VerticalAlignment = VerticalAlignment.Center,
                Source = _store.IconCache.GetOrCreateBitmap(captured.CachedIconPath)
            };
            Grid.SetColumn(img, 0);

            var infoStack = new StackPanel { Spacing = 1, VerticalAlignment = VerticalAlignment.Center };
            infoStack.Children.Add(new TextBlock
            {
                Text = captured.Name,
                FontSize = 13,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Foreground = ThemeBrushHelper.GetBrush(this, "LaunchNowTextPrimaryBrush")
            });
            infoStack.Children.Add(new TextBlock
            {
                Text = captured.FilePath,
                FontSize = 11,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Foreground = ThemeBrushHelper.GetBrush(this, "LaunchNowTextTertiaryBrush")
            });
            Grid.SetColumn(infoStack, 1);

            var cb = new CheckBox
            {
                MinWidth = 0,
                VerticalAlignment = VerticalAlignment.Center,
                IsChecked = _pendingHideIds.Contains(captured.Id)
            };
            cb.Checked += (_, _) => _pendingHideIds.Add(captured.Id);
            cb.Unchecked += (_, _) => _pendingHideIds.Remove(captured.Id);
            Grid.SetColumn(cb, 2);

            row.Children.Add(img);
            row.Children.Add(infoStack);
            row.Children.Add(cb);
            HiddenPickerCandidatesPanel.Children.Add(row);
        }
    }

    // -------------------------------------------------------------------------
    // Event Handlers
    // -------------------------------------------------------------------------
    private void Scrim_PointerPressed(object sender, PointerRoutedEventArgs e)
    {
        e.Handled = true;
        Close(animate: true);
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e) => Close(animate: true);

    private void FullscreenToggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (_suppressEvents || _store is null) return;
        _store.SetFullscreenMode(FullscreenToggle.IsOn);
    }

    private void ShowNameToggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (_suppressEvents || _store is null) return;
        _store.SetShowAppName(ShowNameToggle.IsOn);
    }

    private void BackdropCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressEvents || _store is null) return;
        var style = BackdropCombo.SelectedIndex switch
        {
            0 => BackdropStyle.AcrylicThin,
            1 => BackdropStyle.AcrylicBase,
            2 => BackdropStyle.Mica,
            3 => BackdropStyle.MicaAlt,
            _ => BackdropStyle.AcrylicThin
        };
        _store.SetBackdropStyle(style);
    }

    private void ThemeCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressEvents || _store is null) return;
        var pref = ThemeCombo.SelectedIndex switch
        {
            1 => AppThemePreference.Dark,
            2 => AppThemePreference.Light,
            _ => AppThemePreference.System
        };
        _store.SetTheme(pref);
    }

    private void OpacitySlider_ValueChanged(object sender, Microsoft.UI.Xaml.Controls.Primitives.RangeBaseValueChangedEventArgs e)
    {
        if (_suppressEvents || _store is null) return;
        ValOpacity.Text = $"{(int)Math.Round(e.NewValue * 100)}%";
        _store.SetMaterialOpacity(e.NewValue);
    }

    private void IconScaleSlider_ValueChanged(object sender, Microsoft.UI.Xaml.Controls.Primitives.RangeBaseValueChangedEventArgs e)
    {
        if (_suppressEvents || _store is null) return;
        _store.SetIconScale(e.NewValue);
    }

    private void BtnDefaultIconSize_Click(object sender, RoutedEventArgs e)
    {
        IconScaleSlider.Value = 0.85;
        _store?.SetIconScale(0.85);
    }

    private void ScrollSensSlider_ValueChanged(object sender, Microsoft.UI.Xaml.Controls.Primitives.RangeBaseValueChangedEventArgs e)
    {
        if (_suppressEvents || _store is null) return;
        ValScrollSens.Text = $"{(int)Math.Round(e.NewValue * 100)}%";
        _store.SetScrollSensitivity(e.NewValue);
    }

    private void BtnRecordHotkey_Click(object sender, RoutedEventArgs e)
    {
        if (_isRecordingHotkey) StopHotkeyRecording();
        else StartHotkeyRecording();
    }

    private void BtnClearHotkey_Click(object sender, RoutedEventArgs e)
    {
        StopHotkeyRecording();
        _store?.SetCustomHotkey(null);
    }

    private void ShowTrayToggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (_suppressEvents || _store is null) return;
        _store.SetShowTrayIcon(ShowTrayToggle.IsOn);
    }

    private void StartupToggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (_suppressEvents || _store is null) return;
        _store.SetLaunchAtStartup(StartupToggle.IsOn);
    }

    private void StartInBgToggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (_suppressEvents || _store is null) return;
        _store.SetStartInBackground(StartInBgToggle.IsOn);
    }

    private void LanguageCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressEvents || _store is null) return;
        var lang = LanguageCombo.SelectedIndex switch
        {
            1 => AppLanguagePreference.ZhHans,
            2 => AppLanguagePreference.En,
            _ => AppLanguagePreference.System
        };
        _store.SetLanguage(lang);
    }

    private void ScanStoreAppsToggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (_suppressEvents || _store is null) return;
        _store.SetAppsFolderScanEnabled(ScanStoreAppsToggle.IsOn);
    }

    private void FilterNoiseToggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (_suppressEvents || _store is null) return;
        _store.SetFilterSystemNoise(FilterNoiseToggle.IsOn);
    }

    // -------------------------------------------------------------------------
    // Pop-up Feedback & Hidden-App Picker Modals (always centered above Settings)
    // -------------------------------------------------------------------------
    private void ShowFeedbackDialog(
        string title,
        string message,
        FeedbackTone tone,
        string? actionButtonText = null,
        Action? onAction = null,
        bool isDestructiveConfirm = false)
    {
        var loc = LocalizationService.Instance;
        _isFeedbackModalAnimatingOut = false;
        _feedbackIsDestructive = isDestructiveConfirm;
        _pendingFeedbackAction = onAction;

        FeedbackTitleText.Text = title;
        FeedbackMessageText.Text = message;
        FeedbackMessageText.Visibility = string.IsNullOrWhiteSpace(message) ? Visibility.Collapsed : Visibility.Visible;

        (string glyph, Windows.UI.Color iconColor, Windows.UI.Color badgeBg) = tone switch
        {
            FeedbackTone.Success => ("\uE73E", Windows.UI.Color.FromArgb(255, 34, 197, 94), Windows.UI.Color.FromArgb(40, 34, 197, 94)),
            FeedbackTone.Warning => ("\uE7BA", Windows.UI.Color.FromArgb(255, 245, 158, 11), Windows.UI.Color.FromArgb(42, 245, 158, 11)),
            FeedbackTone.Danger => ("\uE7BA", Windows.UI.Color.FromArgb(255, 239, 68, 68), Windows.UI.Color.FromArgb(44, 239, 68, 68)),
            _ => ("\uE946", Windows.UI.Color.FromArgb(255, 59, 130, 246), Windows.UI.Color.FromArgb(40, 59, 130, 246))
        };

        FeedbackIconGlyph.Glyph = glyph;
        FeedbackIconGlyph.Foreground = new Microsoft.UI.Xaml.Media.SolidColorBrush(iconColor);
        FeedbackIconBadge.Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(badgeBg);

        if (isDestructiveConfirm && !string.IsNullOrEmpty(actionButtonText))
        {
            BtnFeedbackCancel.Content = loc["Cancel"];
            BtnFeedbackCancel.Visibility = Visibility.Visible;
            BtnFeedbackAction.Content = actionButtonText;
            BtnFeedbackAction.Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(Windows.UI.Color.FromArgb(255, 220, 38, 38));
            BtnFeedbackAction.Foreground = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.White);
            BtnFeedbackAction.Visibility = Visibility.Visible;
            BtnFeedbackOk.Visibility = Visibility.Collapsed;
        }
        else if (!string.IsNullOrEmpty(actionButtonText))
        {
            BtnFeedbackCancel.Visibility = Visibility.Collapsed;
            BtnFeedbackAction.Content = actionButtonText;
            BtnFeedbackAction.ClearValue(Control.BackgroundProperty);
            BtnFeedbackAction.ClearValue(Control.ForegroundProperty);
            BtnFeedbackAction.Visibility = Visibility.Visible;
            BtnFeedbackOk.Content = loc["OK"];
            BtnFeedbackOk.Visibility = Visibility.Visible;
        }
        else
        {
            BtnFeedbackCancel.Visibility = Visibility.Collapsed;
            BtnFeedbackAction.Visibility = Visibility.Collapsed;
            BtnFeedbackOk.Content = loc["OK"];
            BtnFeedbackOk.Visibility = Visibility.Visible;
        }

        FeedbackModalLayer.Visibility = Visibility.Visible;
        FeedbackModalLayer.IsHitTestVisible = true;
        DispatcherQueue.TryEnqueue(() =>
        {
            CompositionAnimator.AnimateOverlayEnter(FeedbackScrim, FeedbackModalCard, startScale: 0.92f, durationMs: 185);
        });
    }

    private void CloseFeedbackDialog(bool animate)
    {
        if (FeedbackModalLayer.Visibility != Visibility.Visible) return;
        _pendingFeedbackAction = null;
        _feedbackIsDestructive = false;

        if (!animate)
        {
            _isFeedbackModalAnimatingOut = false;
            FeedbackModalLayer.Visibility = Visibility.Collapsed;
            FeedbackModalLayer.IsHitTestVisible = false;
            return;
        }

        if (_isFeedbackModalAnimatingOut) return;
        _isFeedbackModalAnimatingOut = true;
        FeedbackModalLayer.IsHitTestVisible = false;
        CompositionAnimator.AnimateOverlayExit(FeedbackScrim, FeedbackModalCard, () =>
        {
            _isFeedbackModalAnimatingOut = false;
            FeedbackModalLayer.Visibility = Visibility.Collapsed;
        }, endScale: 0.94f, durationMs: 140);
    }

    private void OpenHiddenPickerModal()
    {
        _isHiddenPickerAnimatingOut = false;
        _pendingHideIds.Clear();
        HiddenPickerSearchBox.Text = string.Empty;
        RebuildHiddenPickerCandidates();

        HiddenPickerModalLayer.Visibility = Visibility.Visible;
        HiddenPickerModalLayer.IsHitTestVisible = true;
        DispatcherQueue.TryEnqueue(() =>
        {
            CompositionAnimator.AnimateOverlayEnter(HiddenPickerScrim, HiddenPickerModalCard, startScale: 0.92f, durationMs: 185);
            HiddenPickerSearchBox.Focus(FocusState.Programmatic);
        });
    }

    private void CloseHiddenPickerModal(bool animate)
    {
        if (HiddenPickerModalLayer.Visibility != Visibility.Visible) return;
        _pendingHideIds.Clear();

        if (!animate)
        {
            _isHiddenPickerAnimatingOut = false;
            HiddenPickerModalLayer.Visibility = Visibility.Collapsed;
            HiddenPickerModalLayer.IsHitTestVisible = false;
            return;
        }

        if (_isHiddenPickerAnimatingOut) return;
        _isHiddenPickerAnimatingOut = true;
        HiddenPickerModalLayer.IsHitTestVisible = false;
        CompositionAnimator.AnimateOverlayExit(HiddenPickerScrim, HiddenPickerModalCard, () =>
        {
            _isHiddenPickerAnimatingOut = false;
            HiddenPickerModalLayer.Visibility = Visibility.Collapsed;
        }, endScale: 0.94f, durationMs: 140);
    }

    private void FeedbackScrim_PointerPressed(object sender, PointerRoutedEventArgs e)
    {
        e.Handled = true;
        CloseFeedbackDialog(animate: true);
    }

    private void BtnFeedbackOk_Click(object sender, RoutedEventArgs e) => CloseFeedbackDialog(animate: true);

    private void BtnFeedbackCancel_Click(object sender, RoutedEventArgs e) => CloseFeedbackDialog(animate: true);

    private void BtnFeedbackAction_Click(object sender, RoutedEventArgs e)
    {
        var action = _pendingFeedbackAction;
        CloseFeedbackDialog(animate: false);
        action?.Invoke();
    }

    private void HiddenPickerScrim_PointerPressed(object sender, PointerRoutedEventArgs e)
    {
        e.Handled = true;
        CloseHiddenPickerModal(animate: true);
    }

    private async void BtnAddFolder_Click(object sender, RoutedEventArgs e)
    {
        if (_store is null || _windowHwnd == nint.Zero) return;
        PickerActiveChanged?.Invoke(true);
        try
        {
            var picker = new FolderPicker { SuggestedStartLocation = PickerLocationId.Desktop };
            picker.FileTypeFilter.Add("*");
            InitializeWithWindow.Initialize(picker, _windowHwnd);
            var folder = await picker.PickSingleFolderAsync();
            if (folder is not null && !string.IsNullOrEmpty(folder.Path))
            {
                var loc = LocalizationService.Instance;
                bool exists = _store.Settings.DefaultScanFolders.Contains(folder.Path, StringComparer.OrdinalIgnoreCase)
                    || _store.Settings.CustomScanFolders.Contains(folder.Path, StringComparer.OrdinalIgnoreCase);

                if (exists)
                {
                    ShowFeedbackDialog(loc["FolderAlreadyExistsTitle"], loc["FolderAlreadyExistsDesc"], FeedbackTone.Info);
                }
                else
                {
                    _store.AddCustomScanFolder(folder.Path);
                    ShowFeedbackDialog(loc["FolderAddedTitle"], folder.Path, FeedbackTone.Success);
                }
            }
        }
        catch { }
        finally
        {
            PickerActiveChanged?.Invoke(false);
        }
    }

    private async void BtnResetFolders_Click(object sender, RoutedEventArgs e)
    {
        if (_store is null) return;
        BtnResetFolders.IsEnabled = false;
        try
        {
            await _store.ResetScanFoldersToDefaultAsync();
            var loc = LocalizationService.Instance;
            ShowFeedbackDialog(
                loc["FoldersResetTitle"],
                string.Format(loc["FoldersResetDesc"], _store.AllScannedApps.Count),
                FeedbackTone.Success);
        }
        finally
        {
            BtnResetFolders.IsEnabled = true;
        }
    }

    private void BtnAddHidden_Click(object sender, RoutedEventArgs e) => OpenHiddenPickerModal();

    private void HiddenPickerSearchBox_TextChanged(object sender, TextChangedEventArgs e) => RebuildHiddenPickerCandidates();

    private void BtnCancelAddHidden_Click(object sender, RoutedEventArgs e) => CloseHiddenPickerModal(animate: true);

    private void BtnConfirmAddHidden_Click(object sender, RoutedEventArgs e)
    {
        if (_store is not null)
        {
            foreach (var id in _pendingHideIds)
            {
                var app = _store.AllScannedApps.FirstOrDefault(a => a.Id.Equals(id, StringComparison.OrdinalIgnoreCase));
                if (app is not null) _store.SetAppHidden(app, true);
            }
        }
        CloseHiddenPickerModal(animate: true);
    }

    private void BtnClearHidden_Click(object sender, RoutedEventArgs e)
    {
        if (_store is null) return;
        var loc = LocalizationService.Instance;
        if (_store.Settings.HiddenAppIds.Count == 0)
        {
            ShowFeedbackDialog(loc["NoHiddenApps"], string.Empty, FeedbackTone.Info);
            return;
        }

        _store.ClearAllHiddenApps();
        ShowFeedbackDialog(loc["HiddenClearedTitle"], loc["HiddenClearedDesc"], FeedbackTone.Success);
    }

    private async void BtnExport_Click(object sender, RoutedEventArgs e)
    {
        if (_store is null || _windowHwnd == nint.Zero) return;
        PickerActiveChanged?.Invoke(true);
        var loc = LocalizationService.Instance;
        try
        {
            var picker = new FileSavePicker
            {
                SuggestedStartLocation = PickerLocationId.Desktop,
                SuggestedFileName = $"LaunchNow_Backup_{DateTime.Now:yyyyMMdd_HHmmss}"
            };
            picker.FileTypeChoices.Add("LaunchNow Backup (JSON)", [".json"]);
            InitializeWithWindow.Initialize(picker, _windowHwnd);
            var file = await picker.PickSaveFileAsync();
            if (file is not null)
            {
                _store.ExportBackup(file.Path);
                ShowFeedbackDialog(
                    loc["ExportSuccess"],
                    $"{loc["ExportSuccessDesc"]}\n{file.Path}",
                    FeedbackTone.Success);
            }
        }
        catch
        {
            ShowFeedbackDialog(loc["ExportFailed"], loc["ExportFailedDesc"], FeedbackTone.Warning);
        }
        finally
        {
            PickerActiveChanged?.Invoke(false);
        }
    }

    private async void BtnImport_Click(object sender, RoutedEventArgs e)
    {
        if (_store is null || _windowHwnd == nint.Zero) return;
        PickerActiveChanged?.Invoke(true);
        var loc = LocalizationService.Instance;
        try
        {
            var picker = new FileOpenPicker { SuggestedStartLocation = PickerLocationId.Desktop };
            picker.FileTypeFilter.Add(".json");
            InitializeWithWindow.Initialize(picker, _windowHwnd);
            var file = await picker.PickSingleFileAsync();
            if (file is not null)
            {
                bool ok = await _store.ImportBackupAsync(file.Path);
                ShowFeedbackDialog(
                    loc[ok ? "ImportSuccess" : "ImportFailed"],
                    loc[ok ? "ImportSuccessDesc" : "ImportFailedDesc"],
                    ok ? FeedbackTone.Success : FeedbackTone.Warning);
            }
        }
        catch
        {
            ShowFeedbackDialog(loc["ImportFailed"], loc["ImportFailedDesc"], FeedbackTone.Warning);
        }
        finally
        {
            PickerActiveChanged?.Invoke(false);
        }
    }

    private async void BtnRefresh_Click(object sender, RoutedEventArgs e)
    {
        if (_store is null) return;
        BtnRefresh.IsEnabled = false;
        try
        {
            await _store.ScanApplicationsAsync();
            var loc = LocalizationService.Instance;
            ShowFeedbackDialog(
                loc["RefreshDoneTitle"],
                string.Format(loc["RefreshDoneDesc"], _store.AllScannedApps.Count),
                FeedbackTone.Success);
        }
        finally
        {
            BtnRefresh.IsEnabled = true;
        }
    }

    private async void BtnCheckUpdates_Click(object sender, RoutedEventArgs e)
    {
        if (_isCheckingUpdates) return;
        _isCheckingUpdates = true;
        var loc = LocalizationService.Instance;

        BtnCheckUpdates.IsEnabled = false;
        UpdateSpinner.IsActive = true;
        UpdateSpinner.Visibility = Visibility.Visible;
        LblCheckUpdates.Text = loc["CheckingUpdates"];

        try
        {
            var result = await _updater.CheckForUpdatesAsync();
            if (!result.Succeeded)
            {
                string? url = result.ReleaseUrl;
                ShowFeedbackDialog(
                    loc["UpdateCheckFailed"],
                    loc["UpdateCheckFailedDesc"],
                    FeedbackTone.Warning,
                    actionButtonText: loc["OpenGitHub"],
                    onAction: () => OpenReleaseUrl(url));
            }
            else if (result.HasUpdate)
            {
                string? url = result.ReleaseUrl;
                ShowFeedbackDialog(
                    loc["FoundNewVersion"] + result.LatestTag,
                    loc["GoToGithub"],
                    FeedbackTone.Info,
                    actionButtonText: loc["OpenGitHub"],
                    onAction: () => OpenReleaseUrl(url));
            }
            else
            {
                ShowFeedbackDialog(
                    loc["AlreadyLatest"] + "v" + result.CurrentVersion,
                    loc["Enjoy"],
                    FeedbackTone.Success);
            }
        }
        finally
        {
            _isCheckingUpdates = false;
            BtnCheckUpdates.IsEnabled = true;
            UpdateSpinner.IsActive = false;
            UpdateSpinner.Visibility = Visibility.Collapsed;
            LblCheckUpdates.Text = loc["CheckUpdates"];
        }
    }

    private static void OpenReleaseUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return;
        try
        {
            Process.Start(new ProcessStartInfo { FileName = url, UseShellExecute = true });
        }
        catch { }
    }

    private void BtnWelcome_Click(object sender, RoutedEventArgs e)
    {
        Close(animate: false);
        ShowWelcomeRequested?.Invoke();
    }

    private void BtnResetLayout_Click(object sender, RoutedEventArgs e)
    {
        var loc = LocalizationService.Instance;
        ShowFeedbackDialog(
            loc["ConfirmResetTitle"],
            loc["ConfirmResetDesc"],
            FeedbackTone.Danger,
            actionButtonText: loc["Reset"],
            onAction: () =>
            {
                _store?.ResetLayout();
                ShowFeedbackDialog(loc["LayoutResetDoneTitle"], loc["LayoutResetDoneDesc"], FeedbackTone.Success);
            },
            isDestructiveConfirm: true);
    }

    private void BtnQuit_Click(object sender, RoutedEventArgs e) => QuitRequested?.Invoke();
}
