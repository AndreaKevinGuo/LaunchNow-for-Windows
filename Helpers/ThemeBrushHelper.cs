using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;

namespace LaunchNow.Helpers;

/// <summary>
/// Resolves ThemeDictionary brushes honoring per-window RequestedTheme overrides at runtime.
/// </summary>
public static class ThemeBrushHelper
{
    public static Brush GetBrush(FrameworkElement? scope, string key)
    {
        bool isDark = scope?.ActualTheme == ElementTheme.Dark;
        string themeKey = isDark ? "Dark" : "Light";

        if (Application.Current.Resources.ThemeDictionaries.TryGetValue(themeKey, out var dictObj) &&
            dictObj is ResourceDictionary dict &&
            dict.TryGetValue(key, out var val) &&
            val is Brush brush)
        {
            return brush;
        }

        if (Application.Current.Resources.TryGetValue(key, out var fallback) && fallback is Brush fb)
        {
            return fb;
        }

        return new SolidColorBrush(Microsoft.UI.Colors.Transparent);
    }
}
