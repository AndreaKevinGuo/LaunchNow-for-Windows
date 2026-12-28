using System;
using System.Runtime.InteropServices;
using LaunchNow.Models;
using LaunchNow.Native;
using Microsoft.UI.Composition;
using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace LaunchNow.Helpers;

/// <summary>
/// Unified SystemBackdrop that switches cleanly between Material (Acrylic / Mica),
/// alpha-zero Transparent brush, and Disabled (no controller) on the SAME connected target
/// without detaching or swapping Window.SystemBackdrop / SystemBackdropElement.SystemBackdrop.
///
/// Keeping the SystemBackdrop attached avoids two Windows App SDK 2.x bugs:
/// 1. Disposing a disconnected Window/DesktopWindowXamlSource target tears down the XAML tree (0xC0000005).
/// 2. Detaching SystemBackdropElement orphans ContentExternalBackdropLink for GC finalizer release
///    on the wrong thread (RPC_E_WRONG_THREAD -> Microsoft.UI.Input.dll 0xC0000409 fail-fast).
/// </summary>
public sealed partial class AdaptiveSystemBackdrop : SystemBackdrop
{
    private enum BackdropRenderMode
    {
        Disabled,
        Transparent,
        Material
    }

    private ICompositionSupportsSystemBackdrop? _connectedTarget;
    private DesktopAcrylicController? _acrylicController;
    private MicaController? _micaController;
    private SystemBackdropConfiguration? _configuration;
    private Windows.UI.Composition.Compositor? _sysCompositor;
    private Windows.UI.Composition.CompositionColorBrush? _transparentBrush;

    private BackdropRenderMode _mode = BackdropRenderMode.Disabled;
    private BackdropStyle _style = BackdropStyle.AcrylicThin;
    private bool _isDark = true;
    private double _materialOpacity = 0.72;
    private bool _isShutDown;

    public void SetMaterial(BackdropStyle style, bool isDark, double materialOpacity)
    {
        if (_isShutDown) return;
        _mode = BackdropRenderMode.Material;
        _style = style;
        _isDark = isDark;
        _materialOpacity = Math.Clamp(materialOpacity, 0.1, 1.0);
        ApplyToTarget();
    }

    public void SetTransparent()
    {
        if (_isShutDown) return;
        _mode = BackdropRenderMode.Transparent;
        ApplyToTarget();
    }

    public void SetDisabled()
    {
        if (_isShutDown) return;
        _mode = BackdropRenderMode.Disabled;
        ApplyToTarget();
    }

    public void Shutdown()
    {
        if (_isShutDown) return;
        _isShutDown = true;
        _mode = BackdropRenderMode.Disabled;
        DisposeControllers();
        DisposeTransparentBrush();
        if (_connectedTarget is not null)
        {
            try { _connectedTarget.SystemBackdrop = null; } catch { }
        }
        _configuration = null;
    }

    protected override void OnTargetConnected(ICompositionSupportsSystemBackdrop connectedTarget, XamlRoot xamlRoot)
    {
        base.OnTargetConnected(connectedTarget, xamlRoot);
        _connectedTarget = connectedTarget;
        try
        {
            _configuration = GetDefaultSystemBackdropConfiguration(connectedTarget, xamlRoot);
            _configuration.IsInputActive = true;
        }
        catch
        {
            _configuration = new SystemBackdropConfiguration { IsInputActive = true };
        }
        ApplyToTarget();
    }

    protected override void OnTargetDisconnected(ICompositionSupportsSystemBackdrop disconnectedTarget)
    {
        DisposeControllers();
        DisposeTransparentBrush();
        if (disconnectedTarget is not null)
        {
            try { disconnectedTarget.SystemBackdrop = null; } catch { }
        }
        _connectedTarget = null;
        _configuration = null;
        try { base.OnTargetDisconnected(disconnectedTarget); } catch { }
    }

    protected override void OnDefaultSystemBackdropConfigurationChanged(ICompositionSupportsSystemBackdrop target, XamlRoot xamlRoot)
    {
        if (_isShutDown || _connectedTarget is null || _configuration is null) return;
        if (_mode != BackdropRenderMode.Material) return;
        try
        {
            _configuration.IsInputActive = true;
            _configuration.Theme = _isDark ? SystemBackdropTheme.Dark : SystemBackdropTheme.Light;
        }
        catch { }
    }

    private void ApplyToTarget()
    {
        if (_isShutDown || _connectedTarget is null) return;

        if (_mode == BackdropRenderMode.Disabled)
        {
            DisposeControllers();
            DisposeTransparentBrush();
            try { _connectedTarget.SystemBackdrop = null; } catch { }
            return;
        }

        if (_mode == BackdropRenderMode.Transparent)
        {
            DisposeControllers();
            _sysCompositor ??= new Windows.UI.Composition.Compositor();
            _transparentBrush ??= _sysCompositor.CreateColorBrush(Color.FromArgb(0, 0, 0, 0));
            try { _connectedTarget.SystemBackdrop = _transparentBrush; } catch { }
            return;
        }

        // Material mode (DesktopAcrylic or Mica)
        if (_transparentBrush is not null)
        {
            try { _connectedTarget.SystemBackdrop = null; } catch { }
            DisposeTransparentBrush();
        }

        _configuration ??= new SystemBackdropConfiguration { IsInputActive = true };
        _configuration.IsInputActive = true;
        _configuration.Theme = _isDark ? SystemBackdropTheme.Dark : SystemBackdropTheme.Light;

        bool wantsMica = _style is BackdropStyle.Mica or BackdropStyle.MicaAlt;
        float op = (float)_materialOpacity;

        if (wantsMica && MicaController.IsSupported())
        {
            DisposeAcrylic();
            if (_micaController is null)
            {
                _micaController = new MicaController();
                _micaController.AddSystemBackdropTarget(_connectedTarget);
                _micaController.SetSystemBackdropConfiguration(_configuration);
            }

            _micaController.Kind = _style == BackdropStyle.MicaAlt ? MicaKind.BaseAlt : MicaKind.Base;
            _micaController.TintColor = _isDark
                ? Color.FromArgb(255, 22, 24, 30)
                : Color.FromArgb(255, 244, 246, 250);
            _micaController.TintOpacity = _isDark ? 0.35f + op * 0.55f : 0.45f + op * 0.45f;
            _micaController.LuminosityOpacity = 0.65f + op * 0.35f;
            _micaController.FallbackColor = _isDark
                ? Color.FromArgb(255, 26, 28, 34)
                : Color.FromArgb(255, 242, 244, 248);
        }
        else if (DesktopAcrylicController.IsSupported())
        {
            DisposeMica();
            if (_acrylicController is null)
            {
                _acrylicController = new DesktopAcrylicController();
                _acrylicController.AddSystemBackdropTarget(_connectedTarget);
                _acrylicController.SetSystemBackdropConfiguration(_configuration);
            }

            _acrylicController.Kind = _style == BackdropStyle.AcrylicBase
                ? DesktopAcrylicKind.Base
                : DesktopAcrylicKind.Thin;

            if (_isDark)
            {
                _acrylicController.TintColor = Color.FromArgb(255, 20, 22, 28);
                _acrylicController.TintOpacity = 0.12f + op * 0.68f;
                _acrylicController.LuminosityOpacity = 0.25f + op * 0.68f;
                _acrylicController.FallbackColor = Color.FromArgb(255, 26, 28, 34);
            }
            else
            {
                _acrylicController.TintColor = Color.FromArgb(255, 248, 250, 253);
                _acrylicController.TintOpacity = 0.16f + op * 0.66f;
                _acrylicController.LuminosityOpacity = 0.35f + op * 0.60f;
                _acrylicController.FallbackColor = Color.FromArgb(255, 242, 244, 248);
            }
        }
    }

    private void DisposeControllers()
    {
        DisposeAcrylic();
        DisposeMica();
    }

    private void DisposeAcrylic()
    {
        if (_acrylicController is null) return;
        try { _acrylicController.RemoveAllSystemBackdropTargets(); } catch { }
        try { _acrylicController.Dispose(); } catch { }
        _acrylicController = null;
    }

    private void DisposeMica()
    {
        if (_micaController is null) return;
        try { _micaController.RemoveAllSystemBackdropTargets(); } catch { }
        try { _micaController.Dispose(); } catch { }
        _micaController = null;
    }

    private void DisposeTransparentBrush()
    {
        if (_transparentBrush is null) return;
        try { _transparentBrush.Dispose(); } catch { }
        _transparentBrush = null;
    }
}

/// <summary>
/// Dual-mode backdrop coordinator:
/// - Classic Fullscreen: activates Acrylic / Mica directly on Window (zero white edge, 100% edge-to-edge!)
///   while disabling and hiding (Opacity=0) the inner SystemBackdropElement without detaching its backdrop link.
/// - Modern Windowed: switches Window backdrop to alpha-0 transparent and activates Acrylic / Mica on the
///   30 DIP GPU anti-aliased SystemBackdropElement.
/// </summary>
public sealed class WindowBackdropHelper : IDisposable
{
    public const float WindowedCornerRadiusDip = 30f;

    private readonly Window _window;
    private readonly nint _hwnd;
    private readonly SystemBackdropElement _backdropElement;
    private readonly AdaptiveSystemBackdrop _windowBackdrop;
    private readonly AdaptiveSystemBackdrop _elementBackdrop;
    private nint _dispatcherQueueController;
    private bool _backdropsAttached;
    private bool? _activeIsFullscreen;
    private bool _disposed;

    public WindowBackdropHelper(Window window, nint hwnd, SystemBackdropElement backdropElement)
    {
        _window = window;
        _hwnd = hwnd;
        _backdropElement = backdropElement;

        EnsureWindowsSystemDispatcherQueueController();
        Win32Interop.ExtendFrameIntoEntireClientArea(_hwnd);

        _windowBackdrop = new AdaptiveSystemBackdrop();
        _elementBackdrop = new AdaptiveSystemBackdrop();
    }

    public void Apply(BackdropStyle style, AppThemePreference themePref, double materialOpacity, bool isFullscreen)
    {
        if (_disposed) return;

        var root = _window.Content as FrameworkElement;
        if (root is not null)
        {
            root.RequestedTheme = themePref switch
            {
                AppThemePreference.Dark => ElementTheme.Dark,
                AppThemePreference.Light => ElementTheme.Light,
                _ => ElementTheme.Default
            };
        }

        bool isDark = ResolveIsDark(root, themePref);
        Win32Interop.SetImmersiveDarkMode(_hwnd, isDark);

        if (!_backdropsAttached)
        {
            _backdropsAttached = true;
            _backdropElement.Visibility = Visibility.Visible;
            _backdropElement.CornerRadius = new CornerRadius(WindowedCornerRadiusDip);
            _backdropElement.Margin = new Thickness(0);
            _window.SystemBackdrop = _windowBackdrop;
            _backdropElement.SystemBackdrop = _elementBackdrop;
        }

        if (_activeIsFullscreen != isFullscreen)
        {
            _activeIsFullscreen = isFullscreen;
            if (isFullscreen)
            {
                // Fullscreen: direct Window backdrop eliminates any possibility of white edges!
                _elementBackdrop.SetDisabled();
                _backdropElement.Opacity = 0.0;
                Win32Interop.EnableTrueWindowTransparency(_hwnd, enable: false);
                Win32Interop.ExtendFrameIntoEntireClientArea(_hwnd);
            }
            else
            {
                // Modern Windowed: true DWM alpha-0 transparent HWND + 30 DIP GPU anti-aliased SystemBackdropElement!
                Win32Interop.SetRoundedRegion(_hwnd, 0, 0, 0);
                Win32Interop.EnableTrueWindowTransparency(_hwnd, enable: true);
                _windowBackdrop.SetTransparent();
                _backdropElement.Visibility = Visibility.Visible;
                _backdropElement.CornerRadius = new CornerRadius(WindowedCornerRadiusDip);
                _backdropElement.Margin = new Thickness(0);
                _backdropElement.Opacity = 1.0;
            }
        }

        if (isFullscreen)
        {
            _windowBackdrop.SetMaterial(style, isDark, materialOpacity);
        }
        else
        {
            _windowBackdrop.SetTransparent();
            _elementBackdrop.SetMaterial(style, isDark, materialOpacity);
        }
    }

    public static bool ResolveIsDark(FrameworkElement? root, AppThemePreference pref)
    {
        if (pref == AppThemePreference.Dark) return true;
        if (pref == AppThemePreference.Light) return false;
        if (root is not null && root.ActualTheme != ElementTheme.Default)
        {
            return root.ActualTheme == ElementTheme.Dark;
        }
        try
        {
            using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", writable: false);
            if (key?.GetValue("AppsUseLightTheme") is int v)
            {
                return v == 0;
            }
        }
        catch { }
        return true;
    }

    private void EnsureWindowsSystemDispatcherQueueController()
    {
        if (Windows.System.DispatcherQueue.GetForCurrentThread() is not null) return;
        if (_dispatcherQueueController != nint.Zero) return;

        var options = new Win32Interop.DispatcherQueueOptions
        {
            dwSize = Marshal.SizeOf<Win32Interop.DispatcherQueueOptions>(),
            threadType = 2,
            apartmentType = 2
        };
        _ = Win32Interop.CreateDispatcherQueueController(options, out _dispatcherQueueController);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _elementBackdrop.Shutdown();
        _windowBackdrop.Shutdown();
    }
}
