using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace LaunchNow.PortableStub
{
    internal static class Program
    {
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int MessageBoxW(IntPtr hWnd, string text, string caption, uint type);

        [STAThread]
        private static int Main(string[] args)
        {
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
                var psi = new ProcessStartInfo
                {
                    FileName = targetExe,
                    WorkingDirectory = appDir,
                    Arguments = BuildArgumentString(args),
                    UseShellExecute = false
                };

                using (Process.Start(psi))
                {
                }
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
