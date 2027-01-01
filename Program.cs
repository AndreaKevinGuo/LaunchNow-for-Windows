using System;
using System.Threading;
using LaunchNow.Native;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using WinRT;

namespace LaunchNow;

public static class Program
{
    private const string SingleInstanceMutexName = @"Local\LaunchNow_Windows_SingleInstance_v1";
    public const string ToggleWindowMessageName = "LaunchNow_Windows_ToggleVisibility_v1";

    [STAThread]
    public static void Main(string[] args)
    {
        // Dismiss Explorer's IDC_APPSTARTING ("Working in Background") cursor as early as possible.
        Win32Interop.DismissAppStartingCursor(forceGetMessageExit: false);

        using var mutex = new Mutex(initiallyOwned: true, SingleInstanceMutexName, out bool isFirstInstance);
        if (!isFirstInstance)
        {
            for (int i = 0; i < args.Length; i++)
            {
                if (string.Equals(args[i], "--background", StringComparison.OrdinalIgnoreCase))
                {
                    Win32Interop.DismissAppStartingCursor(forceGetMessageExit: true);
                    return;
                }
            }

            // Running instance already exists: send our exact kernel creation timestamp so the primary
            // instance can tell whether this pinned Taskbar click happened while LaunchNow was visible
            // (and just auto-hid on Shell_TrayWnd focus) vs while hidden!
            long spawnTick64 = Win32Interop.GetCurrentProcessCreationTick64();
            uint toggleMsg = Win32Interop.RegisterWindowMessageW(ToggleWindowMessageName);
            if (toggleMsg != 0)
            {
                nint ipcHwnd = Win32Interop.FindWindowW(SystemTrayService.TrayHostClassName, null);
                if (ipcHwnd != nint.Zero)
                {
                    _ = Win32Interop.GetWindowThreadProcessId(ipcHwnd, out uint targetPid);
                    if (targetPid == 0 || !Win32Interop.AllowSetForegroundWindow((int)targetPid))
                    {
                        Win32Interop.AllowSetForegroundWindow(-1);
                    }
                    Win32Interop.PostMessageW(ipcHwnd, toggleMsg, new nuint(1), (nint)spawnTick64);
                }
                else
                {
                    Win32Interop.AllowSetForegroundWindow(-1);
                    Win32Interop.PostMessageW(Win32Interop.HWND_BROADCAST, toggleMsg, new nuint(1), (nint)spawnTick64);
                }
            }
            Win32Interop.DismissAppStartingCursor(forceGetMessageExit: true);
            return;
        }

        ComWrappersSupport.InitializeComWrappers();
        Application.Start(p =>
        {
            var context = new DispatcherQueueSynchronizationContext(DispatcherQueue.GetForCurrentThread());
            SynchronizationContext.SetSynchronizationContext(context);
            _ = new App();
        });
    }
}
