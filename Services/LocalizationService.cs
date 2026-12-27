using System;
using System.Collections.Generic;
using System.Globalization;
using LaunchNow.Models;

namespace LaunchNow.Services;

public sealed class LocalizationService
{
    public static LocalizationService Instance { get; } = new();

    private bool _isChinese;

    public event Action? LanguageChanged;

    public bool IsChinese => _isChinese;

    private LocalizationService()
    {
        SetLanguage(AppLanguagePreference.System, notify: false);
    }

    public void SetLanguage(AppLanguagePreference preference, bool notify = true)
    {
        bool targetChinese = preference switch
        {
            AppLanguagePreference.ZhHans => true,
            AppLanguagePreference.En => false,
            _ => CultureInfo.CurrentUICulture.Name.StartsWith("zh", StringComparison.OrdinalIgnoreCase)
        };

        bool changed = targetChinese != _isChinese;
        _isChinese = targetChinese;
        if (notify && changed)
        {
            LanguageChanged?.Invoke();
        }
    }

    public string Get(string key)
    {
        var table = _isChinese ? ZhHans : En;
        if (table.TryGetValue(key, out var value)) return value;
        if (En.TryGetValue(key, out var fallback)) return fallback;
        return key;
    }

    public string this[string key] => Get(key);

    private static readonly Dictionary<string, string> ZhHans = new()
    {
        // Top bar & Launchpad
        ["SearchPlaceholder"] = "搜索应用...",
        ["NoAppsFound"] = "未找到匹配的应用",
        ["NoAppsEmpty"] = "未扫描到应用快捷方式",
        ["LockModeActive"] = "锁定模式 (Alt) — 拖放到应用或文件夹上以归组",
        ["SwitchToFullscreen"] = "切换到经典全屏模式",
        ["SwitchToWindowed"] = "切换到现代窗口模式",
        ["Settings"] = "设置",
        ["SettingsTooltip"] = "打开设置",

        // Folder
        ["UntitledFolder"] = "未命名",
        ["FolderNamePlaceholder"] = "文件夹名称",
        ["DoubleClickRename"] = "双击重命名",
        ["RemoveFromFolder"] = "移出文件夹",
        ["EmptyFolder"] = "文件夹为空",

        // Context menus
        ["Open"] = "打开",
        ["RunAsAdmin"] = "以管理员身份运行",
        ["OpenFileLocation"] = "打开文件位置",
        ["MoveToFolder"] = "移动到文件夹",
        ["HideApp"] = "隐藏应用",
        ["OpenFolder"] = "打开文件夹",
        ["RenameFolder"] = "重命名",
        ["DisbandFolder"] = "解散文件夹",

        // Tray menu
        ["TrayOpen"] = "打开 LaunchNow",
        ["TrayClassicFullscreen"] = "经典全屏模式",
        ["TrayModernWindowed"] = "现代窗口模式",

        // Settings
        ["SettingsTitle"] = "设置",
        ["SectionAppearance"] = "外观与显示",
        ["ClassicFullscreen"] = "经典启动台模式（全屏）",
        ["ClassicFullscreenDesc"] = "开启为沉浸式全屏启动台，关闭为现代悬浮圆角窗口",
        ["ShowAppName"] = "显示应用名称",
        ["BackdropMaterial"] = "背景材质",
        ["MaterialAcrylicThin"] = "亚克力磨砂（通透）",
        ["MaterialAcrylicBase"] = "亚克力磨砂（柔和）",
        ["MaterialMica"] = "云母 Mica",
        ["MaterialMicaAlt"] = "云母 Mica Alt",
        ["Theme"] = "主题外观",
        ["ThemeSystem"] = "跟随系统",
        ["ThemeDark"] = "深色",
        ["ThemeLight"] = "浅色",
        ["MaterialOpacity"] = "材质不透明度",
        ["IconSize"] = "图标大小",
        ["ScrollSensitivity"] = "翻页滚动灵敏度",
        ["Low"] = "低",
        ["High"] = "高",
        ["Small"] = "小",
        ["Large"] = "大",
        ["DefaultSize"] = "恢复默认",

        ["SectionSystem"] = "触发与系统",
        ["GlobalHotkey"] = "全局快捷键",
        ["RecordShortcut"] = "录制快捷键",
        ["PressShortcut"] = "请按下快捷键…",
        ["ClearShortcut"] = "清除快捷键",
        ["HotkeyDisabled"] = "未设置",
        ["HotkeyFailed"] = "快捷键被其他程序占用",
        ["ShowTrayIcon"] = "在系统托盘显示图标",
        ["LaunchAtStartup"] = "登录时自动启动",
        ["LaunchAtStartupDesc"] = "登录 Windows 时自动启动 LaunchNow",
        ["StartInBackground"] = "启动时在后台静默运行",
        ["StartInBackgroundDesc"] = "启动后仅驻留后台，不立即弹出窗口",
        ["Language"] = "界面语言",
        ["LanguageSystem"] = "跟随系统",
        ["LanguageZh"] = "简体中文",
        ["LanguageEn"] = "English",

        ["SectionScanning"] = "扫描目录",
        ["ScanStoreApps"] = "扫描 Microsoft Store 与系统应用",
        ["ScanStoreAppsDesc"] = "包含计算器、商店、照片、画图、记事本、终端等 UWP / MSIX 应用（shell:AppsFolder）",
        ["ShellAppsFolderDisplay"] = "Microsoft Store 与系统应用 (shell:AppsFolder)",
        ["FilterNoise"] = "自动过滤卸载与帮助快捷方式",
        ["FilterNoiseDesc"] = "隐藏开始菜单中的卸载程序、帮助文档和网页链接",
        ["AddFolder"] = "添加目录",
        ["ResetToDefault"] = "恢复默认",
        ["NoFolders"] = "暂无扫描目录",

        ["SectionHiddenApps"] = "已隐藏的应用",
        ["AddHidden"] = "添加隐藏",
        ["ClearHidden"] = "全部恢复",
        ["NoHiddenApps"] = "暂无隐藏应用",
        ["SelectAppsToHide"] = "选择要隐藏的应用",
        ["Confirm"] = "确定",
        ["Cancel"] = "取消",

        ["SectionData"] = "布局数据与操作",
        ["ExportData"] = "导出布局备份",
        ["ImportData"] = "导入布局备份",
        ["ExportSuccess"] = "导出成功",
        ["ExportSuccessDesc"] = "布局与设置备份已保存至：",
        ["ExportFailed"] = "导出失败",
        ["ExportFailedDesc"] = "无法写入目标文件，请检查路径权限后重试。",
        ["ImportSuccess"] = "导入成功",
        ["ImportSuccessDesc"] = "已恢复所有应用布局、文件夹与设置。",
        ["ImportFailed"] = "导入失败",
        ["ImportFailedDesc"] = "所选备份文件格式无效或已损坏。",
        ["Refresh"] = "刷新",
        ["RefreshDoneTitle"] = "应用列表已刷新",
        ["RefreshDoneDesc"] = "共扫描到 {0} 个应用。",
        ["FoldersResetTitle"] = "已恢复默认扫描目录",
        ["FoldersResetDesc"] = "已恢复系统开始菜单与 Microsoft Store 应用扫描，共扫描到 {0} 个应用。",
        ["FolderAddedTitle"] = "已添加扫描目录",
        ["FolderAlreadyExistsTitle"] = "目录已存在",
        ["FolderAlreadyExistsDesc"] = "该文件夹已在扫描列表中。",
        ["HiddenClearedTitle"] = "已恢复全部隐藏应用",
        ["HiddenClearedDesc"] = "已将所有隐藏的应用重新显示在网格中。",
        ["LayoutResetDoneTitle"] = "布局已重置",
        ["LayoutResetDoneDesc"] = "已清空所有文件夹并按默认顺序重新排列应用。",
        ["HotkeyConflictTitle"] = "快捷键冲突",
        ["HotkeyConflictDesc"] = "该快捷键已被其他程序占用，请重新录制其他组合键。",
        ["OK"] = "确定",
        ["ShowWelcome"] = "关于",
        ["About"] = "关于",
        ["CheckUpdates"] = "检查更新",
        ["CheckingUpdates"] = "检查中…",
        ["FoundNewVersion"] = "发现新版本：",
        ["GoToGithub"] = "前往 GitHub 下载最新版本",
        ["AlreadyLatest"] = "已是最新版本：",
        ["Enjoy"] = "当前已是最新体验！",
        ["UpdateCheckFailed"] = "检查更新失败",
        ["UpdateCheckFailedDesc"] = "无法连接到 GitHub，请检查网络连接后重试。",
        ["OpenGitHub"] = "前往 GitHub",
        ["ResetLayout"] = "重置布局",
        ["ConfirmResetTitle"] = "确定重置所有布局？",
        ["ConfirmResetDesc"] = "将移除所有自定义文件夹并恢复默认排序，但不会删除电脑上的任何应用。",
        ["Reset"] = "重置",
        ["Quit"] = "退出 LaunchNow",

        // Welcome guide
        ["WelcomeTitle"] = "欢迎使用 LaunchNow",
        ["WelcomeSubtitle"] = "现代 Windows 原生启动台 · 极简美观 · 后台低占用",
        ["WelcomeTipToggleTitle"] = "随时秒开",
        ["WelcomeTipToggleDesc"] = "后台常驻系统托盘，按 Alt + Space、点击托盘图标或任务栏固定图标即可瞬时呼出。",
        ["WelcomeTipModeTitle"] = "双模式自由切换",
        ["WelcomeTipModeDesc"] = "支持经典全屏启动台与现代悬浮圆角窗口两种形态，点击右上角按钮或设置中一键切换。",
        ["WelcomeTipDragTitle"] = "拖拽排序与智能文件夹",
        ["WelcomeTipDragDesc"] = "拖动图标自由排布；将一个应用拖到另一应用或文件夹中央即可创建/归入文件夹；按住 Alt 键进入锁定模式防止图标移位。",
        ["WelcomeTipNavTitle"] = "流畅翻页与全键盘操作",
        ["WelcomeTipNavDesc"] = "支持鼠标滚轮、触控板横向滑动、Tab / Shift+Tab 翻页，以及方向键选应用、Enter 启动、Esc 收起。",
        ["StartNow"] = "开始使用"
    };

    private static readonly Dictionary<string, string> En = new()
    {
        // Top bar & Launchpad
        ["SearchPlaceholder"] = "Search apps...",
        ["NoAppsFound"] = "No matching apps found",
        ["NoAppsEmpty"] = "No application shortcuts found",
        ["LockModeActive"] = "Lock Mode (Alt) — Drop onto an app or folder to group",
        ["SwitchToFullscreen"] = "Switch to Classic Fullscreen",
        ["SwitchToWindowed"] = "Switch to Modern Windowed",
        ["Settings"] = "Settings",
        ["SettingsTooltip"] = "Open Settings",

        // Folder
        ["UntitledFolder"] = "Untitled",
        ["FolderNamePlaceholder"] = "Folder name",
        ["DoubleClickRename"] = "Double-click to rename",
        ["RemoveFromFolder"] = "Remove from Folder",
        ["EmptyFolder"] = "Empty folder",

        // Context menus
        ["Open"] = "Open",
        ["RunAsAdmin"] = "Run as Administrator",
        ["OpenFileLocation"] = "Open File Location",
        ["MoveToFolder"] = "Move to Folder",
        ["HideApp"] = "Hide App",
        ["OpenFolder"] = "Open Folder",
        ["RenameFolder"] = "Rename",
        ["DisbandFolder"] = "Disband Folder",

        // Tray menu
        ["TrayOpen"] = "Open LaunchNow",
        ["TrayClassicFullscreen"] = "Classic Fullscreen Mode",
        ["TrayModernWindowed"] = "Modern Windowed Mode",

        // Settings
        ["SettingsTitle"] = "Settings",
        ["SectionAppearance"] = "Appearance & Layout",
        ["ClassicFullscreen"] = "Classic Launchpad (Fullscreen)",
        ["ClassicFullscreenDesc"] = "Immersive fullscreen Launchpad or modern floating rounded window",
        ["ShowAppName"] = "Show app names",
        ["BackdropMaterial"] = "Backdrop material",
        ["MaterialAcrylicThin"] = "Acrylic Glass (Thin)",
        ["MaterialAcrylicBase"] = "Acrylic Glass (Base)",
        ["MaterialMica"] = "Mica",
        ["MaterialMicaAlt"] = "Mica Alt",
        ["Theme"] = "Theme",
        ["ThemeSystem"] = "Follow System",
        ["ThemeDark"] = "Dark",
        ["ThemeLight"] = "Light",
        ["MaterialOpacity"] = "Material opacity",
        ["IconSize"] = "Icon size",
        ["ScrollSensitivity"] = "Scroll sensitivity",
        ["Low"] = "Low",
        ["High"] = "High",
        ["Small"] = "Small",
        ["Large"] = "Large",
        ["DefaultSize"] = "Reset",

        ["SectionSystem"] = "Trigger & System",
        ["GlobalHotkey"] = "Global shortcut",
        ["RecordShortcut"] = "Record Shortcut",
        ["PressShortcut"] = "Press shortcut...",
        ["ClearShortcut"] = "Clear shortcut",
        ["HotkeyDisabled"] = "Not set",
        ["HotkeyFailed"] = "Shortcut is already in use by another app",
        ["ShowTrayIcon"] = "Show system tray icon",
        ["LaunchAtStartup"] = "Launch at login",
        ["LaunchAtStartupDesc"] = "Automatically start LaunchNow when you sign in to Windows",
        ["StartInBackground"] = "Start silently in background",
        ["StartInBackgroundDesc"] = "Stay hidden in the background on launch until toggled",
        ["Language"] = "Language",
        ["LanguageSystem"] = "Follow System",
        ["LanguageZh"] = "简体中文",
        ["LanguageEn"] = "English",

        ["SectionScanning"] = "Scanned Folders",
        ["ScanStoreApps"] = "Scan Microsoft Store & system apps",
        ["ScanStoreAppsDesc"] = "Include Calculator, Store, Photos, Paint, Notepad, Terminal & other UWP/MSIX apps (shell:AppsFolder)",
        ["ShellAppsFolderDisplay"] = "Microsoft Store & System Apps (shell:AppsFolder)",
        ["FilterNoise"] = "Filter uninstallers & help shortcuts",
        ["FilterNoiseDesc"] = "Automatically skip uninstallers, manuals, and web links in Start Menu",
        ["AddFolder"] = "Add Folder",
        ["ResetToDefault"] = "Reset Default",
        ["NoFolders"] = "No folders configured",

        ["SectionHiddenApps"] = "Hidden Apps",
        ["AddHidden"] = "Add",
        ["ClearHidden"] = "Restore All",
        ["NoHiddenApps"] = "No hidden apps",
        ["SelectAppsToHide"] = "Select apps to hide",
        ["Confirm"] = "Confirm",
        ["Cancel"] = "Cancel",

        ["SectionData"] = "Data & Actions",
        ["ExportData"] = "Export Backup",
        ["ImportData"] = "Import Backup",
        ["ExportSuccess"] = "Backup Exported",
        ["ExportSuccessDesc"] = "Your layout and settings backup was saved to:",
        ["ExportFailed"] = "Export Failed",
        ["ExportFailedDesc"] = "Could not write the backup file. Please check permissions and try again.",
        ["ImportSuccess"] = "Backup Imported",
        ["ImportSuccessDesc"] = "All app positions, folders, and settings have been restored.",
        ["ImportFailed"] = "Import Failed",
        ["ImportFailedDesc"] = "The selected backup file is invalid or corrupted.",
        ["Refresh"] = "Refresh",
        ["RefreshDoneTitle"] = "App List Refreshed",
        ["RefreshDoneDesc"] = "Found {0} applications across your scanned sources.",
        ["FoldersResetTitle"] = "Default Folders Restored",
        ["FoldersResetDesc"] = "Restored Start Menu and Microsoft Store scanning ({0} apps found).",
        ["FolderAddedTitle"] = "Scan Folder Added",
        ["FolderAlreadyExistsTitle"] = "Folder Already Added",
        ["FolderAlreadyExistsDesc"] = "This folder is already in your scan list.",
        ["HiddenClearedTitle"] = "Hidden Apps Restored",
        ["HiddenClearedDesc"] = "All previously hidden apps are now visible in the grid.",
        ["LayoutResetDoneTitle"] = "Layout Reset",
        ["LayoutResetDoneDesc"] = "All folders have been cleared and apps restored to default order.",
        ["HotkeyConflictTitle"] = "Shortcut Conflict",
        ["HotkeyConflictDesc"] = "That shortcut is already in use by another app. Please record a different combination.",
        ["OK"] = "OK",
        ["ShowWelcome"] = "About",
        ["About"] = "About",
        ["CheckUpdates"] = "Check for Updates",
        ["CheckingUpdates"] = "Checking...",
        ["FoundNewVersion"] = "New version available: ",
        ["GoToGithub"] = "Open GitHub to download the latest release",
        ["AlreadyLatest"] = "Already up to date: ",
        ["Enjoy"] = "You're running the latest version!",
        ["UpdateCheckFailed"] = "Update Check Failed",
        ["UpdateCheckFailedDesc"] = "Could not reach GitHub. Please check your internet connection and try again.",
        ["OpenGitHub"] = "Open GitHub",
        ["ResetLayout"] = "Reset Layout",
        ["ConfirmResetTitle"] = "Reset entire layout?",
        ["ConfirmResetDesc"] = "This removes all folders and resets app order to default. No applications will be uninstalled.",
        ["Reset"] = "Reset",
        ["Quit"] = "Quit LaunchNow",

        // Welcome guide
        ["WelcomeTitle"] = "Welcome to LaunchNow",
        ["WelcomeSubtitle"] = "Modern Windows-native Launchpad · Clean · Lightweight",
        ["WelcomeTipToggleTitle"] = "Instant Access Anywhere",
        ["WelcomeTipToggleDesc"] = "Runs quietly in the system tray. Press Alt + Space, click the tray icon, or click a pinned taskbar icon to toggle instantly.",
        ["WelcomeTipModeTitle"] = "Two Distinct Modes",
        ["WelcomeTipModeDesc"] = "Switch seamlessly between Classic Fullscreen Launchpad and Modern Floating Window from the top bar or Settings.",
        ["WelcomeTipDragTitle"] = "Drag, Folders & Lock Mode",
        ["WelcomeTipDragDesc"] = "Drag icons to arrange pages. Drop an app onto another app or folder to group them. Hold Alt while dragging to lock other icons in place.",
        ["WelcomeTipNavTitle"] = "Fluid Paging & Keyboard Navigation",
        ["WelcomeTipNavDesc"] = "Scroll wheel, touchpad swipe, or Tab / Shift+Tab flips pages. Use arrow keys to pick apps, Enter to launch, Esc to dismiss.",
        ["StartNow"] = "Get Started"
    };
}
