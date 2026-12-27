using System;
using System.Diagnostics;
using LaunchNow.Helpers;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.System;

namespace LaunchNow.Views;

/// <summary>
/// Minimalist v2.0.0 About / Welcome card matching macOS LaunchNow v2.0.0's WelcomeView.swift.
/// </summary>
public sealed partial class WelcomeOverlay : UserControl
{
    private const string WebsiteUrl = "https://andreakevinguo.github.io";
    private bool _isAnimatingOut;
    private bool _shadowAttached;

    public event Action? Closing;
    public event Action? Closed;

    public bool IsOpen => Visibility == Visibility.Visible && !_isAnimatingOut;

    public WelcomeOverlay()
    {
        InitializeComponent();
        Loaded += (_, _) => EnsureIconShadow();
    }

    private void EnsureIconShadow()
    {
        if (_shadowAttached) return;
        _shadowAttached = true;
        bool isDark = ActualTheme == ElementTheme.Dark;
        CompositionAnimator.AttachImageAlphaShadow(
            IconShadowHost,
            BrandIconImage,
            blurRadius: 16f,
            offsetY: 5f,
            opacity: isDark ? 0.34f : 0.20f);
    }

    public void Open()
    {
        _isAnimatingOut = false;
        Visibility = Visibility.Visible;
        IsHitTestVisible = true;
        DispatcherQueue.TryEnqueue(() =>
        {
            EnsureIconShadow();
            CompositionAnimator.AnimateOverlayEnter(Scrim, WelcomeCard, startScale: 0.92f, durationMs: 220);
        });
    }

    public void Close(bool animate = true)
    {
        if (Visibility != Visibility.Visible || _isAnimatingOut) return;
        IsHitTestVisible = false;
        Closing?.Invoke();

        if (!animate)
        {
            Visibility = Visibility.Collapsed;
            Closed?.Invoke();
            return;
        }

        _isAnimatingOut = true;
        CompositionAnimator.AnimateOverlayExit(Scrim, WelcomeCard, () =>
        {
            _isAnimatingOut = false;
            Visibility = Visibility.Collapsed;
            Closed?.Invoke();
        }, endScale: 0.94f, durationMs: 165);
    }

    public bool HandleKeyDown(VirtualKey key)
    {
        if (!IsOpen) return false;
        if (key is VirtualKey.Escape or VirtualKey.Enter)
        {
            Close(animate: true);
            return true;
        }
        return false;
    }

    private void Scrim_PointerPressed(object sender, PointerRoutedEventArgs e)
    {
        e.Handled = true;
        Close(animate: true);
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e) => Close(animate: true);

    private void WebsiteLink_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Process.Start(new ProcessStartInfo { FileName = WebsiteUrl, UseShellExecute = true });
        }
        catch { }
    }
}
