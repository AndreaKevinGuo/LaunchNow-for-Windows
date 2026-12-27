using System;
using System.IO;
using System.Runtime.InteropServices;

namespace LaunchNow.Native;

/// <summary>
/// Zero-dependency native Win32 System Tray icon using Shell_NotifyIconW + hidden message window.
/// Automatically restores the tray icon if explorer.exe restarts (TaskbarCreated).
/// </summary>
public sealed class SystemTrayService : IDisposable
{
    public const string TrayHostClassName = "LaunchNow_Windows_TrayHost_v1";

    private const uint TrayIconId = 1;
    private const uint MenuOpen = 1001;
    private const uint MenuModeFullscreen = 1002;
    private const uint MenuModeWindowed = 1003;
    private const uint MenuRefresh = 1004;
    private const uint MenuSettings = 1005;
    private const uint MenuQuit = 1006;

    private readonly Win32Interop.WNDPROC _wndProcDelegate;
    private readonly uint _taskbarCreatedMsg;
    private readonly uint _toggleMessageId;

    private nint _hwnd;
    private nint _hIcon;
    private bool _iconAdded;
    private bool _shouldBeVisible = true;
    private string _tooltip = "LaunchNow";
    private bool _disposed;

    public Func<bool> GetIsFullscreen { get; set; } = () => false;
    public Func<string, string> Localize { get; set; } = key => key;

    public event Action? LeftButtonDown;
    public event Action? LeftButtonUp;
    public event Action<long>? ExternalToggleRequested;
    public event Action? ToggleRequested;
    public event Action<bool>? ModeChangeRequested;
    public event Action? RefreshRequested;
    public event Action? SettingsRequested;
    public event Action? QuitRequested;

    public SystemTrayService()
    {
        _wndProcDelegate = WndProc;
        _taskbarCreatedMsg = Win32Interop.RegisterWindowMessageW("TaskbarCreated");
        _toggleMessageId = Win32Interop.RegisterWindowMessageW(Program.ToggleWindowMessageName);
    }

    public void Initialize(string tooltip = "LaunchNow", bool initiallyVisible = true)
    {
        if (_hwnd != nint.Zero) return;
        _tooltip = tooltip;
        _shouldBeVisible = initiallyVisible;

        var hInstance = Win32Interop.GetModuleHandleW(null);
        var wndClass = new Win32Interop.WNDCLASSEXW
        {
            cbSize = (uint)Marshal.SizeOf<Win32Interop.WNDCLASSEXW>(),
            lpfnWndProc = Marshal.GetFunctionPointerForDelegate(_wndProcDelegate),
            hInstance = hInstance,
            lpszClassName = TrayHostClassName
        };

        Win32Interop.RegisterClassExW(ref wndClass);

        _hwnd = Win32Interop.CreateWindowExW(
            0, TrayHostClassName, "LaunchNowTrayHost", 0,
            0, 0, 0, 0,
            nint.Zero, nint.Zero, hInstance, nint.Zero);

        if (_hwnd != nint.Zero && _toggleMessageId != 0)
        {
            Win32Interop.ChangeWindowMessageFilterEx(_hwnd, _toggleMessageId, Win32Interop.MSGFLT_ALLOW, nint.Zero);
        }

        string iconPath = Path.Combine(AppContext.BaseDirectory, "Assets", "LaunchNow.ico");
        if (File.Exists(iconPath))
        {
            _hIcon = Win32Interop.LoadImageW(
                nint.Zero,
                iconPath,
                Win32Interop.IMAGE_ICON,
                32,
                32,
                Win32Interop.LR_LOADFROMFILE);
        }

        if (_shouldBeVisible)
        {
            AddTrayIcon(_tooltip);
        }
    }

    public void SetVisible(bool visible)
    {
        _shouldBeVisible = visible;
        if (_hwnd == nint.Zero || _disposed) return;

        if (visible && !_iconAdded)
        {
            AddTrayIcon(_tooltip);
        }
        else if (!visible && _iconAdded)
        {
            RemoveTrayIcon();
        }
    }

    private void RemoveTrayIcon()
    {
        if (!_iconAdded || _hwnd == nint.Zero) return;
        var data = new Win32Interop.NOTIFYICONDATAW
        {
            cbSize = (uint)Marshal.SizeOf<Win32Interop.NOTIFYICONDATAW>(),
            hWnd = _hwnd,
            uID = TrayIconId,
            szTip = string.Empty,
            szInfo = string.Empty,
            szInfoTitle = string.Empty
        };
        Win32Interop.Shell_NotifyIconW(Win32Interop.NIM_DELETE, ref data);
        _iconAdded = false;
    }

    private void AddTrayIcon(string tooltip)
    {
        if (_hwnd == nint.Zero) return;

        var data = new Win32Interop.NOTIFYICONDATAW
        {
            cbSize = (uint)Marshal.SizeOf<Win32Interop.NOTIFYICONDATAW>(),
            hWnd = _hwnd,
            uID = TrayIconId,
            uFlags = Win32Interop.NIF_MESSAGE | Win32Interop.NIF_ICON | Win32Interop.NIF_TIP,
            uCallbackMessage = Win32Interop.WM_TRAYICON,
            hIcon = _hIcon,
            szTip = tooltip,
            szInfo = string.Empty,
            szInfoTitle = string.Empty
        };

        _iconAdded = Win32Interop.Shell_NotifyIconW(Win32Interop.NIM_ADD, ref data);
    }

    private void ShowContextMenu()
    {
        nint hMenu = Win32Interop.CreatePopupMenu();
        if (hMenu == nint.Zero) return;

        try
        {
            bool isFullscreen = GetIsFullscreen();

            Win32Interop.AppendMenuW(hMenu, Win32Interop.MF_STRING, MenuOpen, Localize("TrayOpen"));
            Win32Interop.SetMenuDefaultItem(hMenu, MenuOpen, 0);
            Win32Interop.AppendMenuW(hMenu, Win32Interop.MF_SEPARATOR, 0, null);
            Win32Interop.AppendMenuW(
                hMenu,
                Win32Interop.MF_STRING | (isFullscreen ? Win32Interop.MF_CHECKED : Win32Interop.MF_UNCHECKED),
                MenuModeFullscreen,
                Localize("TrayClassicFullscreen"));
            Win32Interop.AppendMenuW(
                hMenu,
                Win32Interop.MF_STRING | (!isFullscreen ? Win32Interop.MF_CHECKED : Win32Interop.MF_UNCHECKED),
                MenuModeWindowed,
                Localize("TrayModernWindowed"));
            Win32Interop.AppendMenuW(hMenu, Win32Interop.MF_SEPARATOR, 0, null);
            Win32Interop.AppendMenuW(hMenu, Win32Interop.MF_STRING, MenuRefresh, Localize("Refresh"));
            Win32Interop.AppendMenuW(hMenu, Win32Interop.MF_STRING, MenuSettings, Localize("Settings"));
            Win32Interop.AppendMenuW(hMenu, Win32Interop.MF_SEPARATOR, 0, null);
            Win32Interop.AppendMenuW(hMenu, Win32Interop.MF_STRING, MenuQuit, Localize("Quit"));

            Win32Interop.GetCursorPos(out var pt);
            // Required by Win32 TrackPopupMenu so menu dismisses cleanly on outside click
            Win32Interop.SetForegroundWindow(_hwnd);

            uint cmd = Win32Interop.TrackPopupMenuEx(
                hMenu,
                Win32Interop.TPM_RIGHTBUTTON | Win32Interop.TPM_RETURNCMD | Win32Interop.TPM_NONOTIFY,
                pt.X,
                pt.Y,
                _hwnd,
                nint.Zero);

            Win32Interop.PostMessageW(_hwnd, 0, 0, 0);

            switch (cmd)
            {
                case MenuOpen:
                    ToggleRequested?.Invoke();
                    break;
                case MenuModeFullscreen:
                    ModeChangeRequested?.Invoke(true);
                    break;
                case MenuModeWindowed:
                    ModeChangeRequested?.Invoke(false);
                    break;
                case MenuRefresh:
                    RefreshRequested?.Invoke();
                    break;
                case MenuSettings:
                    SettingsRequested?.Invoke();
                    break;
                case MenuQuit:
                    QuitRequested?.Invoke();
                    break;
            }
        }
        finally
        {
            Win32Interop.DestroyMenu(hMenu);
        }
    }

    private nint WndProc(nint hWnd, uint uMsg, nuint wParam, nint lParam)
    {
        if (_toggleMessageId != 0 && uMsg == _toggleMessageId)
        {
            long spawnTick64 = wParam == new nuint(1) ? lParam.ToInt64() : 0L;
            ExternalToggleRequested?.Invoke(spawnTick64);
            return nint.Zero;
        }

        if (uMsg == Win32Interop.WM_TRAYICON)
        {
            uint mouseMsg = (uint)(lParam.ToInt64() & 0xFFFF);
            if (mouseMsg == Win32Interop.WM_LBUTTONDOWN || mouseMsg == Win32Interop.WM_LBUTTONDBLCLK)
            {
                LeftButtonDown?.Invoke();
                return nint.Zero;
            }
            if (mouseMsg == Win32Interop.WM_LBUTTONUP)
            {
                LeftButtonUp?.Invoke();
                return nint.Zero;
            }
            if (mouseMsg == Win32Interop.WM_RBUTTONUP || mouseMsg == Win32Interop.WM_CONTEXTMENU)
            {
                ShowContextMenu();
                return nint.Zero;
            }
        }
        else if (_taskbarCreatedMsg != 0 && uMsg == _taskbarCreatedMsg)
        {
            if (_shouldBeVisible)
            {
                AddTrayIcon(_tooltip);
            }
            return nint.Zero;
        }

        return Win32Interop.DefWindowProcW(hWnd, uMsg, wParam, lParam);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        if (_iconAdded && _hwnd != nint.Zero)
        {
            var data = new Win32Interop.NOTIFYICONDATAW
            {
                cbSize = (uint)Marshal.SizeOf<Win32Interop.NOTIFYICONDATAW>(),
                hWnd = _hwnd,
                uID = TrayIconId,
                szTip = string.Empty,
                szInfo = string.Empty,
                szInfoTitle = string.Empty
            };
            Win32Interop.Shell_NotifyIconW(Win32Interop.NIM_DELETE, ref data);
            _iconAdded = false;
        }

        if (_hIcon != nint.Zero)
        {
            Win32Interop.DestroyIcon(_hIcon);
            _hIcon = nint.Zero;
        }

        if (_hwnd != nint.Zero)
        {
            Win32Interop.DestroyWindow(_hwnd);
            _hwnd = nint.Zero;
        }

        var hInstance = Win32Interop.GetModuleHandleW(null);
        Win32Interop.UnregisterClassW(TrayHostClassName, hInstance);
    }
}
