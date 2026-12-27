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
/// Makes the outer Win32 HWND backdrop alpha-transparent in Modern Windowed Mode so an inner
/// SystemBackdropElement can paint GPU anti-aliased 28 DIP rounded corners with zero square bleed.
/// </summary>
public sealed class TransparentWindowBackdrop : SystemBackdrop
{
    private Windows.UI.Composition.Compositor? _sysCompositor;
    private Windows.UI.Composition.CompositionColorBrush? _transparentBrush;

    protected override void OnTargetConnected(ICompositionSupportsSystemBackdrop connectedTarget, XamlRoot xamlRoot)
    {
        base.OnTargetConnected(connectedTarget, xamlRoot);
        _sysCompositor ??= new Windows.UI.Composition.Compositor();
        _transparentBrush ??= _sysCompositor.CreateColorBrush(Color.FromArgb(0, 0, 0, 0));
        connectedTarget.SystemBackdrop = _transparentBrush;
    }

    protected override void OnTargetDisconnected(ICompositionSupportsSystemBackdrop disconnectedTarget)
    {
        disconnectedTarget.SystemBackdrop = null;
        base.OnTargetDisconnected(disconnectedTarget);
        _transparentBrush?.Dispose();
        _transparentBrush = null;
    }

    protected override void OnDefaultSystemBackdropConfigurationChanged(ICompositionSupportsSystemBackdrop target, XamlRoot xamlRoot)
    {
        // Intentional no-op: transparent window backdrop needs no configuration updates and
        // avoids ArgumentException when Windows triggers a theme/lock change during disconnect.
    }
}

/// <summary>
/// Configurable DesktopAcrylic / Mica SystemBackdrop supporting live MaterialOpacity & Dark/Light adaptation.
/// Used directly on Window in Classic Fullscreen (zero white edge!) and on SystemBackdropElement in Windowed Mode (28px corners!).
/// </summary>
public sealed class ConfigurableSystemBackdrop : SystemBackdrop
{
    private ICompositionSupportsSystemBackdrop? _connectedTarget;
    private DesktopAcrylicController? _acrylicController;
    private MicaController? _micaController;
    private SystemBackdropConfiguration? _configuration;

    private BackdropStyle _style = BackdropStyle.AcrylicThin;
    private bool _isDark = true;
    private double _materialOpacity = 0.72;

    public void Update(BackdropStyle style, bool isDark, double materialOpacity)
    {
        _style = style;
        _isDark = isDark;
        _materialOpacity = Math.Clamp(materialOpacity, 0.1, 1.0);
        ApplyToTarget();
    }

    protected override void OnTargetConnected(ICompositionSupportsSystemBackdrop connectedTarget, XamlRoot xamlRoot)
    {
        base.OnTargetConnected(connectedTarget, xamlRoot);
        _connectedTarget = connectedTarget;
        _configuration = GetDefaultSystemBackdropConfiguration(connectedTarget, xamlRoot);
        _configuration.IsInputActive = true;
        ApplyToTarget();
    }

    protected override void OnTargetDisconnected(ICompositionSupportsSystemBackdrop disconnectedTarget)
    {
        DisposeControllers();
        _connectedTarget = null;
        _configuration = null;
        base.OnTargetDisconnected(disconnectedTarget);

        // Windows App SDK 2.x ContentExternalBackdropLink MUST be closed on the owning UI thread;
        // if its CsWinRT wrapper is instead finalized later on the GC finalizer thread, dcompi.dll
        // returns RPC_E_WRONG_THREAD (0x8001010E) and Microsoft.UI.Input.dll fail-fasts the process.
        var dq = Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread();
        if (disconnectedTarget is IDisposable disposableLink && dq is not null)
        {
            dq.TryEnqueue(() =>
            {
                if (!ReferenceEquals(_connectedTarget, disconnectedTarget))
                {
                    try { disposableLink.Dispose(); } catch { }
                }
            });
        }
    }

    protected override void OnDefaultSystemBackdropConfigurationChanged(ICompositionSupportsSystemBackdrop target, XamlRoot xamlRoot)
    {
        if (_connectedTarget is null || _configuration is null) return;
        try
        {
            _configuration.IsInputActive = true;
            _configuration.Theme = _isDark ? SystemBackdropTheme.Dark : SystemBackdropTheme.Light;
        }
        catch { }
    }

    private void ApplyToTarget()
    {
        if (_connectedTarget is null) return;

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
}

/// <summary>
/// Dual-mode backdrop coordinator:
/// - Classic Fullscreen: attaches ConfigurableSystemBackdrop DIRECTLY to Window (zero white edge, 100% edge-to-edge!).
/// - Modern Windowed: TransparentWindowBackdrop on Window + 28 DIP GPU rounded SystemBackdropElement.
/// </summary>
public sealed class WindowBackdropHelper : IDisposable
{
    public const float WindowedCornerRadiusDip = 30f;

    private readonly Window _window;
    private readonly nint _hwnd;
    private readonly SystemBackdropElement _backdropElement;
    private readonly ConfigurableSystemBackdrop _fullscreenWindowBackdrop;
    private readonly ConfigurableSystemBackdrop _windowedElementBackdrop;
    private readonly TransparentWindowBackdrop _transparentWindowBackdrop;
    private object? _dispatcherQueueController;
    private bool? _activeIsFullscreen;
    private bool _disposed;

    public WindowBackdropHelper(Window window, nint hwnd, SystemBackdropElement backdropElement)
    {
        _window = window;
        _hwnd = hwnd;
        _backdropElement = backdropElement;

        EnsureWindowsSystemDispatcherQueueController();
        Win32Interop.ExtendFrameIntoEntireClientArea(_hwnd);

        _fullscreenWindowBackdrop = new ConfigurableSystemBackdrop();
        _windowedElementBackdrop = new ConfigurableSystemBackdrop();
        _transparentWindowBackdrop = new TransparentWindowBackdrop();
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

        if (_activeIsFullscreen != isFullscreen)
        {
            _activeIsFullscreen = isFullscreen;
            if (isFullscreen)
            {
                // Fullscreen: direct Window backdrop eliminates any possibility of white edges!
                Win32Interop.EnableTrueWindowTransparency(_hwnd, enable: false);
                Win32Interop.ExtendFrameIntoEntireClientArea(_hwnd);
                _backdropElement.SystemBackdrop = null;
                _backdropElement.Visibility = Visibility.Collapsed;
                _window.SystemBackdrop = _fullscreenWindowBackdrop;
            }
            else
            {
                // Modern Windowed: true DWM alpha-0 transparent HWND + 28 DIP GPU anti-aliased SystemBackdropElement!
                Win32Interop.SetRoundedRegion(_hwnd, 0, 0, 0);
                Win32Interop.EnableTrueWindowTransparency(_hwnd, enable: true);
                _window.SystemBackdrop = _transparentWindowBackdrop;
                _backdropElement.Visibility = Visibility.Visible;
                _backdropElement.CornerRadius = new CornerRadius(WindowedCornerRadiusDip);
                _backdropElement.Margin = new Thickness(0);
                _backdropElement.SystemBackdrop = _windowedElementBackdrop;
            }
        }

        if (isFullscreen)
        {
            _fullscreenWindowBackdrop.Update(style, isDark, materialOpacity);
        }
        else
        {
            _windowedElementBackdrop.Update(style, isDark, materialOpacity);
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
        if (_dispatcherQueueController is not null) return;

        var options = new Win32Interop.DispatcherQueueOptions
        {
            dwSize = Marshal.SizeOf<Win32Interop.DispatcherQueueOptions>(),
            threadType = 2,
            apartmentType = 2
        };
        _ = Win32Interop.CreateDispatcherQueueController(options, ref _dispatcherQueueController);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _backdropElement.SystemBackdrop = null;
        _window.SystemBackdrop = null;
    }
}
