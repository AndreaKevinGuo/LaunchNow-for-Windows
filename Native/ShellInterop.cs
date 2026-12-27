using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace LaunchNow.Native;

/// <summary>
/// Lightweight Win32 Shell COM interop for:
/// 1. Reading true localized Windows Start Menu display names (IShellItem / desktop.ini).
/// 2. Enumerating Microsoft Store / UWP / MSIX apps from FOLDERID_AppsFolder (shell:AppsFolder).
/// 3. Resolving .lnk targets & arguments (IShellLinkW).
/// 4. Extracting crisp high-DPI icons via IShellItemImageFactory directly to PNG using Windows Imaging Component (WIC).
/// Zero GDI+ / System.Drawing overhead.
/// </summary>
internal static class ShellInterop
{
    private static readonly Guid FOLDERID_AppsFolder = new("1e87508d-89c2-42f0-8a7e-645a0f50ca58");
    private static readonly Guid BHID_EnumItems = new("94f60519-2850-4924-aa5a-d15e84868039");
    private static readonly Guid IID_IShellItem = new("43826d1e-e718-42ee-bc55-a1e261c37bfe");
    private static readonly Guid IID_IEnumShellItems = new("70629033-e363-4a28-a567-0db78006e6d7");
    private static readonly Guid IID_IShellItemImageFactory = new("bcc18b79-ba16-442f-80c4-8a59c30c463b");
    private static readonly Guid CLSID_ShellLink = new("00021401-0000-0000-C000-000000000046");
    private static readonly Guid IID_IShellLinkW = new("000214F9-0000-0000-C000-000000000046");

    private const uint CLSCTX_INPROC_SERVER = 0x1;
    private const uint STGM_READ = 0x00000000;
    private const uint BI_RGB = 0;
    private const uint DIB_RGB_COLORS = 0;

    [Flags]
    private enum SIIGBF : uint
    {
        SIIGBF_RESIZETOFIT = 0x00000000,
        SIIGBF_BIGGERSIZEOK = 0x00000001,
        SIIGBF_MEMORYONLY = 0x00000002,
        SIIGBF_ICONONLY = 0x00000004,
        SIIGBF_THUMBNAILONLY = 0x00000008,
        SIIGBF_INCACHEONLY = 0x00000010,
        SIIGBF_SCALEUP = 0x00000100
    }

    private enum SIGDN : uint
    {
        SIGDN_NORMALDISPLAY = 0x00000000,
        SIGDN_PARENTRELATIVEPARSING = 0x80018001,
        SIGDN_DESKTOPABSOLUTEPARSING = 0x80028000,
        SIGDN_FILESYSPATH = 0x80058000
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SIZE
    {
        public int cx;
        public int cy;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAP
    {
        public int bmType;
        public int bmWidth;
        public int bmHeight;
        public int bmWidthBytes;
        public ushort bmPlanes;
        public ushort bmBitsPixel;
        public nint bmBits;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAPINFOHEADER
    {
        public uint biSize;
        public int biWidth;
        public int biHeight;
        public ushort biPlanes;
        public ushort biBitCount;
        public uint biCompression;
        public uint biSizeImage;
        public int biXPelsPerMeter;
        public int biYPelsPerMeter;
        public uint biClrUsed;
        public uint biClrImportant;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAPINFO
    {
        public BITMAPINFOHEADER bmiHeader;
        public uint bmiColors;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WIN32_FIND_DATAW
    {
        public uint dwFileAttributes;
        public System.Runtime.InteropServices.ComTypes.FILETIME ftCreationTime;
        public System.Runtime.InteropServices.ComTypes.FILETIME ftLastAccessTime;
        public System.Runtime.InteropServices.ComTypes.FILETIME ftLastWriteTime;
        public uint nFileSizeHigh;
        public uint nFileSizeLow;
        public uint dwReserved0;
        public uint dwReserved1;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string cFileName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 14)]
        public string cAlternateFileName;
    }

    [ComImport]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    [Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe")]
    private interface IShellItem
    {
        [PreserveSig]
        int BindToHandler(nint pbc, ref Guid bhid, ref Guid riid, [MarshalAs(UnmanagedType.Interface)] out object ppv);
        void GetParent(out IShellItem ppsi);
        [PreserveSig]
        int GetDisplayName(SIGDN sigdnName, out nint ppszName);
        void GetAttributes(uint sfgaoMask, out uint psfgaoAttribs);
        void Compare(IShellItem psi, uint hint, out int piOrder);
    }

    [ComImport]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    [Guid("70629033-e363-4a28-a567-0db78006e6d7")]
    private interface IEnumShellItems
    {
        [PreserveSig]
        int Next(uint celt, [Out, MarshalAs(UnmanagedType.Interface)] out IShellItem rgelt, out uint pceltFetched);
        [PreserveSig]
        int Skip(uint celt);
        [PreserveSig]
        int Reset();
        [PreserveSig]
        int Clone([MarshalAs(UnmanagedType.Interface)] out IEnumShellItems ppenum);
    }

    [ComImport]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    [Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b")]
    private interface IShellItemImageFactory
    {
        [PreserveSig]
        int GetImage(SIZE size, SIIGBF flags, out nint phbm);
    }

    [ComImport]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    [Guid("000214F9-0000-0000-C000-000000000046")]
    private interface IShellLinkW
    {
        [PreserveSig]
        int GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszFile, int cchMaxPath, ref WIN32_FIND_DATAW pfd, uint fFlags);
        void GetIDList(out nint ppidl);
        void SetIDList(nint pidl);
        void GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszName, int cchMaxName);
        void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string pszName);
        void GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszDir, int cchMaxPath);
        void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string pszDir);
        [PreserveSig]
        int GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszArgs, int cchMaxPath);
        void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string pszArgs);
        void GetHotkey(out short pwHotkey);
        void SetHotkey(short wHotkey);
        void GetShowCmd(out int piShowCmd);
        void SetShowCmd(int iShowCmd);
        void GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszIconPath, int cchIconPath, out int piIcon);
        void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string pszIconPath, int iIcon);
        void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string pszPathRel, uint dwReserved);
        void Resolve(nint hwnd, uint fFlags);
        void SetPath([MarshalAs(UnmanagedType.LPWStr)] string pszFile);
    }

    [ComImport]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    [Guid("0000010b-0000-0000-C000-000000000046")]
    private interface IPersistFile
    {
        void GetClassID(out Guid pClassID);
        [PreserveSig]
        int IsDirty();
        [PreserveSig]
        int Load([MarshalAs(UnmanagedType.LPWStr)] string pszFileName, uint dwMode);
        void Save([MarshalAs(UnmanagedType.LPWStr)] string pszFileName, [MarshalAs(UnmanagedType.Bool)] bool fRemember);
        void SaveCompleted([MarshalAs(UnmanagedType.LPWStr)] string pszFileName);
        void GetCurFile([MarshalAs(UnmanagedType.LPWStr)] out string ppszFileName);
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHCreateItemFromParsingName(
        string pszPath,
        nint pbc,
        ref Guid riid,
        [MarshalAs(UnmanagedType.Interface)] out object ppv);

    [DllImport("shell32.dll")]
    private static extern int SHGetKnownFolderItem(
        ref Guid rfid,
        uint flags,
        nint hToken,
        ref Guid riid,
        [MarshalAs(UnmanagedType.Interface)] out object ppv);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHCreateItemInKnownFolder(
        ref Guid kfid,
        uint dwKFFlags,
        string pszItem,
        ref Guid riid,
        [MarshalAs(UnmanagedType.Interface)] out object ppv);

    [DllImport("ole32.dll")]
    private static extern int CoCreateInstance(
        ref Guid rclsid,
        nint pUnkOuter,
        uint dwClsContext,
        ref Guid riid,
        [MarshalAs(UnmanagedType.Interface)] out object ppv);

    [DllImport("gdi32.dll")]
    private static extern int GetObjectW(nint hObject, int cbBuffer, ref BITMAP lpvObject);

    [DllImport("gdi32.dll")]
    private static extern int GetDIBits(nint hdc, nint hbm, uint start, uint cLines, [Out] byte[] lpvBits, ref BITMAPINFO lpbmi, uint usage);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteObject(nint hObject);

    [DllImport("user32.dll")]
    private static extern nint GetDC(nint hWnd);

    [DllImport("user32.dll")]
    private static extern int ReleaseDC(nint hWnd, nint hDC);

    /// <summary>
    /// Reads Windows' true localized display name for a shortcut or executable (respecting desktop.ini).
    /// </summary>
    public static string GetLocalizedDisplayName(string filePath)
    {
        try
        {
            var riid = IID_IShellItem;
            int hr = SHCreateItemFromParsingName(filePath, nint.Zero, ref riid, out var obj);
            if (hr == 0 && obj is IShellItem item)
            {
                try
                {
                    if (item.GetDisplayName(SIGDN.SIGDN_NORMALDISPLAY, out nint pszName) == 0 && pszName != nint.Zero)
                    {
                        try
                        {
                            string? display = Marshal.PtrToStringUni(pszName);
                            if (!string.IsNullOrWhiteSpace(display))
                            {
                                // Strip accidental .lnk/.url/.appref-ms/.exe extension if shell included it
                                foreach (var ext in new[] { ".lnk", ".url", ".appref-ms", ".exe" })
                                {
                                    if (display.EndsWith(ext, StringComparison.OrdinalIgnoreCase) && display.Length > ext.Length)
                                    {
                                        display = display[..^ext.Length];
                                        break;
                                    }
                                }
                                return display.Trim();
                            }
                        }
                        finally
                        {
                            Marshal.FreeCoTaskMem(pszName);
                        }
                    }
                }
                finally
                {
                    Marshal.ReleaseComObject(item);
                }
            }
        }
        catch
        {
            // Fallback below
        }

        return Path.GetFileNameWithoutExtension(filePath);
    }

    /// <summary>
    /// Resolves a .lnk shortcut's target path and arguments without invoking UI dialogs.
    /// </summary>
    public static (string TargetPath, string Arguments) ResolveShortcut(string lnkPath)
    {
        if (!lnkPath.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase))
        {
            return (lnkPath, string.Empty);
        }

        try
        {
            var clsid = CLSID_ShellLink;
            var iid = IID_IShellLinkW;
            int hr = CoCreateInstance(ref clsid, nint.Zero, CLSCTX_INPROC_SERVER, ref iid, out var obj);
            if (hr != 0 || obj is not IShellLinkW link)
            {
                return (string.Empty, string.Empty);
            }

            try
            {
                if (link is IPersistFile pf && pf.Load(lnkPath, STGM_READ) == 0)
                {
                    var targetBuilder = new StringBuilder(1024);
                    var argsBuilder = new StringBuilder(1024);
                    var findData = new WIN32_FIND_DATAW();

                    link.GetPath(targetBuilder, targetBuilder.Capacity, ref findData, 0);
                    link.GetArguments(argsBuilder, argsBuilder.Capacity);

                    return (targetBuilder.ToString().Trim(), argsBuilder.ToString().Trim());
                }
            }
            finally
            {
                Marshal.ReleaseComObject(link);
            }
        }
        catch
        {
            // Ignore malformed shortcuts
        }

        return (string.Empty, string.Empty);
    }

    /// <summary>
    /// Enumerates all packaged Microsoft Store / UWP / MSIX applications from Windows' virtual shell:AppsFolder
    /// (e.g., Microsoft Store, Calculator, Photos, Paint, Notepad, Terminal, Settings, Apple Music, etc.).
    /// </summary>
    public static List<(string Name, string Aumid)> EnumeratePackagedApps()
    {
        var results = new List<(string Name, string Aumid)>();
        try
        {
            var folderId = FOLDERID_AppsFolder;
            var shellItemIid = IID_IShellItem;
            int hr = SHGetKnownFolderItem(ref folderId, 0, nint.Zero, ref shellItemIid, out var folderObj);
            if (hr != 0 || folderObj is not IShellItem appsFolder)
            {
                return results;
            }

            try
            {
                var bhid = BHID_EnumItems;
                var enumIid = IID_IEnumShellItems;
                hr = appsFolder.BindToHandler(nint.Zero, ref bhid, ref enumIid, out var enumObj);
                if (hr != 0 || enumObj is not IEnumShellItems enumerator)
                {
                    return results;
                }

                try
                {
                    while (enumerator.Next(1, out var child, out uint fetched) == 0 && fetched == 1 && child is not null)
                    {
                        try
                        {
                            string? aumid = TryGetShellItemString(child, SIGDN.SIGDN_PARENTRELATIVEPARSING);
                            if (string.IsNullOrWhiteSpace(aumid) || !aumid.Contains('!'))
                            {
                                continue;
                            }

                            string? displayName = TryGetShellItemString(child, SIGDN.SIGDN_NORMALDISPLAY);
                            if (string.IsNullOrWhiteSpace(displayName))
                            {
                                continue;
                            }

                            results.Add((displayName.Trim(), aumid.Trim()));
                        }
                        finally
                        {
                            Marshal.ReleaseComObject(child);
                        }
                    }
                }
                finally
                {
                    Marshal.ReleaseComObject(enumerator);
                }
            }
            finally
            {
                Marshal.ReleaseComObject(appsFolder);
            }
        }
        catch
        {
            // Return whatever was enumerated cleanly
        }

        return results;
    }

    private static string? TryGetShellItemString(IShellItem item, SIGDN sigdn)
    {
        if (item.GetDisplayName(sigdn, out nint psz) != 0 || psz == nint.Zero)
        {
            return null;
        }
        try
        {
            return Marshal.PtrToStringUni(psz);
        }
        finally
        {
            Marshal.FreeCoTaskMem(psz);
        }
    }

    /// <summary>
    /// Extracts a high-resolution ARGB icon via IShellItemImageFactory and saves it as a compact PNG file.
    /// Supports both filesystem shortcuts (.lnk/.exe) and virtual shell:AppsFolder\{AUMID} packaged apps.
    /// </summary>
    public static async Task<bool> ExtractIconToPngAsync(string filePath, string destinationPngPath, int pixelSize = 128)
    {
        byte[]? bgraPixels = null;
        int width = 0;
        int height = 0;

        try
        {
            var riid = IID_IShellItemImageFactory;
            int hr;
            object? obj = null;

            const string appsPrefix = "shell:AppsFolder\\";
            if (filePath.StartsWith(appsPrefix, StringComparison.OrdinalIgnoreCase))
            {
                string aumid = filePath[appsPrefix.Length..];
                var folderId = FOLDERID_AppsFolder;
                hr = SHCreateItemInKnownFolder(ref folderId, 0, aumid, ref riid, out obj);
                if (hr != 0 || obj is null)
                {
                    hr = SHCreateItemFromParsingName(filePath, nint.Zero, ref riid, out obj);
                }
            }
            else
            {
                hr = SHCreateItemFromParsingName(filePath, nint.Zero, ref riid, out obj);
            }

            if (hr != 0 || obj is not IShellItemImageFactory factory)
            {
                return false;
            }

            nint hBitmap = nint.Zero;
            try
            {
                var size = new SIZE { cx = pixelSize, cy = pixelSize };
                // Prefer pure crisp icon with high-DPI resolution; fallback to resize-to-fit if needed
                hr = factory.GetImage(size, SIIGBF.SIIGBF_BIGGERSIZEOK | SIIGBF.SIIGBF_ICONONLY, out hBitmap);
                if (hr != 0 || hBitmap == nint.Zero)
                {
                    hr = factory.GetImage(size, SIIGBF.SIIGBF_RESIZETOFIT | SIIGBF.SIIGBF_ICONONLY, out hBitmap);
                }
                if (hr != 0 || hBitmap == nint.Zero)
                {
                    hr = factory.GetImage(size, SIIGBF.SIIGBF_RESIZETOFIT, out hBitmap);
                }
                if (hr != 0 || hBitmap == nint.Zero)
                {
                    return false;
                }

                var bmp = new BITMAP();
                if (GetObjectW(hBitmap, Marshal.SizeOf<BITMAP>(), ref bmp) == 0 || bmp.bmWidth <= 0 || bmp.bmHeight <= 0)
                {
                    return false;
                }

                width = bmp.bmWidth;
                height = Math.Abs(bmp.bmHeight);

                var bmi = new BITMAPINFO
                {
                    bmiHeader = new BITMAPINFOHEADER
                    {
                        biSize = (uint)Marshal.SizeOf<BITMAPINFOHEADER>(),
                        biWidth = width,
                        biHeight = -height, // Top-down DIB
                        biPlanes = 1,
                        biBitCount = 32,
                        biCompression = BI_RGB
                    }
                };

                bgraPixels = new byte[width * height * 4];
                nint screenDc = GetDC(nint.Zero);
                try
                {
                    int copied = GetDIBits(screenDc, hBitmap, 0, (uint)height, bgraPixels, ref bmi, DIB_RGB_COLORS);
                    if (copied == 0)
                    {
                        return false;
                    }
                }
                finally
                {
                    if (screenDc != nint.Zero) ReleaseDC(nint.Zero, screenDc);
                }

                // Some legacy 32-bit HBITMAPs leave alpha channel all-zero for opaque icons; fix cleanly if needed.
                bool anyAlpha = false;
                bool anyColor = false;
                for (int i = 0; i < bgraPixels.Length; i += 4)
                {
                    if (bgraPixels[i + 3] != 0)
                    {
                        anyAlpha = true;
                        break;
                    }
                    if (bgraPixels[i] != 0 || bgraPixels[i + 1] != 0 || bgraPixels[i + 2] != 0)
                    {
                        anyColor = true;
                    }
                }
                if (!anyAlpha && anyColor)
                {
                    for (int i = 0; i < bgraPixels.Length; i += 4)
                    {
                        if (bgraPixels[i] != 0 || bgraPixels[i + 1] != 0 || bgraPixels[i + 2] != 0)
                        {
                            bgraPixels[i + 3] = 255;
                        }
                    }
                }
            }
            finally
            {
                if (hBitmap != nint.Zero) DeleteObject(hBitmap);
                Marshal.ReleaseComObject(factory);
            }

            if (bgraPixels is null || width <= 0 || height <= 0)
            {
                return false;
            }

            // Encode compact PNG via native Windows Imaging Component (WIC)
            string? dir = Path.GetDirectoryName(destinationPngPath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

            string tempPath = destinationPngPath + ".tmp";
            using (var memStream = new InMemoryRandomAccessStream())
            {
                var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, memStream);
                encoder.SetPixelData(
                    BitmapPixelFormat.Bgra8,
                    BitmapAlphaMode.Straight,
                    (uint)width,
                    (uint)height,
                    96,
                    96,
                    bgraPixels);
                await encoder.FlushAsync();

                memStream.Seek(0);
                using var fileStream = File.Create(tempPath);
                await memStream.AsStreamForRead().CopyToAsync(fileStream);
            }

            File.Move(tempPath, destinationPngPath, overwrite: true);
            return true;
        }
        catch
        {
            return false;
        }
    }
}
