using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using LaunchNow.Models;
using LaunchNow.Native;

namespace LaunchNow.Services;

/// <summary>
/// Scans Windows native Start Menu Programs folders (and any user-added custom folders) for application shortcuts,
/// resolves true Windows localized names via IShellItem, deduplicates cleanly, and watches for live file changes.
/// </summary>
public sealed class StartMenuScanner : IDisposable
{
    public const string ShellAppsFolderToken = "shell:AppsFolder";

    private static readonly string[] ShortcutExtensions = [".lnk", ".url", ".appref-ms"];
    private static readonly string[] CustomFolderExtensions = [".lnk", ".url", ".appref-ms", ".exe"];

    private static readonly string[] NoiseKeywords =
    [
        "uninstall", "uninst", "卸载", "移除", "删除程序",
        "readme", "read me", "自述",
        "documentation", "manual", "用户手册", "帮助文档", "说明书",
        "release notes", "changelog", "what's new", "更新日志",
        "license", "eula", "许可协议",
        "visit website", "web site", "homepage", "访问网站", "官方网站",
        "check for updates", "检查更新"
    ];

    private static readonly string[] ExactNoiseNames =
    [
        "help", "帮助", "website", "网站", "documentation", "manual", "license", "readme", "update"
    ];

    private readonly List<FileSystemWatcher> _watchers = [];
    private Timer? _debounceTimer;
    private readonly object _watcherLock = new();
    private bool _disposed;

    public event Action? FoldersChanged;

    public static bool IsShellAppsFolderPath(string? path)
        => !string.IsNullOrWhiteSpace(path) &&
           path.Trim().Equals(ShellAppsFolderToken, StringComparison.OrdinalIgnoreCase);

    public static List<string> GetSystemDefaultScanFolders()
    {
        var folders = new List<string>();
        string commonPrograms = Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms);
        string userPrograms = Environment.GetFolderPath(Environment.SpecialFolder.Programs);

        if (!string.IsNullOrWhiteSpace(commonPrograms) && Directory.Exists(commonPrograms))
        {
            folders.Add(commonPrograms);
        }
        if (!string.IsNullOrWhiteSpace(userPrograms) && Directory.Exists(userPrograms) &&
            !folders.Contains(userPrograms, StringComparer.OrdinalIgnoreCase))
        {
            folders.Add(userPrograms);
        }

        // Include Windows virtual shell:AppsFolder by default so Microsoft Store / UWP / MSIX apps
        // (Microsoft Store, Calculator, Photos, Paint, Notepad, Terminal, Settings, etc.) appear natively.
        folders.Add(ShellAppsFolderToken);

        return folders;
    }

    public List<AppItem> Scan(
        IEnumerable<string> defaultFolders,
        IEnumerable<string> customFolders,
        bool filterNoise)
    {
        var rawItems = new List<(AppItem Item, int Depth, bool IsCustom)>();
        var seenFilePaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        bool includeAppsFolder = false;

        foreach (var root in defaultFolders)
        {
            if (IsShellAppsFolderPath(root))
            {
                includeAppsFolder = true;
                continue;
            }
            ScanDirectory(root, isCustom: false, filterNoise, seenFilePaths, rawItems);
        }
        foreach (var root in customFolders)
        {
            if (IsShellAppsFolderPath(root))
            {
                includeAppsFolder = true;
                continue;
            }
            ScanDirectory(root, isCustom: true, filterNoise, seenFilePaths, rawItems);
        }

        // Smart deduplication: if two shortcuts resolve to the exact same target exe + args,
        // keep the shallower / cleaner one (preferring top-level Start Menu shortcuts).
        var dedupByTarget = new Dictionary<string, (AppItem Item, int Depth, bool IsCustom)>(StringComparer.OrdinalIgnoreCase);
        var finalItems = new List<AppItem>();

        foreach (var entry in rawItems)
        {
            string targetKey = BuildTargetDedupKey(entry.Item);
            if (string.IsNullOrEmpty(targetKey))
            {
                finalItems.Add(entry.Item);
                continue;
            }

            if (dedupByTarget.TryGetValue(targetKey, out var existing))
            {
                // Prefer shallower depth, then shorter cleaner name
                if (entry.Depth < existing.Depth ||
                    (entry.Depth == existing.Depth && entry.Item.Name.Length < existing.Item.Name.Length))
                {
                    dedupByTarget[targetKey] = entry;
                }
            }
            else
            {
                dedupByTarget[targetKey] = entry;
            }
        }

        finalItems.AddRange(dedupByTarget.Values.Select(v => v.Item));

        if (includeAppsFolder)
        {
            var existingNames = new HashSet<string>(
                finalItems.Select(a => a.Name.Trim()),
                StringComparer.OrdinalIgnoreCase);
            var seenAumids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var (name, aumid) in ShellInterop.EnumeratePackagedApps())
            {
                if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(aumid)) continue;
                if (name.Equals("LaunchNow", StringComparison.OrdinalIgnoreCase)) continue;
                if (!seenAumids.Add(aumid)) continue;
                if (existingNames.Contains(name.Trim())) continue;

                if (filterNoise && IsPackagedAppNoise(name))
                {
                    continue;
                }

                string virtualPath = $"{ShellAppsFolderToken}\\{aumid}";
                finalItems.Add(new AppItem
                {
                    Id = virtualPath.ToLowerInvariant(),
                    FilePath = virtualPath,
                    Name = name,
                    TargetPath = aumid,
                    IsPackagedApp = true,
                    LastWriteTicks = 0
                });
            }
        }

        // Sort naturally (culture-aware alphabetical)
        finalItems.Sort((a, b) => StringComparer.CurrentCultureIgnoreCase.Compare(a.Name, b.Name));
        return finalItems;
    }

    private static bool IsPackagedAppNoise(string displayName)
    {
        string lower = displayName.Trim().ToLowerInvariant();
        return lower.Contains("uninstall", StringComparison.Ordinal) ||
               lower.Contains("卸载", StringComparison.Ordinal);
    }

    private static void ScanDirectory(
        string rootPath,
        bool isCustom,
        bool filterNoise,
        HashSet<string> seenFilePaths,
        List<(AppItem Item, int Depth, bool IsCustom)> output)
    {
        if (string.IsNullOrWhiteSpace(rootPath) || !Directory.Exists(rootPath))
        {
            return;
        }

        string[] allowedExtensions = isCustom ? CustomFolderExtensions : ShortcutExtensions;
        var queue = new Queue<(string Dir, int Depth)>();
        queue.Enqueue((rootPath, 0));

        while (queue.Count > 0)
        {
            var (currentDir, depth) = queue.Dequeue();
            if (depth > 5) continue;

            // Skip Startup folder inside Start Menu so boot agents don't clutter Launchpad
            string dirName = Path.GetFileName(currentDir);
            if (depth > 0 && (dirName.Equals("Startup", StringComparison.OrdinalIgnoreCase) ||
                              dirName.Equals("启动", StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }

            try
            {
                foreach (var file in Directory.EnumerateFiles(currentDir))
                {
                    string ext = Path.GetExtension(file);
                    if (!allowedExtensions.Contains(ext, StringComparer.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    string normalized = Path.GetFullPath(file);
                    if (!seenFilePaths.Add(normalized))
                    {
                        continue;
                    }

                    var item = TryCreateAppItem(normalized, filterNoise);
                    if (item is not null)
                    {
                        output.Add((item, depth, isCustom));
                    }
                }

                foreach (var subDir in Directory.EnumerateDirectories(currentDir))
                {
                    queue.Enqueue((subDir, depth + 1));
                }
            }
            catch
            {
                // Ignore permission-restricted subdirectories
            }
        }
    }

    private static AppItem? TryCreateAppItem(string filePath, bool filterNoise)
    {
        try
        {
            var info = new FileInfo(filePath);
            if (!info.Exists) return null;
            if ((info.Attributes & FileAttributes.Hidden) != 0) return null;

            string displayName = ShellInterop.GetLocalizedDisplayName(filePath);
            if (string.IsNullOrWhiteSpace(displayName))
            {
                displayName = Path.GetFileNameWithoutExtension(filePath);
            }

            // Skip LaunchNow itself
            if (displayName.Equals("LaunchNow", StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            var (targetPath, arguments) = ShellInterop.ResolveShortcut(filePath);

            // Skip broken local shortcuts pointing to non-existent files
            if (filePath.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) &&
                !string.IsNullOrEmpty(targetPath) &&
                Path.IsPathRooted(targetPath) &&
                !targetPath.StartsWith(@"\\", StringComparison.Ordinal) &&
                !File.Exists(targetPath) &&
                !Directory.Exists(targetPath))
            {
                // Allow MSI advertised shortcuts / UWP shell shortcuts where targetPath is empty or WindowsApps alias
                if (!targetPath.Contains("WindowsApps", StringComparison.OrdinalIgnoreCase))
                {
                    return null;
                }
            }

            if (filterNoise && IsSystemNoise(displayName, filePath, targetPath))
            {
                return null;
            }

            return new AppItem
            {
                Id = filePath.ToLowerInvariant(),
                FilePath = filePath,
                Name = displayName,
                TargetPath = targetPath,
                Arguments = arguments,
                LastWriteTicks = info.LastWriteTimeUtc.Ticks
            };
        }
        catch
        {
            return null;
        }
    }

    private static bool IsSystemNoise(string displayName, string filePath, string targetPath)
    {
        string lowerName = displayName.Trim().ToLowerInvariant();
        string lowerFile = Path.GetFileNameWithoutExtension(filePath).ToLowerInvariant();

        // Filter .url files pointing to external http(s) web pages (often product homepage/support links),
        // while keeping Steam/Epic/game launcher custom protocol URLs (steam://, com.epicgames.launcher://, etc.)!
        if (filePath.EndsWith(".url", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                string content = File.ReadAllText(filePath);
                if (content.Contains("URL=http://", StringComparison.OrdinalIgnoreCase) ||
                    content.Contains("URL=https://", StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
            catch
            {
                return true;
            }
        }

        // Filter shortcuts targeting pure documentation/text files (.chm, .pdf, .html, .txt, .hlp)
        if (!string.IsNullOrEmpty(targetPath))
        {
            string targetExt = Path.GetExtension(targetPath).ToLowerInvariant();
            if (targetExt is ".chm" or ".hlp" or ".pdf" or ".txt" or ".htm" or ".html" or ".rtf" or ".url")
            {
                return true;
            }

            string targetFileName = Path.GetFileName(targetPath).ToLowerInvariant();
            if (targetFileName.StartsWith("unins", StringComparison.Ordinal) ||
                targetFileName.Contains("uninstall", StringComparison.Ordinal) ||
                targetFileName == "msiexec.exe")
            {
                return true;
            }
        }

        foreach (var exact in ExactNoiseNames)
        {
            if (lowerName == exact || lowerFile == exact)
            {
                return true;
            }
        }

        foreach (var kw in NoiseKeywords)
        {
            if (lowerName.Contains(kw, StringComparison.Ordinal) ||
                lowerFile.Contains(kw, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    private static string BuildTargetDedupKey(AppItem item)
    {
        if (string.IsNullOrWhiteSpace(item.TargetPath))
        {
            return string.Empty;
        }
        // Don't deduplicate generic hosts (cmd/powershell/rundll32/explorer) unless args also match
        return $"{item.TargetPath.ToLowerInvariant()}|{item.Arguments.ToLowerInvariant()}";
    }

    public void UpdateWatchers(IEnumerable<string> folders)
    {
        lock (_watcherLock)
        {
            StopWatchersLocked();
            if (_disposed) return;

            var unique = folders
                .Where(f => !string.IsNullOrWhiteSpace(f) && !IsShellAppsFolderPath(f) && Directory.Exists(f))
                .Distinct(StringComparer.OrdinalIgnoreCase);

            foreach (var folder in unique)
            {
                try
                {
                    var watcher = new FileSystemWatcher(folder)
                    {
                        IncludeSubdirectories = true,
                        NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite,
                        EnableRaisingEvents = true
                    };
                    watcher.Created += OnFileSystemEvent;
                    watcher.Deleted += OnFileSystemEvent;
                    watcher.Renamed += OnFileSystemEvent;
                    watcher.Changed += OnFileSystemEvent;
                    _watchers.Add(watcher);
                }
                catch
                {
                    // Ignore unwatcheable folder
                }
            }
        }
    }

    private void OnFileSystemEvent(object sender, FileSystemEventArgs e)
    {
        lock (_watcherLock)
        {
            if (_disposed) return;
            _debounceTimer ??= new Timer(_ => FoldersChanged?.Invoke(), null, Timeout.Infinite, Timeout.Infinite);
            _debounceTimer.Change(900, Timeout.Infinite);
        }
    }

    private void StopWatchersLocked()
    {
        foreach (var w in _watchers)
        {
            try
            {
                w.EnableRaisingEvents = false;
                w.Dispose();
            }
            catch { }
        }
        _watchers.Clear();
    }

    public void Dispose()
    {
        lock (_watcherLock)
        {
            if (_disposed) return;
            _disposed = true;
            StopWatchersLocked();
            _debounceTimer?.Dispose();
            _debounceTimer = null;
        }
    }
}
