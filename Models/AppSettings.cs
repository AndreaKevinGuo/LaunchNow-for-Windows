using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;
using LaunchNow.Native;

namespace LaunchNow.Models;

[JsonConverter(typeof(JsonStringEnumConverter<BackdropStyle>))]
public enum BackdropStyle
{
    AcrylicThin,
    AcrylicBase,
    Mica,
    MicaAlt
}

[JsonConverter(typeof(JsonStringEnumConverter<AppThemePreference>))]
public enum AppThemePreference
{
    System,
    Dark,
    Light
}

[JsonConverter(typeof(JsonStringEnumConverter<AppLanguagePreference>))]
public enum AppLanguagePreference
{
    System,
    ZhHans,
    En
}

[JsonConverter(typeof(JsonStringEnumConverter<HotkeyPreset>))]
public enum HotkeyPreset
{
    AltSpace,
    CtrlSpace,
    CtrlAltL,
    WinShiftL,
    F4,
    Disabled
}

/// <summary>
/// Custom user-recorded global hotkey (Win32 RegisterHotKey modifiers + virtual-key code).
/// </summary>
public sealed class HotKeyShortcut : IEquatable<HotKeyShortcut>
{
    public uint Modifiers { get; set; } // Bitmask of Win32 MOD_ALT | MOD_CONTROL | MOD_SHIFT | MOD_WIN
    public uint VirtualKey { get; set; }

    [JsonIgnore]
    public bool IsValid => VirtualKey != 0 && (Modifiers != 0 || IsFunctionKey(VirtualKey));

    [JsonIgnore]
    public string DisplayString
    {
        get
        {
            if (VirtualKey == 0) return string.Empty;
            var parts = new List<string>(5);
            if ((Modifiers & Win32Interop.MOD_CONTROL) != 0) parts.Add("Ctrl");
            if ((Modifiers & Win32Interop.MOD_ALT) != 0) parts.Add("Alt");
            if ((Modifiers & Win32Interop.MOD_SHIFT) != 0) parts.Add("Shift");
            if ((Modifiers & Win32Interop.MOD_WIN) != 0) parts.Add("Win");
            parts.Add(FormatVirtualKey(VirtualKey));
            return string.Join(" + ", parts);
        }
    }

    public static bool IsFunctionKey(uint vk) => vk is >= 0x70 and <= 0x87; // F1..F24

    public static bool IsModifierVirtualKey(uint vk) =>
        vk is 0x10 or 0x11 or 0x12 or 0xA0 or 0xA1 or 0xA2 or 0xA3 or 0xA4 or 0xA5 or 0x5B or 0x5C;

    public static HotKeyShortcut? FromLegacyPreset(HotkeyPreset preset) => preset switch
    {
        HotkeyPreset.AltSpace => new HotKeyShortcut { Modifiers = Win32Interop.MOD_ALT, VirtualKey = Win32Interop.VK_SPACE },
        HotkeyPreset.CtrlSpace => new HotKeyShortcut { Modifiers = Win32Interop.MOD_CONTROL, VirtualKey = Win32Interop.VK_SPACE },
        HotkeyPreset.CtrlAltL => new HotKeyShortcut { Modifiers = Win32Interop.MOD_CONTROL | Win32Interop.MOD_ALT, VirtualKey = Win32Interop.VK_L },
        HotkeyPreset.WinShiftL => new HotKeyShortcut { Modifiers = Win32Interop.MOD_WIN | Win32Interop.MOD_SHIFT, VirtualKey = Win32Interop.VK_L },
        HotkeyPreset.F4 => new HotKeyShortcut { Modifiers = 0, VirtualKey = Win32Interop.VK_F4 },
        _ => null
    };

    public static string FormatVirtualKey(uint vk) => vk switch
    {
        0x20 => "Space",
        0x09 => "Tab",
        0x0D => "Enter",
        0x1B => "Esc",
        0x08 => "Backspace",
        0x2E => "Delete",
        0x2D => "Insert",
        0x24 => "Home",
        0x23 => "End",
        0x21 => "PageUp",
        0x22 => "PageDown",
        0x25 => "Left",
        0x26 => "Up",
        0x27 => "Right",
        0x28 => "Down",
        0xC0 => "`",
        0xBD => "-",
        0xBB => "=",
        0xDB => "[",
        0xDD => "]",
        0xDC => "\\",
        0xBA => ";",
        0xDE => "'",
        0xBC => ",",
        0xBE => ".",
        0xBF => "/",
        >= 0x70 and <= 0x87 => $"F{vk - 0x6F}",
        >= 0x30 and <= 0x39 => ((char)vk).ToString(),
        >= 0x41 and <= 0x5A => ((char)vk).ToString(),
        >= 0x60 and <= 0x69 => $"Num{vk - 0x60}",
        _ => $"Key(0x{vk:X2})"
    };

    public HotKeyShortcut Clone() => new() { Modifiers = Modifiers, VirtualKey = VirtualKey };

    public bool Equals(HotKeyShortcut? other) =>
        other is not null && Modifiers == other.Modifiers && VirtualKey == other.VirtualKey;

    public override bool Equals(object? obj) => Equals(obj as HotKeyShortcut);
    public override int GetHashCode() => HashCode.Combine(Modifiers, VirtualKey);
}

public sealed class AppSettings
{
    public bool IsFullscreenMode { get; set; } = false;
    public bool ShowAppNameBelowIcon { get; set; } = true;
    public BackdropStyle BackdropStyle { get; set; } = BackdropStyle.AcrylicThin;
    public AppThemePreference Theme { get; set; } = AppThemePreference.System;
    public AppLanguagePreference Language { get; set; } = AppLanguagePreference.System;
    public double MaterialOpacity { get; set; } = 0.72;
    public double IconScale { get; set; } = 0.85;
    public double ScrollSensitivity { get; set; } = 0.50;

    // Legacy preset field kept for v1.0 settings.json backward compatibility
    public HotkeyPreset Hotkey { get; set; } = HotkeyPreset.AltSpace;

    // v2.0 custom recorded hotkey (null = disabled when HasConfiguredCustomHotkey is true)
    public HotKeyShortcut? CustomHotkey { get; set; }
    public bool HasConfiguredCustomHotkey { get; set; } = false;

    public bool LaunchAtStartup { get; set; } = false;
    public bool StartInBackground { get; set; } = false;
    public bool ShowTrayIcon { get; set; } = true;
    public bool FilterSystemNoise { get; set; } = true;
    public bool HasSeenWelcome { get; set; } = false;

    // Remembered modern windowed mode size (DIPs)
    public double SavedWindowWidth { get; set; } = 0;
    public double SavedWindowHeight { get; set; } = 0;

    // Scanned directories
    public List<string> DefaultScanFolders { get; set; } = [];
    public List<string> CustomScanFolders { get; set; } = [];
    public bool HasMigratedAppsFolderDefault { get; set; } = false;

    // Hidden app IDs (normalized lowercase shortcut paths)
    public List<string> HiddenAppIds { get; set; } = [];

    public HotKeyShortcut? ResolveEffectiveHotkey()
    {
        if (HasConfiguredCustomHotkey) return CustomHotkey;
        return CustomHotkey ?? HotKeyShortcut.FromLegacyPreset(Hotkey);
    }

    public AppSettings Clone()
    {
        return new AppSettings
        {
            IsFullscreenMode = IsFullscreenMode,
            ShowAppNameBelowIcon = ShowAppNameBelowIcon,
            BackdropStyle = BackdropStyle,
            Theme = Theme,
            Language = Language,
            MaterialOpacity = MaterialOpacity,
            IconScale = IconScale,
            ScrollSensitivity = ScrollSensitivity,
            Hotkey = Hotkey,
            CustomHotkey = CustomHotkey?.Clone(),
            HasConfiguredCustomHotkey = HasConfiguredCustomHotkey,
            LaunchAtStartup = LaunchAtStartup,
            StartInBackground = StartInBackground,
            ShowTrayIcon = ShowTrayIcon,
            FilterSystemNoise = FilterSystemNoise,
            HasSeenWelcome = HasSeenWelcome,
            SavedWindowWidth = SavedWindowWidth,
            SavedWindowHeight = SavedWindowHeight,
            DefaultScanFolders = [.. DefaultScanFolders],
            CustomScanFolders = [.. CustomScanFolders],
            HasMigratedAppsFolderDefault = HasMigratedAppsFolderDefault,
            HiddenAppIds = [.. HiddenAppIds]
        };
    }
}
