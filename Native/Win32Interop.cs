using System;
using System.Runtime.InteropServices;

namespace LaunchNow.Native;

internal static class Win32Interop
{
    // Window messages
    public const uint WM_DESTROY = 0x0002;
    public const uint WM_ACTIVATE = 0x0006;
    public const uint WM_ERASEBKGND = 0x0014;
    public const uint WM_DISPLAYCHANGE = 0x007E;
    public const uint WM_DWMCOMPOSITIONCHANGED = 0x031E;
    public const uint WM_GETMINMAXINFO = 0x0024;
    public const uint WM_NCCALCSIZE = 0x0083;
    public const uint WM_NCHITTEST = 0x0084;
    public const uint WM_INPUT = 0x00FF;
    public const uint WM_COMMAND = 0x0111;
    public const uint WM_SYSCOMMAND = 0x0112;
    public const uint WM_MOUSEWHEEL = 0x020A;
    public const uint WM_MOUSEHWHEEL = 0x020E;
    public const uint WM_HOTKEY = 0x0312;
    public const uint WM_APP = 0x8000;
    public const uint WM_TRAYICON = WM_APP + 101;
    public const uint WM_LBUTTONDOWN = 0x0201;
    public const uint WM_LBUTTONUP = 0x0202;
    public const uint WM_LBUTTONDBLCLK = 0x0203;
    public const uint WM_RBUTTONUP = 0x0205;
    public const uint WM_CONTEXTMENU = 0x007B;

    public const int WA_INACTIVE = 0;

    // Ancestor & UIPI filter constants
    public const uint GA_ROOT = 2;
    public const uint GA_ROOTOWNER = 3;
    public const uint MSGFLT_ALLOW = 1;

    // WinEvent hook constants for instant cross-app foreground change detection
    public const uint EVENT_SYSTEM_FOREGROUND = 0x0003;
    public const uint WINEVENT_OUTOFCONTEXT = 0x0000;
    public const uint WINEVENT_SKIPOWNPROCESS = 0x0002;

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    public delegate void WINEVENTPROC(
        nint hWinEventHook,
        uint eventType,
        nint hwnd,
        int idObject,
        int idChild,
        uint dwEventThread,
        uint dwmsEventTime);

    // Hit-test results for borderless window edge resize
    public const int HTCLIENT = 1;
    public const int HTLEFT = 10;
    public const int HTRIGHT = 11;
    public const int HTTOP = 12;
    public const int HTTOPLEFT = 13;
    public const int HTTOPRIGHT = 14;
    public const int HTBOTTOM = 15;
    public const int HTBOTTOMLEFT = 16;
    public const int HTBOTTOMRIGHT = 17;

    // Window styles
    public const int GWL_STYLE = -16;
    public const int GWL_EXSTYLE = -20;
    public const nint WS_EX_TOOLWINDOW = 0x00000080;
    public const nint WS_EX_APPWINDOW = 0x00040000;
    public const nint WS_EX_TOPMOST = 0x00000008;
    public const nint WS_CAPTION = 0x00C00000;
    public const nint WS_BORDER = 0x00800000;
    public const nint WS_DLGFRAME = 0x00400000;
    public const nint WS_THICKFRAME = 0x00040000;
    public const nint WS_MINIMIZEBOX = 0x00020000;
    public const nint WS_MAXIMIZEBOX = 0x00010000;
    public const nint WS_SYSMENU = 0x00080000;

    // SetWindowPos flags
    public static readonly nint HWND_TOPMOST = new(-1);
    public static readonly nint HWND_NOTOPMOST = new(-2);
    public static readonly nint HWND_TOP = new(0);
    public static readonly nint HWND_BROADCAST = new(0xFFFF);

    public const uint SWP_NOSIZE = 0x0001;
    public const uint SWP_NOMOVE = 0x0002;
    public const uint SWP_NOZORDER = 0x0004;
    public const uint SWP_NOACTIVATE = 0x0010;
    public const uint SWP_FRAMECHANGED = 0x0020;
    public const uint SWP_SHOWWINDOW = 0x0040;
    public const uint SWP_HIDEWINDOW = 0x0080;

    // ShowWindow commands
    public const int SW_HIDE = 0;
    public const int SW_SHOW = 5;
    public const int SW_RESTORE = 9;

    // Monitor flags
    public const uint MONITOR_DEFAULTTONEAREST = 0x00000002;

    // DWM attributes
    public const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
    public const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
    public const int DWMWA_BORDER_COLOR = 34;
    public const uint DWMWA_COLOR_DEFAULT = 0xFFFFFFFF;
    public const uint DWMWA_COLOR_NONE = 0xFFFFFFFE;

    public const uint DWMWCP_DEFAULT = 0;
    public const uint DWMWCP_DONOTROUND = 1;
    public const uint DWMWCP_ROUND = 2;
    public const uint DWMWCP_ROUNDSMALL = 3;

    // Hotkey modifiers
    public const uint MOD_ALT = 0x0001;
    public const uint MOD_CONTROL = 0x0002;
    public const uint MOD_SHIFT = 0x0004;
    public const uint MOD_WIN = 0x0008;
    public const uint MOD_NOREPEAT = 0x4000;

    // Virtual key codes
    public const int VK_LBUTTON = 0x01;
    public const int VK_RBUTTON = 0x02;
    public const int VK_MENU = 0x12; // Alt
    public const uint VK_SPACE = 0x20;
    public const uint VK_L = 0x4C;
    public const uint VK_F4 = 0x73;

    // LoadImage
    public const uint IMAGE_ICON = 1;
    public const uint LR_LOADFROMFILE = 0x00000010;
    public const uint LR_DEFAULTSIZE = 0x00000040;

    // Menu flags
    public const uint MF_STRING = 0x00000000;
    public const uint MF_SEPARATOR = 0x00000800;
    public const uint MF_CHECKED = 0x00000008;
    public const uint MF_UNCHECKED = 0x00000000;
    public const uint TPM_RIGHTBUTTON = 0x0002;
    public const uint TPM_RETURNCMD = 0x0100;
    public const uint TPM_NONOTIFY = 0x0080;

    public const uint PM_NOREMOVE = 0x0000;

    [StructLayout(LayoutKind.Sequential)]
    public struct MSG
    {
        public nint hwnd;
        public uint message;
        public nuint wParam;
        public nint lParam;
        public uint time;
        public POINT pt;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct POINT
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct FILETIME
    {
        public uint dwLowDateTime;
        public uint dwHighDateTime;

        public long ToInt64() => ((long)dwHighDateTime << 32) | dwLowDateTime;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;

        public int Width => Right - Left;
        public int Height => Bottom - Top;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct MONITORINFO
    {
        public uint cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public uint dwFlags;
    }

    public const uint DWM_BB_ENABLE = 0x00000001;
    public const uint DWM_BB_BLURREGION = 0x00000002;

    [StructLayout(LayoutKind.Sequential)]
    public struct DWM_BLURBEHIND
    {
        public uint dwFlags;
        [MarshalAs(UnmanagedType.Bool)]
        public bool fEnable;
        public nint hRgnBlur;
        [MarshalAs(UnmanagedType.Bool)]
        public bool fTransitionOnMaximized;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct MARGINS
    {
        public int cxLeftWidth;
        public int cxRightWidth;
        public int cyTopHeight;
        public int cyBottomHeight;
    }

    // Raw Input & HID Precision Touchpad constants
    public const uint RID_INPUT = 0x10000003;
    public const uint RIDI_PREPARSEDDATA = 0x20000005;
    public const uint RIM_TYPEMOUSE = 0;
    public const uint RIM_TYPEHID = 2;
    public const ushort RI_MOUSE_WHEEL = 0x0400;
    public const ushort RI_MOUSE_HWHEEL = 0x0800;
    public const ushort HID_USAGE_PAGE_GENERIC = 0x01;
    public const ushort HID_USAGE_GENERIC_MOUSE = 0x02;
    public const ushort HID_USAGE_PAGE_DIGITIZER = 0x0D;
    public const ushort HID_USAGE_DIGITIZER_TOUCH_PAD = 0x05;
    public const ushort HID_USAGE_DIGITIZER_TIP_SWITCH = 0x42;
    public const ushort HID_USAGE_DIGITIZER_CONTACT_COUNT = 0x54;
    public const int HIDP_INPUT = 0;
    public const int HIDP_STATUS_SUCCESS = 0x00110000;

    [StructLayout(LayoutKind.Sequential)]
    public struct RAWINPUTDEVICE
    {
        public ushort usUsagePage;
        public ushort usUsage;
        public uint dwFlags;
        public nint hwndTarget;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct RAWINPUTHEADER
    {
        public uint dwType;
        public uint dwSize;
        public nint hDevice;
        public nuint wParam;
    }

    [StructLayout(LayoutKind.Explicit)]
    public struct RAWMOUSE
    {
        [FieldOffset(0)] public ushort usFlags;
        [FieldOffset(4)] public uint ulButtons;
        [FieldOffset(4)] public ushort usButtonFlags;
        [FieldOffset(6)] public ushort usButtonData;
        [FieldOffset(8)] public uint ulRawButtons;
        [FieldOffset(12)] public int lLastX;
        [FieldOffset(16)] public int lLastY;
        [FieldOffset(20)] public uint ulExtraInformation;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct HIDP_CAPS
    {
        public ushort Usage;
        public ushort UsagePage;
        public ushort InputReportByteLength;
        public ushort OutputReportByteLength;
        public ushort FeatureReportByteLength;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 17)]
        public ushort[] Reserved;
        public ushort NumberLinkCollectionNodes;
        public ushort NumberInputButtonCaps;
        public ushort NumberInputValueCaps;
        public ushort NumberInputDataIndices;
        public ushort NumberOutputButtonCaps;
        public ushort NumberOutputValueCaps;
        public ushort NumberOutputDataIndices;
        public ushort NumberFeatureButtonCaps;
        public ushort NumberFeatureValueCaps;
        public ushort NumberFeatureDataIndices;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct MINMAXINFO
    {
        public POINT ptReserved;
        public POINT ptMaxSize;
        public POINT ptMaxPosition;
        public POINT ptMinTrackSize;
        public POINT ptMaxTrackSize;
    }

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    public delegate nint SUBCLASSPROC(nint hWnd, uint uMsg, nuint wParam, nint lParam, nuint uIdSubclass, nuint dwRefData);

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    public delegate nint WNDPROC(nint hWnd, uint uMsg, nuint wParam, nint lParam);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    public struct WNDCLASSEXW
    {
        public uint cbSize;
        public uint style;
        public nint lpfnWndProc;
        public int cbClsExtra;
        public int cbWndExtra;
        public nint hInstance;
        public nint hIcon;
        public nint hCursor;
        public nint hbrBackground;
        [MarshalAs(UnmanagedType.LPWStr)]
        public string? lpszMenuName;
        [MarshalAs(UnmanagedType.LPWStr)]
        public string lpszClassName;
        public nint hIconSm;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    public struct NOTIFYICONDATAW
    {
        public uint cbSize;
        public nint hWnd;
        public uint uID;
        public uint uFlags;
        public uint uCallbackMessage;
        public nint hIcon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string szTip;
        public uint dwState;
        public uint dwStateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)]
        public string szInfo;
        public uint uTimeoutOrVersion;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)]
        public string szInfoTitle;
        public uint dwInfoFlags;
        public Guid guidItem;
        public nint hBalloonIcon;
    }

    public const uint NIF_MESSAGE = 0x00000001;
    public const uint NIF_ICON = 0x00000002;
    public const uint NIF_TIP = 0x00000004;
    public const uint NIM_ADD = 0x00000000;
    public const uint NIM_MODIFY = 0x00000001;
    public const uint NIM_DELETE = 0x00000002;

    // user32.dll
    [DllImport("user32.dll", SetLastError = true)]
    public static extern bool GetCursorPos(out POINT lpPoint);

    [DllImport("user32.dll")]
    public static extern nint MonitorFromPoint(POINT pt, uint dwFlags);

    [DllImport("user32.dll")]
    public static extern nint MonitorFromWindow(nint hwnd, uint dwFlags);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern bool GetMonitorInfoW(nint hMonitor, ref MONITORINFO lpmi);

    [DllImport("user32.dll")]
    public static extern uint GetDpiForWindow(nint hwnd);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern bool GetWindowRect(nint hWnd, out RECT lpRect);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern bool GetClientRect(nint hWnd, out RECT lpRect);

    [DllImport("user32.dll")]
    public static extern nint GetDC(nint hWnd);

    [DllImport("user32.dll")]
    public static extern int ReleaseDC(nint hWnd, nint hDC);

    [DllImport("user32.dll")]
    public static extern int FillRect(nint hDC, ref RECT lprc, nint hbr);

    [DllImport("gdi32.dll")]
    public static extern nint CreateSolidBrush(uint crColor);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern bool SetWindowPos(nint hWnd, nint hWndInsertAfter, int x, int y, int cx, int cy, uint uFlags);

    [DllImport("user32.dll")]
    public static extern bool ShowWindow(nint hWnd, int nCmdShow);

    [DllImport("user32.dll")]
    public static extern bool IsWindowVisible(nint hWnd);

    [DllImport("user32.dll")]
    public static extern bool SetForegroundWindow(nint hWnd);

    [DllImport("user32.dll")]
    public static extern nint GetForegroundWindow();

    [DllImport("user32.dll")]
    public static extern bool BringWindowToTop(nint hWnd);

    [DllImport("user32.dll")]
    public static extern uint GetWindowThreadProcessId(nint hWnd, out uint lpdwProcessId);

    [DllImport("user32.dll")]
    public static extern bool AttachThreadInput(uint idAttach, uint idAttachTo, bool fAttach);

    [DllImport("user32.dll")]
    public static extern bool AllowSetForegroundWindow(int dwProcessId);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW", SetLastError = true)]
    public static extern nint GetWindowLongPtr(nint hWnd, int nIndex);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW", SetLastError = true)]
    public static extern nint SetWindowLongPtr(nint hWnd, int nIndex, nint dwNewLong);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern bool RegisterHotKey(nint hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern bool UnregisterHotKey(nint hWnd, int id);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern uint RegisterWindowMessageW(string lpString);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern bool PostMessageW(nint hWnd, uint msg, nuint wParam, nint lParam);

    [DllImport("user32.dll")]
    public static extern bool PeekMessageW(out MSG lpMsg, nint hWnd, uint wMsgFilterMin, uint wMsgFilterMax, uint wRemoveMsg);

    [DllImport("user32.dll")]
    public static extern int GetMessageW(out MSG lpMsg, nint hWnd, uint wMsgFilterMin, uint wMsgFilterMax);

    [DllImport("user32.dll")]
    public static extern void PostQuitMessage(int nExitCode);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern nint FindWindowW(string? lpClassName, string? lpWindowName);

    [DllImport("user32.dll")]
    public static extern nint WindowFromPoint(POINT point);

    [DllImport("user32.dll")]
    public static extern nint GetAncestor(nint hwnd, uint gaFlags);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern int GetClassNameW(nint hWnd, [Out] char[] lpClassName, int nMaxCount);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern bool ChangeWindowMessageFilterEx(nint hWnd, uint msg, uint action, nint pChangeFilterStruct);

    [DllImport("user32.dll")]
    public static extern short GetAsyncKeyState(int vKey);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern ushort RegisterClassExW(ref WNDCLASSEXW lpwcx);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern bool UnregisterClassW(string lpClassName, nint hInstance);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern nint CreateWindowExW(
        uint dwExStyle, string lpClassName, string lpWindowName, uint dwStyle,
        int x, int y, int nWidth, int nHeight,
        nint hWndParent, nint hMenu, nint hInstance, nint lpParam);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern bool DestroyWindow(nint hWnd);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    public static extern nint DefWindowProcW(nint hWnd, uint uMsg, nuint wParam, nint lParam);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern nint LoadImageW(nint hInst, string lpszName, uint uType, int cxDesired, int cyDesired, uint fuLoad);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern bool DestroyIcon(nint hIcon);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern nint CreatePopupMenu();

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern bool AppendMenuW(nint hMenu, uint uFlags, nuint uIDNewItem, string? lpNewItem);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern bool SetMenuDefaultItem(nint hMenu, uint uItem, uint fByPos);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern uint TrackPopupMenuEx(nint hMenu, uint uFlags, int x, int y, nint hwnd, nint lptpm);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern bool DestroyMenu(nint hMenu);

    [DllImport("user32.dll")]
    public static extern nint SetWinEventHook(
        uint eventMin,
        uint eventMax,
        nint hmodWinEventProc,
        WINEVENTPROC lpfnWinEventProc,
        uint idProcess,
        uint idThread,
        uint dwFlags);

    [DllImport("user32.dll")]
    public static extern bool UnhookWinEvent(nint hWinEventHook);

    // Raw Input (user32.dll) & HID parser (hid.dll)
    [DllImport("user32.dll", SetLastError = true)]
    public static extern bool RegisterRawInputDevices(
        [In] RAWINPUTDEVICE[] pRawInputDevices,
        uint uiNumDevices,
        uint cbSize);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern uint GetRawInputData(
        nint hRawInput,
        uint uiCommand,
        nint pData,
        ref uint pcbSize,
        uint cbSizeHeader);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern uint GetRawInputDeviceInfoW(
        nint hDevice,
        uint uiCommand,
        nint pData,
        ref uint pcbSize);

    [DllImport("hid.dll")]
    public static extern int HidP_GetCaps(
        byte[] PreparsedData,
        out HIDP_CAPS Capabilities);

    [DllImport("hid.dll")]
    public static extern int HidP_GetUsages(
        int ReportType,
        ushort UsagePage,
        ushort LinkCollection,
        [Out] ushort[] UsageList,
        ref uint UsageLength,
        byte[] PreparsedData,
        nint Report,
        uint ReportLength);

    [DllImport("hid.dll")]
    public static extern int HidP_GetUsageValue(
        int ReportType,
        ushort UsagePage,
        ushort LinkCollection,
        ushort Usage,
        out uint UsageValue,
        byte[] PreparsedData,
        nint Report,
        uint ReportLength);

    // comctl32.dll
    [DllImport("comctl32.dll", SetLastError = true)]
    public static extern bool SetWindowSubclass(nint hWnd, SUBCLASSPROC pfnSubclass, nuint uIdSubclass, nuint dwRefData);

    [DllImport("comctl32.dll", SetLastError = true)]
    public static extern bool RemoveWindowSubclass(nint hWnd, SUBCLASSPROC pfnSubclass, nuint uIdSubclass);

    [DllImport("comctl32.dll")]
    public static extern nint DefSubclassProc(nint hWnd, uint uMsg, nuint wParam, nint lParam);

    // shell32.dll
    [DllImport("shell32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern bool Shell_NotifyIconW(uint dwMessage, ref NOTIFYICONDATAW lpData);

    // dwmapi.dll
    [DllImport("dwmapi.dll")]
    public static extern int DwmSetWindowAttribute(nint hwnd, int dwAttribute, ref uint pvAttribute, int cbAttribute);

    [DllImport("dwmapi.dll")]
    public static extern int DwmExtendFrameIntoClientArea(nint hwnd, ref MARGINS pMarInset);

    [DllImport("dwmapi.dll")]
    public static extern int DwmEnableBlurBehindWindow(nint hwnd, ref DWM_BLURBEHIND pBlurBehind);

    [DllImport("gdi32.dll")]
    public static extern nint CreateRectRgn(int x1, int y1, int x2, int y2);

    // gdi32.dll & user32.dll region helpers (fallback for large rounded corners if needed)
    [DllImport("gdi32.dll")]
    public static extern nint CreateRoundRectRgn(int x1, int y1, int x2, int y2, int cx, int cy);

    [DllImport("gdi32.dll")]
    public static extern bool DeleteObject(nint hObject);

    [DllImport("user32.dll")]
    public static extern int SetWindowRgn(nint hWnd, nint hRgn, bool bRedraw);

    // kernel32.dll
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern nint GetModuleHandleW(string? lpModuleName);

    [DllImport("kernel32.dll")]
    public static extern uint GetCurrentThreadId();

    [DllImport("kernel32.dll")]
    public static extern nint GetCurrentProcess();

    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern bool GetProcessTimes(
        nint hProcess,
        out FILETIME lpCreationTime,
        out FILETIME lpExitTime,
        out FILETIME lpKernelTime,
        out FILETIME lpUserTime);

    [DllImport("kernel32.dll")]
    public static extern void GetSystemTimeAsFileTime(out FILETIME lpSystemTimeAsFileTime);

    // imm32.dll — ensure default IME context (Chinese/CJK TSF/IMM) stays attached on borderless windows
    public const uint IACE_DEFAULT = 0x0010;

    [DllImport("imm32.dll")]
    public static extern bool ImmAssociateContextEx(nint hWnd, nint hIMC, uint dwFlags);

    [DllImport("user32.dll")]
    public static extern bool EnumChildWindows(nint hWndParent, EnumChildProc lpEnumFunc, nint lParam);

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    public delegate bool EnumChildProc(nint hwnd, nint lParam);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    public static extern int WideCharToMultiByte(
        uint CodePage,
        uint dwFlags,
        string lpWideCharStr,
        int cchWideChar,
        [Out] byte[]? lpMultiByteStr,
        int cbMultiByte,
        nint lpDefaultChar,
        nint lpUsedDefaultChar);

    // CoreMessaging.dll (for DispatcherQueue needed by SystemBackdrop controllers)
    [StructLayout(LayoutKind.Sequential)]
    public struct DispatcherQueueOptions
    {
        public int dwSize;
        public int threadType;
        public int apartmentType;
    }

    [DllImport("CoreMessaging.dll")]
    public static extern int CreateDispatcherQueueController(
        [In] DispatcherQueueOptions options,
        out nint dispatcherQueueController);

    // Helpers
    public static bool IsAltKeyDown() => (GetAsyncKeyState(VK_MENU) & 0x8000) != 0;

    public static bool IsLeftMouseButtonDown() => (GetAsyncKeyState(VK_LBUTTON) & 0x8000) != 0;

    public static long GetCurrentProcessCreationTick64()
    {
        long nowTick = Environment.TickCount64;
        if (GetProcessTimes(GetCurrentProcess(), out var creationTime, out _, out _, out _))
        {
            GetSystemTimeAsFileTime(out var nowFileTime);
            long elapsedMs = (nowFileTime.ToInt64() - creationTime.ToInt64()) / 10_000L;
            if (elapsedMs >= 0 && elapsedMs < 60_000)
            {
                return nowTick - elapsedMs;
            }
        }
        return nowTick;
    }

    public static string GetWindowClassName(nint hwnd)
    {
        if (hwnd == nint.Zero) return string.Empty;
        char[] buf = new char[128];
        int len = GetClassNameW(hwnd, buf, buf.Length);
        return len > 0 ? new string(buf, 0, len) : string.Empty;
    }

    private static bool IsTaskbarClassName(string className)
    {
        return className.Equals("Shell_TrayWnd", StringComparison.OrdinalIgnoreCase)
            || className.Equals("Shell_SecondaryTrayWnd", StringComparison.OrdinalIgnoreCase)
            || className.Equals("NotifyIconOverflowWindow", StringComparison.OrdinalIgnoreCase)
            || className.Equals("TopLevelWindowForOverflowXamlIsland", StringComparison.OrdinalIgnoreCase);
    }

    public static bool IsTaskbarOrTrayWindow(nint hwnd)
    {
        if (hwnd == nint.Zero) return false;
        if (IsTaskbarClassName(GetWindowClassName(hwnd))) return true;

        nint root = GetAncestor(hwnd, GA_ROOT);
        if (root != nint.Zero && root != hwnd && IsTaskbarClassName(GetWindowClassName(root)))
        {
            return true;
        }

        nint rootOwner = GetAncestor(hwnd, GA_ROOTOWNER);
        if (rootOwner != nint.Zero && rootOwner != hwnd && rootOwner != root && IsTaskbarClassName(GetWindowClassName(rootOwner)))
        {
            return true;
        }

        return false;
    }

    public static bool IsCursorOverTaskbarOrTray()
    {
        if (!GetCursorPos(out var pt)) return false;
        nint hit = WindowFromPoint(pt);
        return IsTaskbarOrTrayWindow(hit);
    }

    public static bool IsImeCandidateOrHostWindow(nint hwnd)
    {
        if (hwnd == nint.Zero) return false;
        string cls = GetWindowClassName(hwnd);
        if (cls.Contains("IME", StringComparison.OrdinalIgnoreCase) ||
            cls.Contains("Candidate", StringComparison.OrdinalIgnoreCase) ||
            cls.Equals("MSCTFIME UI", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        _ = GetWindowThreadProcessId(hwnd, out uint pid);
        if (pid != 0)
        {
            try
            {
                using var proc = System.Diagnostics.Process.GetProcessById((int)pid);
                string name = proc.ProcessName;
                if (name.Equals("TextInputHost", StringComparison.OrdinalIgnoreCase) ||
                    name.Equals("ChsIME", StringComparison.OrdinalIgnoreCase) ||
                    name.Equals("ctfmon", StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
            catch { }
        }
        return false;
    }

    public static void EnsureDefaultImeContext(nint topHwnd)
    {
        if (topHwnd == nint.Zero) return;
        try
        {
            ImmAssociateContextEx(topHwnd, nint.Zero, IACE_DEFAULT);
            EnumChildWindows(topHwnd, (child, lParam) =>
            {
                ImmAssociateContextEx(child, nint.Zero, IACE_DEFAULT);
                return true;
            }, nint.Zero);
        }
        catch { }
    }

    public static nint GetMonitorHandleAtCursor()
    {
        GetCursorPos(out var pt);
        return MonitorFromPoint(pt, MONITOR_DEFAULTTONEAREST);
    }

    public static MONITORINFO GetMonitorInfoAtCursor()
    {
        GetCursorPos(out var pt);
        var monitor = MonitorFromPoint(pt, MONITOR_DEFAULTTONEAREST);
        var info = new MONITORINFO { cbSize = (uint)Marshal.SizeOf<MONITORINFO>() };
        GetMonitorInfoW(monitor, ref info);
        return info;
    }

    public static MONITORINFO GetMonitorInfoForWindow(nint hwnd)
    {
        var monitor = MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST);
        var info = new MONITORINFO { cbSize = (uint)Marshal.SizeOf<MONITORINFO>() };
        GetMonitorInfoW(monitor, ref info);
        return info;
    }

    public static void ForceForegroundWindow(nint hwnd)
    {
        var fg = GetForegroundWindow();
        if (fg == hwnd)
        {
            BringWindowToTop(hwnd);
            return;
        }

        // Try direct SetForegroundWindow first so we avoid AttachThreadInput inheriting
        // an English-only / non-IME keyboard state from Shell_TrayWnd or another thread.
        BringWindowToTop(hwnd);
        if (SetForegroundWindow(hwnd) && GetForegroundWindow() == hwnd)
        {
            return;
        }

        uint curThread = GetCurrentThreadId();
        uint fgThread = fg != nint.Zero ? GetWindowThreadProcessId(fg, out _) : 0;

        bool attached = false;
        if (fgThread != 0 && fgThread != curThread)
        {
            attached = AttachThreadInput(curThread, fgThread, true);
        }

        try
        {
            BringWindowToTop(hwnd);
            SetForegroundWindow(hwnd);
        }
        finally
        {
            if (attached)
            {
                AttachThreadInput(curThread, fgThread, false);
            }
        }
    }

    public static void EnableTrueWindowTransparency(nint hwnd, bool enable)
    {
        if (enable)
        {
            // Exact WinUIEx TransparentTintBackdrop recipe:
            // 1. MARGINS = {0,0,0,0}
            // 2. DwmEnableBlurBehindWindow with negative empty region (-2,-2,-1,-1)
            // 3. Paint GDI client surface with COLORREF(0) (0x00000000 -> pure alpha=0!)
            ResetFrameMargins(hwnd);
            nint rgn = CreateRectRgn(-2, -2, -1, -1);
            var bb = new DWM_BLURBEHIND
            {
                dwFlags = DWM_BB_ENABLE | DWM_BB_BLURREGION,
                fEnable = true,
                hRgnBlur = rgn
            };
            _ = DwmEnableBlurBehindWindow(hwnd, ref bb);
            if (rgn != nint.Zero) DeleteObject(rgn);

            nint hdc = GetDC(hwnd);
            if (hdc != nint.Zero)
            {
                try
                {
                    ClearClientBackgroundToAlphaZero(hwnd, hdc);
                }
                finally
                {
                    ReleaseDC(hwnd, hdc);
                }
            }
        }
        else
        {
            var bb = new DWM_BLURBEHIND
            {
                dwFlags = DWM_BB_ENABLE,
                fEnable = false,
                hRgnBlur = nint.Zero
            };
            _ = DwmEnableBlurBehindWindow(hwnd, ref bb);
        }
    }

    private static nint _zeroBlackBrush;

    public static bool ClearClientBackgroundToAlphaZero(nint hwnd, nint hdc)
    {
        if (hdc == nint.Zero || !GetClientRect(hwnd, out var rect)) return false;
        if (_zeroBlackBrush == nint.Zero)
        {
            _zeroBlackBrush = CreateSolidBrush(0);
        }
        _ = FillRect(hdc, ref rect, _zeroBlackBrush);
        return true;
    }

    public static void ResetFrameMargins(nint hwnd)
    {
        var margins = new MARGINS { cxLeftWidth = 0, cxRightWidth = 0, cyTopHeight = 0, cyBottomHeight = 0 };
        _ = DwmExtendFrameIntoClientArea(hwnd, ref margins);
    }

    public static void ExtendFrameIntoEntireClientArea(nint hwnd)
    {
        var margins = new MARGINS { cxLeftWidth = -1, cxRightWidth = -1, cyTopHeight = -1, cyBottomHeight = -1 };
        _ = DwmExtendFrameIntoClientArea(hwnd, ref margins);
    }

    public static void SetRoundedRegion(nint hwnd, int widthPx, int heightPx, int radiusPx)
    {
        if (radiusPx <= 0 || widthPx <= 0 || heightPx <= 0)
        {
            SetWindowRgn(hwnd, nint.Zero, true);
            return;
        }
        int diam = radiusPx * 2;
        nint rgn = CreateRoundRectRgn(0, 0, widthPx + 1, heightPx + 1, diam, diam);
        if (rgn != nint.Zero)
        {
            if (SetWindowRgn(hwnd, rgn, true) == 0)
            {
                DeleteObject(rgn);
            }
        }
    }

    public static void SetCornerPreference(nint hwnd, uint preference)
    {
        uint val = preference;
        _ = DwmSetWindowAttribute(hwnd, DWMWA_WINDOW_CORNER_PREFERENCE, ref val, sizeof(uint));
    }

    public static void SetImmersiveDarkMode(nint hwnd, bool isDark)
    {
        uint val = isDark ? 1u : 0u;
        _ = DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE, ref val, sizeof(uint));
    }

    public static void SetBorderColor(nint hwnd, uint colorRefOrSpecial)
    {
        uint val = colorRefOrSpecial;
        _ = DwmSetWindowAttribute(hwnd, DWMWA_BORDER_COLOR, ref val, sizeof(uint));
    }

    public static void StripFullscreenBorderStyles(nint hwnd)
    {
        nint style = GetWindowLongPtr(hwnd, GWL_STYLE);
        style &= ~(WS_CAPTION | WS_THICKFRAME | WS_BORDER | WS_DLGFRAME | WS_MINIMIZEBOX | WS_MAXIMIZEBOX | WS_SYSMENU);
        SetWindowLongPtr(hwnd, GWL_STYLE, style);
    }

    public static void StripWindowedNonClientCaptionStyles(nint hwnd)
    {
        nint style = GetWindowLongPtr(hwnd, GWL_STYLE);
        style &= ~(WS_CAPTION | WS_BORDER | WS_DLGFRAME | WS_MINIMIZEBOX | WS_MAXIMIZEBOX | WS_SYSMENU);
        SetWindowLongPtr(hwnd, GWL_STYLE, style);
    }

    public static void ConfigureToolWindowStyle(nint hwnd, bool hideFromAltTab)
    {
        nint exStyle = GetWindowLongPtr(hwnd, GWL_EXSTYLE);
        if (hideFromAltTab)
        {
            exStyle = (exStyle | WS_EX_TOOLWINDOW) & ~WS_EX_APPWINDOW;
        }
        else
        {
            exStyle = (exStyle | WS_EX_APPWINDOW) & ~WS_EX_TOOLWINDOW;
        }
        SetWindowLongPtr(hwnd, GWL_EXSTYLE, exStyle);
    }

    /// <summary>
    /// Clears Windows Explorer's STARTF_FORCEONFEEDBACK spinning cursor (IDC_APPSTARTING) as early
    /// as possible. Pass forceGetMessageExit=true ONLY on immediate exit paths (never before starting
    /// the WinUI message loop, or the queued WM_QUIT would terminate Application.Start).
    /// </summary>
    public static void DismissAppStartingCursor(bool forceGetMessageExit = false)
    {
        try
        {
            _ = PeekMessageW(out var msg, nint.Zero, 0, 0, PM_NOREMOVE);
            if (forceGetMessageExit)
            {
                PostQuitMessage(0);
                _ = GetMessageW(out msg, nint.Zero, 0, 0);
            }
        }
        catch { }
    }

    public static int GetLowWord(nint value) => (short)(value.ToInt64() & 0xFFFF);
    public static int GetHighWord(nint value) => (short)((value.ToInt64() >> 16) & 0xFFFF);
    public static int GetWheelDelta(nuint wParam) => (short)((wParam.ToUInt64() >> 16) & 0xFFFF);
}
