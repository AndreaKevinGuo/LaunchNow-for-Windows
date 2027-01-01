using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace LaunchNow.PortableStub
{
    internal static class Program
    {
        private const string SingleInstanceMutexName = @"Local\LaunchNow_Windows_SingleInstance_v1";
        private const string ToggleWindowMessageName = "LaunchNow_Windows_ToggleVisibility_v1";
        private const string TrayHostClassName = "LaunchNow_Windows_TrayHost_v1";
        private const uint PM_NOREMOVE = 0x0000;
        private const uint STARTF_FORCEOFFFEEDBACK = 0x00000080;
        private static readonly IntPtr HWND_BROADCAST = new IntPtr(0xFFFF);

        [StructLayout(LayoutKind.Sequential)]
        private struct POINT
        {
            public int X;
            public int Y;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MSG
        {
            public IntPtr hwnd;
            public uint message;
            public UIntPtr wParam;
            public IntPtr lParam;
            public uint time;
            public POINT pt;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct FILETIME
        {
            public uint dwLowDateTime;
            public uint dwHighDateTime;

            public long ToInt64()
            {
                return ((long)dwHighDateTime << 32) | dwLowDateTime;
            }
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct STARTUPINFO
        {
            public int cb;
            public string lpReserved;
            public string lpDesktop;
            public string lpTitle;
            public int dwX;
            public int dwY;
            public int dwXSize;
            public int dwYSize;
            public int dwXCountChars;
            public int dwYCountChars;
            public int dwFillAttribute;
            public uint dwFlags;
            public short wShowWindow;
            public short cbReserved2;
            public IntPtr lpReserved2;
            public IntPtr hStdInput;
            public IntPtr hStdOutput;
            public IntPtr hStdError;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct PROCESS_INFORMATION
        {
            public IntPtr hProcess;
            public IntPtr hThread;
            public uint dwProcessId;
            public uint dwThreadId;
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int MessageBoxW(IntPtr hWnd, string text, string caption, uint type);

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern uint RegisterWindowMessageW(string lpString);

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr FindWindowW(string lpClassName, string lpWindowName);

        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

        [DllImport("user32.dll")]
        private static extern bool AllowSetForegroundWindow(int dwProcessId);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool PostMessageW(IntPtr hWnd, uint msg, UIntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern bool PeekMessageW(out MSG lpMsg, IntPtr hWnd, uint wMsgFilterMin, uint wMsgFilterMax, uint wRemoveMsg);

        [DllImport("user32.dll")]
        private static extern int GetMessageW(out MSG lpMsg, IntPtr hWnd, uint wMsgFilterMin, uint wMsgFilterMax);

        [DllImport("user32.dll")]
        private static extern void PostQuitMessage(int nExitCode);

        [DllImport("kernel32.dll")]
        private static extern IntPtr GetCurrentProcess();

        [DllImport("kernel32.dll")]
        private static extern ulong GetTickCount64();

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GetProcessTimes(IntPtr hProcess, out FILETIME lpCreationTime, out FILETIME lpExitTime, out FILETIME lpKernelTime, out FILETIME lpUserTime);

        [DllImport("kernel32.dll")]
        private static extern void GetSystemTimeAsFileTime(out FILETIME lpSystemTimeAsFileTime);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool CreateProcessW(
            string lpApplicationName,
            StringBuilder lpCommandLine,
            IntPtr lpProcessAttributes,
            IntPtr lpThreadAttributes,
            bool bInheritHandles,
            uint dwCreationFlags,
            IntPtr lpEnvironment,
            string lpCurrentDirectory,
            ref STARTUPINFO lpStartupInfo,
            out PROCESS_INFORMATION lpProcessInformation);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool CloseHandle(IntPtr hObject);

        private static void DismissAppStartingCursor(bool forceGetMessageExit)
        {
            try
            {
                MSG msg;
                PeekMessageW(out msg, IntPtr.Zero, 0, 0, PM_NOREMOVE);
                if (forceGetMessageExit)
                {
                    PostQuitMessage(0);
                    GetMessageW(out msg, IntPtr.Zero, 0, 0);
                }
            }
            catch { }
        }

        private static long GetCurrentProcessCreationTick64()
        {
            long nowTick = (long)GetTickCount64();
            FILETIME creationTime, exitTime, kernelTime, userTime;
            if (GetProcessTimes(GetCurrentProcess(), out creationTime, out exitTime, out kernelTime, out userTime))
            {
                FILETIME nowFileTime;
                GetSystemTimeAsFileTime(out nowFileTime);
                long elapsedMs = (nowFileTime.ToInt64() - creationTime.ToInt64()) / 10000L;
                if (elapsedMs >= 0 && elapsedMs < 60000)
                {
                    return nowTick - elapsedMs;
                }
            }
            return nowTick;
        }

        private static bool HasBackgroundArg(string[] args)
        {
            if (args == null) return false;
            for (int i = 0; i < args.Length; i++)
            {
                if (string.Equals(args[i], "--background", StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
            return false;
        }

        private static bool TryToggleRunningInstance(bool isBackground)
        {
            IntPtr ipcHwnd = FindWindowW(TrayHostClassName, null);
            if (ipcHwnd == IntPtr.Zero)
            {
                bool alreadyRunning = false;
                try
                {
                    Mutex existing;
                    if (Mutex.TryOpenExisting(SingleInstanceMutexName, out existing))
                    {
                        existing.Dispose();
                        alreadyRunning = true;
                    }
                }
                catch
                {
                    // Fall through to launching app\LaunchNow.exe if mutex cannot be probed.
                }

                if (!alreadyRunning)
                {
                    return false;
                }
            }

            if (isBackground)
            {
                DismissAppStartingCursor(true);
                return true;
            }

            long spawnTick64 = GetCurrentProcessCreationTick64();
            uint toggleMsg = RegisterWindowMessageW(ToggleWindowMessageName);
            if (toggleMsg != 0)
            {
                if (ipcHwnd != IntPtr.Zero)
                {
                    uint targetPid;
                    GetWindowThreadProcessId(ipcHwnd, out targetPid);
                    if (targetPid == 0 || !AllowSetForegroundWindow((int)targetPid))
                    {
                        AllowSetForegroundWindow(-1);
                    }
                    PostMessageW(ipcHwnd, toggleMsg, new UIntPtr(1), new IntPtr(spawnTick64));
                }
                else
                {
                    AllowSetForegroundWindow(-1);
                    PostMessageW(HWND_BROADCAST, toggleMsg, new UIntPtr(1), new IntPtr(spawnTick64));
                }
            }

            DismissAppStartingCursor(true);
            return true;
        }

        [STAThread]
        private static int Main(string[] args)
        {
            // Dismiss Explorer's IDC_APPSTARTING ("Working in Background") cursor immediately.
            DismissAppStartingCursor(false);

            // Fast path: toggle the already-running LaunchNow directly without spawning a second .NET 10 CLR.
            if (TryToggleRunningInstance(HasBackgroundArg(args)))
            {
                return 0;
            }

            string rootDir = AppDomain.CurrentDomain.BaseDirectory;
            string appDir = Path.Combine(rootDir, "app");
            string targetExe = Path.Combine(appDir, "LaunchNow.exe");

            if (!File.Exists(targetExe))
            {
                MessageBoxW(
                    IntPtr.Zero,
                    "Could not find \"app\\LaunchNow.exe\".\nPlease keep LaunchNow.exe together with the \"app\" folder.\n\n未找到 \"app\\LaunchNow.exe\"。\n请保持 LaunchNow.exe 与 \"app\" 文件夹在同一目录中。",
                    "LaunchNow",
                    0x00000010u);
                return 1;
            }

            try
            {
                string argString = BuildArgumentString(args);
                string cmdLine = argString.Length > 0
                    ? "\"" + targetExe + "\" " + argString
                    : "\"" + targetExe + "\"";

                STARTUPINFO si = new STARTUPINFO();
                si.cb = Marshal.SizeOf(typeof(STARTUPINFO));
                si.dwFlags = STARTF_FORCEOFFFEEDBACK;

                PROCESS_INFORMATION pi;
                if (CreateProcessW(
                    targetExe,
                    new StringBuilder(cmdLine),
                    IntPtr.Zero,
                    IntPtr.Zero,
                    false,
                    0,
                    IntPtr.Zero,
                    appDir,
                    ref si,
                    out pi))
                {
                    if (pi.hThread != IntPtr.Zero) CloseHandle(pi.hThread);
                    if (pi.hProcess != IntPtr.Zero) CloseHandle(pi.hProcess);
                    DismissAppStartingCursor(true);
                    return 0;
                }

                var psi = new ProcessStartInfo
                {
                    FileName = targetExe,
                    WorkingDirectory = appDir,
                    Arguments = argString,
                    UseShellExecute = false
                };

                using (Process.Start(psi))
                {
                }
                DismissAppStartingCursor(true);
                return 0;
            }
            catch (Exception ex)
            {
                MessageBoxW(
                    IntPtr.Zero,
                    "Failed to launch LaunchNow:\n" + ex.Message,
                    "LaunchNow",
                    0x00000010u);
                return 1;
            }
        }

        private static string BuildArgumentString(string[] args)
        {
            if (args == null || args.Length == 0) return string.Empty;
            var sb = new StringBuilder();
            for (int i = 0; i < args.Length; i++)
            {
                if (i > 0) sb.Append(' ');
                string arg = args[i] ?? string.Empty;
                if (arg.Length == 0 || arg.IndexOfAny(new[] { ' ', '\t', '"' }) >= 0)
                {
                    sb.Append('"');
                    int backslashes = 0;
                    foreach (char c in arg)
                    {
                        if (c == '\\')
                        {
                            backslashes++;
                        }
                        else if (c == '"')
                        {
                            sb.Append('\\', backslashes * 2 + 1);
                            sb.Append('"');
                            backslashes = 0;
                        }
                        else
                        {
                            if (backslashes > 0)
                            {
                                sb.Append('\\', backslashes);
                                backslashes = 0;
                            }
                            sb.Append(c);
                        }
                    }
                    if (backslashes > 0) sb.Append('\\', backslashes * 2);
                    sb.Append('"');
                }
                else
                {
                    sb.Append(arg);
                }
            }
            return sb.ToString();
        }
    }
}
