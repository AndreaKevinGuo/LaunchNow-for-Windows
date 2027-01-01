using System;
using LaunchNow.Models;
using LaunchNow.Native;
using Microsoft.UI.Windowing;

namespace LaunchNow.Helpers;

/// <summary>
/// Manages true zero-border Classic Fullscreen (AppWindowPresenterKind.FullScreen)
/// and chromeless Modern Rounded Windowed geometry across multi-monitor DPI displays.
/// </summary>
public sealed class WindowModeHelper
{
    public const int GlobalHotkeyId = 0x4C4E; // "LN"
    public const int MinWindowWidthDip = 800;
    public const int MinWindowHeightDip = 600;

    // Transparent outer gutter in Modern Windowed Mode for soft GPU elevation DropShadow
    public const int WindowShadowPadLeftDip = 26;
    public const int WindowShadowPadTopDip = 20;
    public const int WindowShadowPadRightDip = 26;
    public const int WindowShadowPadBottomDip = 32;
    public const int WindowShadowPadHorizontalDip = WindowShadowPadLeftDip + WindowShadowPadRightDip;
    public const int WindowShadowPadVerticalDip = WindowShadowPadTopDip + WindowShadowPadBottomDip;

    private readonly nint _hwnd;
    private readonly AppWindow _appWindow;
    private bool _hotkeyRegistered;
    private nint _lastGeometryMonitor;
    private bool? _lastGeometryFullscreen;

    public WindowModeHelper(nint hwnd, AppWindow appWindow)
    {
        _hwnd = hwnd;
        _appWindow = appWindow;
        ConfigureBaseBorderlessChrome();
    }

    private void ConfigureBaseBorderlessChrome()
    {
        _appWindow.IsShownInSwitchers = false;

        if (_appWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.SetBorderAndTitleBar(false, false);
            presenter.IsMaximizable = false;
            presenter.IsMinimizable = false;
            presenter.IsResizable = true;
            presenter.IsAlwaysOnTop = true;
        }

        // AppWindow.IsShownInSwitchers = false already hides LaunchNow from both Taskbar and Alt+Tab
        // natively without WS_EX_TOOLWINDOW (which breaks Windows 11 TSF / Chinese Pinyin IME input!).
        Win32Interop.ExtendFrameIntoEntireClientArea(_hwnd);
        Win32Interop.SetCornerPreference(_hwnd, Win32Interop.DWMWCP_DONOTROUND);
        Win32Interop.SetBorderColor(_hwnd, Win32Interop.DWMWA_COLOR_NONE);
    }

    /// <summary>
    /// Fast path on window open: skips redundant SetWindowPos / SWP_FRAMECHANGED / DWM calls
    /// when the cursor is still on the same monitor and mode hasn't changed, keeping Show silky smooth.
    /// </summary>
    public bool EnsureModeGeometryForShow(bool isFullscreen, AppSettings settings)
    {
        nint cursorMon = Win32Interop.GetMonitorHandleAtCursor();
        if (_lastGeometryFullscreen == isFullscreen && _lastGeometryMonitor == cursorMon && cursorMon != nint.Zero)
        {
            return false;
        }

        ApplyModeGeometry(isFullscreen, settings, useCursorMonitor: true);
        return true;
    }

    public void InvalidateGeometryCache()
    {
        _lastGeometryMonitor = nint.Zero;
        _lastGeometryFullscreen = null;
    }

    public double GetDpiScale()
    {
        uint dpi = Win32Interop.GetDpiForWindow(_hwnd);
        return dpi == 0 ? 1.0 : dpi / 96.0;
    }

    public void ApplyModeGeometry(bool isFullscreen, AppSettings settings, bool useCursorMonitor)
    {
        nint targetMon = useCursorMonitor
            ? Win32Interop.GetMonitorHandleAtCursor()
            : Win32Interop.MonitorFromWindow(_hwnd, Win32Interop.MONITOR_DEFAULTTONEAREST);

        var monInfo = useCursorMonitor
            ? Win32Interop.GetMonitorInfoAtCursor()
            : Win32Interop.GetMonitorInfoForWindow(_hwnd);

        bool modeChanged = _lastGeometryFullscreen != isFullscreen;
        _lastGeometryMonitor = targetMon;
        _lastGeometryFullscreen = isFullscreen;

        if (isFullscreen)
        {
            var rc = monInfo.rcMonitor;
            bool presenterChanged = _appWindow.Presenter.Kind != AppWindowPresenterKind.FullScreen;

            if (modeChanged || presenterChanged)
            {
                Win32Interop.SetCornerPreference(_hwnd, Win32Interop.DWMWCP_DONOTROUND);
                Win32Interop.SetBorderColor(_hwnd, Win32Interop.DWMWA_COLOR_NONE);
                Win32Interop.ExtendFrameIntoEntireClientArea(_hwnd);
                Win32Interop.SetRoundedRegion(_hwnd, 0, 0, 0);

                if (presenterChanged)
                {
                    Win32Interop.SetWindowPos(
                        _hwnd,
                        Win32Interop.HWND_TOPMOST,
                        rc.Left,
                        rc.Top,
                        rc.Width,
                        rc.Height,
                        Win32Interop.SWP_FRAMECHANGED | Win32Interop.SWP_NOACTIVATE);
                    _appWindow.SetPresenter(AppWindowPresenterKind.FullScreen);
                }

                // Re-assert zero border/frame AFTER SetPresenter(FullScreen) so Windows 11 never draws a 1px edge!
                Win32Interop.StripFullscreenBorderStyles(_hwnd);
                Win32Interop.SetCornerPreference(_hwnd, Win32Interop.DWMWCP_DONOTROUND);
                Win32Interop.SetBorderColor(_hwnd, Win32Interop.DWMWA_COLOR_NONE);
                Win32Interop.ExtendFrameIntoEntireClientArea(_hwnd);
                Win32Interop.SetWindowPos(
                    _hwnd,
                    Win32Interop.HWND_TOPMOST,
                    rc.Left,
                    rc.Top,
                    rc.Width,
                    rc.Height,
                    Win32Interop.SWP_FRAMECHANGED | Win32Interop.SWP_NOACTIVATE);
            }
            else
            {
                // Same mode, moved across monitors: skip redundant SWP_FRAMECHANGED / DWM resets.
                Win32Interop.SetWindowPos(
                    _hwnd,
                    Win32Interop.HWND_TOPMOST,
                    rc.Left,
                    rc.Top,
                    rc.Width,
                    rc.Height,
                    Win32Interop.SWP_NOACTIVATE);
            }
        }
        else
        {
            bool presenterChanged = _appWindow.Presenter.Kind != AppWindowPresenterKind.Overlapped;
            if (modeChanged || presenterChanged)
            {
                if (presenterChanged)
                {
                    _appWindow.SetPresenter(AppWindowPresenterKind.Overlapped);
                }

                if (_appWindow.Presenter is OverlappedPresenter presenter)
                {
                    presenter.SetBorderAndTitleBar(false, false);
                    presenter.IsMaximizable = false;
                    presenter.IsMinimizable = false;
                    presenter.IsResizable = true;
                    presenter.IsAlwaysOnTop = true;
                }

                // Re-assert zero OS frame/caption border & true DWM transparency so our 28px SystemBackdropElement owns the curve!
                Win32Interop.StripWindowedNonClientCaptionStyles(_hwnd);
                Win32Interop.SetRoundedRegion(_hwnd, 0, 0, 0);
                Win32Interop.SetCornerPreference(_hwnd, Win32Interop.DWMWCP_DONOTROUND);
                Win32Interop.SetBorderColor(_hwnd, Win32Interop.DWMWA_COLOR_NONE);
                Win32Interop.EnableTrueWindowTransparency(_hwnd, enable: true);
            }

            var work = monInfo.rcWork;
            double scale = GetDpiScale();
            int minCardW = (int)Math.Round(MinWindowWidthDip * scale);
            int minCardH = (int)Math.Round(MinWindowHeightDip * scale);
            int padW = (int)Math.Round(WindowShadowPadHorizontalDip * scale);
            int padH = (int)Math.Round(WindowShadowPadVerticalDip * scale);

            int cardW;
            int cardH;

            if (settings.SavedWindowWidth >= MinWindowWidthDip && settings.SavedWindowHeight >= MinWindowHeightDip)
            {
                cardW = (int)Math.Round(settings.SavedWindowWidth * scale);
                cardH = (int)Math.Round(settings.SavedWindowHeight * scale);
            }
            else
            {
                // 4:3 signature LaunchNow windowed ratio
                cardW = Math.Max(minCardW, (int)Math.Round(work.Width * 0.58));
                cardH = Math.Max(minCardH, (int)Math.Round(cardW * 0.75));
            }

            int maxCardW = Math.Max(minCardW, (int)Math.Round(work.Width * 0.92) - padW);
            int maxCardH = Math.Max(minCardH, (int)Math.Round(work.Height * 0.90) - padH);
            cardW = Math.Clamp(cardW, Math.Min(minCardW, maxCardW), maxCardW);
            cardH = Math.Clamp(cardH, Math.Min(minCardH, maxCardH), maxCardH);

            int targetW = cardW + padW;
            int targetH = cardH + padH;

            int x = work.Left + (work.Width - targetW) / 2;
            int y = work.Top + (work.Height - targetH) / 2;

            uint swpFlags = Win32Interop.SWP_NOACTIVATE;
            if (modeChanged || presenterChanged)
            {
                swpFlags |= Win32Interop.SWP_FRAMECHANGED;
            }

            Win32Interop.SetWindowPos(
                _hwnd,
                Win32Interop.HWND_TOPMOST,
                x,
                y,
                targetW,
                targetH,
                swpFlags);
        }
    }

    public void UpdateWindowRoundedMask(bool isFullscreen)
    {
        Win32Interop.SetRoundedRegion(_hwnd, 0, 0, 0);
        if (!isFullscreen)
        {
            Win32Interop.EnableTrueWindowTransparency(_hwnd, enable: true);
        }
    }

    public bool RegisterGlobalHotkey(HotKeyShortcut? shortcut)
    {
        UnregisterGlobalHotkey();

        if (shortcut is null || !shortcut.IsValid)
        {
            return true;
        }

        uint mods = shortcut.Modifiers | Win32Interop.MOD_NOREPEAT;
        _hotkeyRegistered = Win32Interop.RegisterHotKey(_hwnd, GlobalHotkeyId, mods, shortcut.VirtualKey);
        return _hotkeyRegistered;
    }

    public bool RegisterGlobalHotkey(HotkeyPreset preset)
    {
        return RegisterGlobalHotkey(HotKeyShortcut.FromLegacyPreset(preset));
    }

    public void UnregisterGlobalHotkey()
    {
        if (!_hotkeyRegistered) return;
        Win32Interop.UnregisterHotKey(_hwnd, GlobalHotkeyId);
        _hotkeyRegistered = false;
    }
}
