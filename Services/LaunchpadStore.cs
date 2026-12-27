using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using LaunchNow.Models;
using Microsoft.UI.Dispatching;

namespace LaunchNow.Services;

/// <summary>
/// Central application state store managing scanned apps, page-slot layout, folders, search,
/// hidden apps, settings, and live Start Menu updates.
/// </summary>
public sealed class LaunchpadStore : IDisposable
{
    public const int Columns = 7;
    public const int Rows = 5;
    public const int ItemsPerPage = Columns * Rows; // 35

    private readonly PersistenceService _persistence;
    private readonly StartMenuScanner _scanner;
    private readonly IconCacheService _iconCache;
    private readonly SearchService _searchService = new();
    private readonly DispatcherQueue _dispatcher;

    private List<AppItem> _allScannedApps = [];
    private List<LaunchpadItem> _items = [];
    private List<LaunchpadItem> _filteredItems = [];
    private readonly HashSet<string> _hiddenIds = new(StringComparer.OrdinalIgnoreCase);

    private string _searchText = string.Empty;
    private int _currentPage;
    private FolderItem? _openFolder;
    private bool _isSettingsOpen;
    private bool _isWelcomeOpen;
    private bool _isScanning;
    private bool _disposed;

    public AppSettings Settings { get; private set; }
    public IconCacheService IconCache => _iconCache;
    public PersistenceService Persistence => _persistence;

    public IReadOnlyList<AppItem> AllScannedApps => _allScannedApps;
    public IReadOnlyList<LaunchpadItem> Items => _items;
    public IReadOnlyList<LaunchpadItem> FilteredItems => _filteredItems;

    public IReadOnlyList<FolderItem> Folders => _items
        .Where(i => i.IsFolder)
        .Select(i => i.Folder!)
        .ToList();

    public int PageCount => Math.Max(1, (_filteredItems.Count + ItemsPerPage - 1) / ItemsPerPage);

    public string SearchText
    {
        get => _searchText;
        set
        {
            string normalized = value ?? string.Empty;
            if (_searchText == normalized) return;
            _searchText = normalized;
            _currentPage = 0;
            RebuildFilteredItems();
            PreloadVisiblePageIcons(0);
            SearchChanged?.Invoke();
            ItemsChanged?.Invoke();
        }
    }

    public int CurrentPage
    {
        get => _currentPage;
        set
        {
            int clamped = Math.Clamp(value, 0, Math.Max(0, PageCount - 1));
            if (_currentPage == clamped) return;
            _currentPage = clamped;
            PreloadVisiblePageIcons(_currentPage);
            CurrentPageChanged?.Invoke(_currentPage);
        }
    }

    public FolderItem? OpenFolder
    {
        get => _openFolder;
        set
        {
            if (ReferenceEquals(_openFolder, value)) return;
            _openFolder = value;
            OpenFolderChanged?.Invoke(_openFolder);
        }
    }

    public bool IsSettingsOpen
    {
        get => _isSettingsOpen;
        set
        {
            if (_isSettingsOpen == value) return;
            _isSettingsOpen = value;
            OverlayStateChanged?.Invoke();
        }
    }

    public bool IsWelcomeOpen
    {
        get => _isWelcomeOpen;
        set
        {
            if (_isWelcomeOpen == value) return;
            _isWelcomeOpen = value;
            OverlayStateChanged?.Invoke();
        }
    }

    public event Action? ItemsChanged;
    public event Action<int>? CurrentPageChanged;
    public event Action? SearchChanged;
    public event Action<FolderItem?>? OpenFolderChanged;
    public event Action? OverlayStateChanged;
    public event Action? SettingsChanged;
    public event Action<bool>? WindowModeChanged;
    public event Action? BackdropSettingsChanged;
    public event Action? HotkeySettingsChanged;
    public event Action<bool>? TrayVisibilityChanged;
    public event Action<AppItem>? IconReady;

    public LaunchpadStore(DispatcherQueue dispatcher)
    {
        _dispatcher = dispatcher;
        _persistence = new PersistenceService();
        _scanner = new StartMenuScanner();
        _iconCache = new IconCacheService(_persistence.IconCacheDirectory);

        Settings = _persistence.LoadSettings();

        // Populate native Start Menu + shell:AppsFolder defaults on first run
        if (Settings.DefaultScanFolders.Count == 0 && Settings.CustomScanFolders.Count == 0)
        {
            Settings.DefaultScanFolders = StartMenuScanner.GetSystemDefaultScanFolders();
            Settings.HasMigratedAppsFolderDefault = true;
        }
        else if (!Settings.HasMigratedAppsFolderDefault)
        {
            // One-time upgrade migration so existing installations scan Microsoft Store / UWP / MSIX apps by default,
            // while still allowing the user to remove or toggle shell:AppsFolder in Settings at any time.
            if (!IsAppsFolderScanEnabled)
            {
                Settings.DefaultScanFolders.Add(StartMenuScanner.ShellAppsFolderToken);
            }
            Settings.HasMigratedAppsFolderDefault = true;
            SaveSettings();
        }

        // Sync startup registry state cleanly
        Settings.LaunchAtStartup = StartupService.IsEnabled();

        foreach (var id in Settings.HiddenAppIds)
        {
            _hiddenIds.Add(id);
        }

        LocalizationService.Instance.SetLanguage(Settings.Language, notify: false);

        _scanner.FoldersChanged += () =>
        {
            _dispatcher.TryEnqueue(() => _ = ScanApplicationsAsync());
        };
    }

    public async Task InitializeAsync()
    {
        UpdateFolderWatchers();
        await ScanApplicationsAsync();

        if (!Settings.HasSeenWelcome)
        {
            Settings.HasSeenWelcome = true;
            SaveSettings();
            IsWelcomeOpen = true;
        }
    }

    public async Task ScanApplicationsAsync()
    {
        if (_isScanning || _disposed) return;
        _isScanning = true;

        try
        {
            var defaultDirs = Settings.DefaultScanFolders.ToList();
            var customDirs = Settings.CustomScanFolders.ToList();
            bool filterNoise = Settings.FilterSystemNoise;

            var scanned = await Task.Run(() => _scanner.Scan(defaultDirs, customDirs, filterNoise));

            // Attach already-cached disk icon paths immediately
            foreach (var app in scanned)
            {
                _iconCache.TryGetExistingIconPath(app);
            }

            _allScannedApps = scanned;

            if (_items.Count == 0)
            {
                var savedLayout = _persistence.LoadLayout();
                ApplyLayoutSnapshot(savedLayout, scanned);
            }
            else
            {
                // Live rescan: preserve current in-memory layout snapshot while merging newly installed/removed apps
                var currentSnapshot = BuildLayoutSnapshot();
                ApplyLayoutSnapshot(currentSnapshot, scanned);
            }

            // Lazily preload only icons visible on current + adjacent pages to minimize startup CPU/RAM
            PreloadVisiblePageIcons(_currentPage);
        }
        finally
        {
            _isScanning = false;
        }
    }

    private void ApplyLayoutSnapshot(LayoutSnapshot? snapshot, List<AppItem> scanned)
    {
        var visibleAppMap = new Dictionary<string, AppItem>(StringComparer.OrdinalIgnoreCase);
        foreach (var app in scanned)
        {
            if (!_hiddenIds.Contains(app.Id))
            {
                visibleAppMap[app.Id] = app;
            }
        }

        var placedAppIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var reconstructed = new List<LaunchpadItem>();

        if (snapshot is not null && snapshot.Slots.Count > 0)
        {
            int maxPage = snapshot.Slots.Max(s => Math.Max(0, s.PageIndex));
            var pageBuckets = new List<LaunchpadItem[]>();
            for (int p = 0; p <= maxPage; p++)
            {
                var arr = new LaunchpadItem[ItemsPerPage];
                for (int i = 0; i < ItemsPerPage; i++) arr[i] = LaunchpadItem.CreateEmpty($"slot_{p}_{i}");
                pageBuckets.Add(arr);
            }

            foreach (var slot in snapshot.Slots.OrderBy(s => s.PageIndex).ThenBy(s => s.Position))
            {
                if (slot.PageIndex < 0 || slot.PageIndex >= pageBuckets.Count) continue;
                if (slot.Position < 0 || slot.Position >= ItemsPerPage) continue;

                if (slot.Kind == "app" && !string.IsNullOrEmpty(slot.AppId))
                {
                    if (visibleAppMap.TryGetValue(slot.AppId, out var app) && placedAppIds.Add(app.Id))
                    {
                        pageBuckets[slot.PageIndex][slot.Position] = LaunchpadItem.FromApp(app);
                    }
                }
                else if (slot.Kind == "folder" && slot.FolderAppIds is { Count: > 0 })
                {
                    var folderApps = new List<AppItem>();
                    foreach (var appId in slot.FolderAppIds)
                    {
                        if (visibleAppMap.TryGetValue(appId, out var app) && placedAppIds.Add(app.Id))
                        {
                            folderApps.Add(app);
                        }
                    }

                    if (folderApps.Count > 0)
                    {
                        var folder = new FolderItem
                        {
                            Id = string.IsNullOrWhiteSpace(slot.FolderId) ? Guid.NewGuid().ToString("N") : slot.FolderId,
                            Name = string.IsNullOrWhiteSpace(slot.FolderName)
                                ? LocalizationService.Instance["UntitledFolder"]
                                : slot.FolderName,
                            Apps = folderApps
                        };
                        pageBuckets[slot.PageIndex][slot.Position] = LaunchpadItem.FromFolder(folder);
                    }
                }
            }

            // Compact within each page and discard completely empty pages
            foreach (var bucket in pageBuckets)
            {
                var nonEmpty = bucket.Where(x => !x.IsEmpty).ToList();
                if (nonEmpty.Count == 0) continue;

                reconstructed.AddRange(nonEmpty);
                // Pad intermediate pages to ItemsPerPage so user's deliberate page breaks stay intact
                while (reconstructed.Count % ItemsPerPage != 0)
                {
                    reconstructed.Add(LaunchpadItem.CreateEmpty());
                }
            }

            // Strip trailing empty padding from the very last page
            TrimTrailingEmptySlots(reconstructed);
        }

        // Append newly discovered apps (not in saved layout)
        var unplaced = visibleAppMap.Values
            .Where(a => !placedAppIds.Contains(a.Id))
            .OrderBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();

        foreach (var app in unplaced)
        {
            reconstructed.Add(LaunchpadItem.FromApp(app));
        }

        _items = reconstructed;
        NormalizePagesAndSyncOpenFolder();
        _searchService.RebuildIndex(_allScannedApps, Folders);
        RebuildFilteredItems();
        SaveLayout();
        ItemsChanged?.Invoke();
    }

    public void PreloadVisiblePageIcons(int centerPage)
    {
        var appsToLoad = new List<AppItem>();
        int startPage = Math.Max(0, centerPage - 1);
        int endPage = Math.Min(PageCount - 1, centerPage + 1);
        for (int p = startPage; p <= endPage; p++)
        {
            foreach (var item in GetPageSlice(p))
            {
                if (item.IsApp && item.App is not null)
                {
                    appsToLoad.Add(item.App);
                }
                else if (item.IsFolder && item.Folder is not null)
                {
                    for (int i = 0; i < Math.Min(4, item.Folder.Apps.Count); i++)
                    {
                        appsToLoad.Add(item.Folder.Apps[i]);
                    }
                }
            }
        }
        if (appsToLoad.Count > 0)
        {
            _iconCache.PreloadIcons(appsToLoad, _dispatcher, app => IconReady?.Invoke(app));
        }
    }

    public void PreloadFolderIcons(FolderItem folder)
    {
        if (folder.Apps.Count > 0)
        {
            _iconCache.PreloadIcons(folder.Apps, _dispatcher, app => IconReady?.Invoke(app));
        }
    }

    public List<LaunchpadItem> GetPageSlice(int pageIndex)
    {
        int start = pageIndex * ItemsPerPage;
        if (start < 0 || start >= _filteredItems.Count) return [];
        int count = Math.Min(ItemsPerPage, _filteredItems.Count - start);
        return _filteredItems.GetRange(start, count);
    }

    public void ReorderWithinPage(LaunchpadItem item, int targetGlobalIndex)
    {
        if (!string.IsNullOrEmpty(_searchText)) return;
        int sourceIndex = _items.IndexOf(item);
        if (sourceIndex < 0) return;

        int page = sourceIndex / ItemsPerPage;
        int pageStart = page * ItemsPerPage;
        int pageEnd = Math.Min(pageStart + ItemsPerPage, _items.Count);

        int clampedTarget = Math.Clamp(targetGlobalIndex, pageStart, pageEnd - 1);
        if (clampedTarget == sourceIndex) return;

        // Extract non-empty items on this page so empty padding doesn't create awkward gaps
        var pageItems = _items.GetRange(pageStart, pageEnd - pageStart);
        int localFrom = sourceIndex - pageStart;
        int localTo = clampedTarget - pageStart;

        var moving = pageItems[localFrom];
        pageItems.RemoveAt(localFrom);
        localTo = Math.Clamp(localTo, 0, pageItems.Count);
        pageItems.Insert(localTo, moving);

        // Compact non-empty items to the front of the page
        var compacted = pageItems.Where(x => !x.IsEmpty).ToList();
        bool isLastPage = pageEnd >= _items.Count;
        if (!isLastPage)
        {
            while (compacted.Count < ItemsPerPage) compacted.Add(LaunchpadItem.CreateEmpty());
        }

        _items.RemoveRange(pageStart, pageEnd - pageStart);
        _items.InsertRange(pageStart, compacted);

        NormalizePagesAndSyncOpenFolder();
        RebuildFilteredItems();
        SaveLayout();
        ItemsChanged?.Invoke();
    }

    public void MoveItemAcrossPages(LaunchpadItem item, int targetGlobalIndex)
    {
        if (!string.IsNullOrEmpty(_searchText)) return;
        int sourceIndex = _items.IndexOf(item);
        if (sourceIndex < 0) return;

        int sourcePage = sourceIndex / ItemsPerPage;
        int targetPage = Math.Max(0, targetGlobalIndex / ItemsPerPage);

        if (sourcePage == targetPage)
        {
            ReorderWithinPage(item, targetGlobalIndex);
            return;
        }

        // Convert to page lists
        var pages = SplitIntoCleanPages(_items);
        while (pages.Count <= targetPage)
        {
            pages.Add([]);
        }

        // Remove from source page
        if (sourcePage < pages.Count)
        {
            pages[sourcePage].Remove(item);
        }

        // Insert into target page at local slot
        int localTarget = Math.Clamp(targetGlobalIndex - targetPage * ItemsPerPage, 0, pages[targetPage].Count);
        pages[targetPage].Insert(localTarget, item);

        // Cascade overflow forward cleanly (macOS Launchpad style)
        for (int p = targetPage; p < pages.Count; p++)
        {
            while (pages[p].Count > ItemsPerPage)
            {
                var overflow = pages[p][^1];
                pages[p].RemoveAt(pages[p].Count - 1);
                if (p + 1 >= pages.Count)
                {
                    pages.Add([]);
                }
                pages[p + 1].Insert(0, overflow);
            }
        }

        // Remove empty pages
        pages.RemoveAll(p => p.Count == 0);

        _items = FlattenCleanPages(pages);
        NormalizePagesAndSyncOpenFolder();
        RebuildFilteredItems();
        CurrentPage = Math.Clamp(targetPage, 0, PageCount - 1);
        SaveLayout();
        ItemsChanged?.Invoke();
    }

    public bool EnsureExtraPageForDrag()
    {
        if (!string.IsNullOrEmpty(_searchText)) return false;
        var pages = SplitIntoCleanPages(_items);
        // Only add a blank page if the last page actually has items (avoid infinite empty pages)
        if (pages.Count == 0 || pages[^1].Count == 0) return false;

        // Pad last page to full 35 slots + add 1 placeholder slot on the new page
        while (_items.Count % ItemsPerPage != 0)
        {
            _items.Add(LaunchpadItem.CreateEmpty());
        }
        _items.Add(LaunchpadItem.CreateEmpty("drag_new_page"));
        RebuildFilteredItems();
        ItemsChanged?.Invoke();
        return true;
    }

    public void CleanupTrailingEmptyPages()
    {
        NormalizePagesAndSyncOpenFolder();
        RebuildFilteredItems();
        if (_currentPage >= PageCount)
        {
            CurrentPage = Math.Max(0, PageCount - 1);
        }
        ItemsChanged?.Invoke();
    }

    public FolderItem? CreateFolder(AppItem draggedApp, AppItem targetApp)
    {
        if (draggedApp.Equals(targetApp)) return null;

        int targetIdx = _items.FindIndex(i => i.IsApp && i.App!.Equals(targetApp));
        if (targetIdx < 0) return null;

        var folder = new FolderItem
        {
            Name = LocalizationService.Instance["UntitledFolder"],
            Apps = [targetApp, draggedApp]
        };

        // Replace target app with the new folder
        _items[targetIdx] = LaunchpadItem.FromFolder(folder);

        // Remove dragged app from its previous top-level slot (or any folder)
        int dragIdx = _items.FindIndex(i => i.IsApp && i.App!.Equals(draggedApp));
        if (dragIdx >= 0)
        {
            _items[dragIdx] = LaunchpadItem.CreateEmpty();
        }

        NormalizePagesAndSyncOpenFolder();
        _searchService.RebuildIndex(_allScannedApps, Folders);
        RebuildFilteredItems();
        SaveLayout();
        ItemsChanged?.Invoke();
        return folder;
    }

    /// <summary>
    /// Creates a new folder at targetApp's grid slot containing targetApp while keeping draggedApp detached
    /// under the cursor so the folder can spring open immediately for continuous drag-inside placement!
    /// </summary>
    public FolderItem? CreateFolderForSpringOpenDrag(AppItem draggedApp, AppItem targetApp)
    {
        if (draggedApp.Equals(targetApp)) return null;

        int targetIdx = _items.FindIndex(i => i.IsApp && i.App!.Equals(targetApp));
        if (targetIdx < 0) return null;

        var folder = new FolderItem
        {
            Name = LocalizationService.Instance["UntitledFolder"],
            Apps = [targetApp]
        };

        _items[targetIdx] = LaunchpadItem.FromFolder(folder);

        int dragIdx = _items.FindIndex(i => i.IsApp && i.App!.Equals(draggedApp));
        if (dragIdx >= 0)
        {
            _items[dragIdx] = LaunchpadItem.CreateEmpty();
        }

        NormalizePagesAndSyncOpenFolder();
        RebuildFilteredItems();
        ItemsChanged?.Invoke();
        return folder;
    }

    /// <summary>
    /// Unwraps a temporary single-app spring-created folder back into its original app icon if the user
    /// drags the incoming app right back out without dropping it inside.
    /// </summary>
    public void DissolveSingleAppFolder(FolderItem folder)
    {
        if (folder.Apps.Count != 1) return;
        int folderIdx = _items.FindIndex(i => i.IsFolder && i.Folder!.Equals(folder));
        if (folderIdx < 0) return;

        if (ReferenceEquals(_openFolder, folder))
        {
            OpenFolder = null;
        }

        _items[folderIdx] = LaunchpadItem.FromApp(folder.Apps[0]);
        NormalizePagesAndSyncOpenFolder();
        RebuildFilteredItems();
        SaveLayout();
        ItemsChanged?.Invoke();
    }

    public void AddAppToFolder(AppItem app, FolderItem folder)
    {
        if (folder.Apps.Any(a => a.Equals(app))) return;

        // Remove from top-level if present
        int topIdx = _items.FindIndex(i => i.IsApp && i.App!.Equals(app));
        if (topIdx >= 0)
        {
            _items[topIdx] = LaunchpadItem.CreateEmpty();
        }

        // Remove from any other folder if present
        foreach (var item in _items)
        {
            if (item.IsFolder && !item.Folder!.Equals(folder))
            {
                item.Folder.Apps.RemoveAll(a => a.Equals(app));
            }
        }

        folder.Apps.Add(app);
        NormalizePagesAndSyncOpenFolder();
        RebuildFilteredItems();
        SaveLayout();
        ItemsChanged?.Invoke();
    }

    public void RemoveAppFromFolder(AppItem app, FolderItem folder, int? insertGlobalIndex = null)
    {
        if (!folder.Apps.Remove(app)) return;

        int folderIndex = _items.FindIndex(i => i.IsFolder && i.Folder!.Equals(folder));
        bool folderEmptied = folder.Apps.Count == 0;

        if (folderEmptied && folderIndex >= 0)
        {
            _items[folderIndex] = LaunchpadItem.FromApp(app);
        }
        else
        {
            var pages = SplitIntoCleanPages(_items);
            int targetPage = insertGlobalIndex.HasValue
                ? Math.Clamp(insertGlobalIndex.Value / ItemsPerPage, 0, Math.Max(0, pages.Count - 1))
                : (folderIndex >= 0 ? folderIndex / ItemsPerPage : _currentPage);

            while (pages.Count <= targetPage) pages.Add([]);

            int localPos = insertGlobalIndex.HasValue
                ? Math.Clamp(insertGlobalIndex.Value - targetPage * ItemsPerPage, 0, pages[targetPage].Count)
                : pages[targetPage].Count;

            pages[targetPage].Insert(localPos, LaunchpadItem.FromApp(app));

            // Cascade if page exceeds 35
            for (int p = targetPage; p < pages.Count; p++)
            {
                while (pages[p].Count > ItemsPerPage)
                {
                    var overflow = pages[p][^1];
                    pages[p].RemoveAt(pages[p].Count - 1);
                    if (p + 1 >= pages.Count) pages.Add([]);
                    pages[p + 1].Insert(0, overflow);
                }
            }

            _items = FlattenCleanPages(pages);
        }

        if (folderEmptied && ReferenceEquals(_openFolder, folder))
        {
            OpenFolder = null;
        }

        NormalizePagesAndSyncOpenFolder();
        RebuildFilteredItems();
        SaveLayout();
        ItemsChanged?.Invoke();
    }

    /// <summary>
    /// Removes an app from a folder while the user continues dragging it across the outer Launchpad grid.
    /// Does not place the app into a grid slot until InsertDetachedApp / CreateFolder / AddAppToFolder is called on drop.
    /// </summary>
    public void DetachAppFromFolderForDrag(AppItem app, FolderItem folder)
    {
        if (!folder.Apps.Remove(app)) return;

        if (folder.Apps.Count == 0)
        {
            int folderIndex = _items.FindIndex(i => i.IsFolder && i.Folder!.Equals(folder));
            if (folderIndex >= 0)
            {
                _items[folderIndex] = LaunchpadItem.CreateEmpty();
            }
            if (ReferenceEquals(_openFolder, folder))
            {
                OpenFolder = null;
            }
        }

        NormalizePagesAndSyncOpenFolder();
        RebuildFilteredItems();
        ItemsChanged?.Invoke();
    }

    /// <summary>
    /// Removes an app from the top-level grid when handed off via 2-second folder spring-open.
    /// </summary>
    public void DetachAppFromGridForDrag(AppItem app)
    {
        int topIdx = _items.FindIndex(i => i.IsApp && i.App!.Equals(app));
        if (topIdx >= 0)
        {
            _items[topIdx] = LaunchpadItem.CreateEmpty();
            NormalizePagesAndSyncOpenFolder();
            RebuildFilteredItems();
            ItemsChanged?.Invoke();
        }
    }

    /// <summary>
    /// Inserts a detached dragged app at an exact target page/slot (with cascade if the target page is full).
    /// </summary>
    public void InsertDetachedApp(AppItem app, int targetGlobalIndex)
    {
        // Guard against duplicates
        if (_items.Any(i => i.IsApp && i.App!.Equals(app)))
        {
            MoveItemAcrossPages(LaunchpadItem.FromApp(app), targetGlobalIndex);
            return;
        }

        var pages = SplitIntoCleanPages(_items);
        int targetPage = Math.Max(0, targetGlobalIndex / ItemsPerPage);
        while (pages.Count <= targetPage) pages.Add([]);

        int localPos = Math.Clamp(targetGlobalIndex - targetPage * ItemsPerPage, 0, pages[targetPage].Count);
        pages[targetPage].Insert(localPos, LaunchpadItem.FromApp(app));

        for (int p = targetPage; p < pages.Count; p++)
        {
            while (pages[p].Count > ItemsPerPage)
            {
                var overflow = pages[p][^1];
                pages[p].RemoveAt(pages[p].Count - 1);
                if (p + 1 >= pages.Count) pages.Add([]);
                pages[p + 1].Insert(0, overflow);
            }
        }

        pages.RemoveAll(p => p.Count == 0);
        _items = FlattenCleanPages(pages);
        NormalizePagesAndSyncOpenFolder();
        RebuildFilteredItems();
        CurrentPage = Math.Clamp(targetPage, 0, PageCount - 1);
        SaveLayout();
        ItemsChanged?.Invoke();
    }

    /// <summary>
    /// Inserts a detached dragged app into a folder at a specific index.
    /// </summary>
    public void InsertDetachedAppIntoFolder(AppItem app, FolderItem folder, int insertIndex)
    {
        // Remove if already present anywhere
        folder.Apps.RemoveAll(a => a.Equals(app));
        int topIdx = _items.FindIndex(i => i.IsApp && i.App!.Equals(app));
        if (topIdx >= 0) _items[topIdx] = LaunchpadItem.CreateEmpty();

        int clamped = Math.Clamp(insertIndex, 0, folder.Apps.Count);
        folder.Apps.Insert(clamped, app);

        NormalizePagesAndSyncOpenFolder();
        RebuildFilteredItems();
        SaveLayout();
        ItemsChanged?.Invoke();
    }

    public void ReorderAppsInFolder(FolderItem folder, int fromIndex, int toIndex)
    {
        if (fromIndex < 0 || fromIndex >= folder.Apps.Count) return;
        toIndex = Math.Clamp(toIndex, 0, folder.Apps.Count - 1);
        if (fromIndex == toIndex) return;

        var app = folder.Apps[fromIndex];
        folder.Apps.RemoveAt(fromIndex);
        folder.Apps.Insert(toIndex, app);

        SaveLayout();
        ItemsChanged?.Invoke();
    }

    public void RenameFolder(FolderItem folder, string newName)
    {
        string trimmed = newName.Trim();
        if (string.IsNullOrEmpty(trimmed) || folder.Name == trimmed) return;

        folder.Name = trimmed;
        _searchService.RebuildIndex(_allScannedApps, Folders);
        SaveLayout();
        ItemsChanged?.Invoke();
    }

    public void DisbandFolder(FolderItem folder)
    {
        int folderIdx = _items.FindIndex(i => i.IsFolder && i.Folder!.Equals(folder));
        if (folderIdx < 0) return;

        if (ReferenceEquals(_openFolder, folder))
        {
            OpenFolder = null;
        }

        var pages = SplitIntoCleanPages(_items);
        int pageIdx = folderIdx / ItemsPerPage;
        if (pageIdx < pages.Count)
        {
            int localIdx = pages[pageIdx].FindIndex(i => i.IsFolder && i.Folder!.Equals(folder));
            if (localIdx >= 0)
            {
                pages[pageIdx].RemoveAt(localIdx);
                var released = folder.Apps.Select(LaunchpadItem.FromApp).ToList();
                pages[pageIdx].InsertRange(localIdx, released);

                // Cascade overflow
                for (int p = pageIdx; p < pages.Count; p++)
                {
                    while (pages[p].Count > ItemsPerPage)
                    {
                        var overflow = pages[p][^1];
                        pages[p].RemoveAt(pages[p].Count - 1);
                        if (p + 1 >= pages.Count) pages.Add([]);
                        pages[p + 1].Insert(0, overflow);
                    }
                }
            }
        }

        _items = FlattenCleanPages(pages);
        NormalizePagesAndSyncOpenFolder();
        RebuildFilteredItems();
        SaveLayout();
        ItemsChanged?.Invoke();
    }

    public bool IsAppHidden(string appId) => _hiddenIds.Contains(appId);

    public void SetAppHidden(AppItem app, bool hidden)
    {
        bool changed = hidden ? _hiddenIds.Add(app.Id) : _hiddenIds.Remove(app.Id);
        if (!changed) return;

        Settings.HiddenAppIds = _hiddenIds.ToList();
        SaveSettings();

        var snapshot = BuildLayoutSnapshot();
        ApplyLayoutSnapshot(snapshot, _allScannedApps);
        SettingsChanged?.Invoke();
    }

    public void ClearAllHiddenApps()
    {
        if (_hiddenIds.Count == 0) return;
        _hiddenIds.Clear();
        Settings.HiddenAppIds.Clear();
        SaveSettings();

        var snapshot = BuildLayoutSnapshot();
        ApplyLayoutSnapshot(snapshot, _allScannedApps);
        SettingsChanged?.Invoke();
    }

    public void ResetLayout()
    {
        OpenFolder = null;
        _items.Clear();
        _currentPage = 0;

        try
        {
            if (File.Exists(_persistence.LayoutPath))
            {
                File.Delete(_persistence.LayoutPath);
            }
        }
        catch { }

        ApplyLayoutSnapshot(null, _allScannedApps);
        CurrentPageChanged?.Invoke(0);
    }

    // Settings mutators
    public void SetFullscreenMode(bool isFullscreen)
    {
        if (Settings.IsFullscreenMode == isFullscreen) return;
        Settings.IsFullscreenMode = isFullscreen;
        SaveSettings();
        WindowModeChanged?.Invoke(isFullscreen);
        SettingsChanged?.Invoke();
        ItemsChanged?.Invoke();
    }

    public void SetShowAppName(bool show)
    {
        if (Settings.ShowAppNameBelowIcon == show) return;
        Settings.ShowAppNameBelowIcon = show;
        SaveSettings();
        SettingsChanged?.Invoke();
        ItemsChanged?.Invoke();
    }

    public void SetBackdropStyle(BackdropStyle style)
    {
        if (Settings.BackdropStyle == style) return;
        Settings.BackdropStyle = style;
        SaveSettings();
        BackdropSettingsChanged?.Invoke();
        SettingsChanged?.Invoke();
    }

    public void SetTheme(AppThemePreference theme)
    {
        if (Settings.Theme == theme) return;
        Settings.Theme = theme;
        SaveSettings();
        BackdropSettingsChanged?.Invoke();
        SettingsChanged?.Invoke();
    }

    public void SetMaterialOpacity(double opacity)
    {
        double clamped = Math.Clamp(opacity, 0.1, 1.0);
        if (Math.Abs(Settings.MaterialOpacity - clamped) < 0.005) return;
        Settings.MaterialOpacity = clamped;
        SaveSettings();
        BackdropSettingsChanged?.Invoke();
    }

    public void SetIconScale(double scale)
    {
        double clamped = Math.Clamp(scale, 0.4, 1.2);
        if (Math.Abs(Settings.IconScale - clamped) < 0.005) return;
        Settings.IconScale = clamped;
        SaveSettings();
        ItemsChanged?.Invoke();
    }

    public void SetScrollSensitivity(double sensitivity)
    {
        double clamped = Math.Clamp(sensitivity, 0.1, 1.0);
        if (Math.Abs(Settings.ScrollSensitivity - clamped) < 0.005) return;
        Settings.ScrollSensitivity = clamped;
        SaveSettings();
    }

    public void SetHotkey(HotkeyPreset preset)
    {
        Settings.Hotkey = preset;
        Settings.CustomHotkey = HotKeyShortcut.FromLegacyPreset(preset);
        Settings.HasConfiguredCustomHotkey = true;
        SaveSettings();
        HotkeySettingsChanged?.Invoke();
        SettingsChanged?.Invoke();
    }

    public void SetCustomHotkey(HotKeyShortcut? shortcut)
    {
        Settings.CustomHotkey = shortcut?.Clone();
        Settings.HasConfiguredCustomHotkey = true;
        if (shortcut is null)
        {
            Settings.Hotkey = HotkeyPreset.Disabled;
        }
        SaveSettings();
        HotkeySettingsChanged?.Invoke();
        SettingsChanged?.Invoke();
    }

    public void SetShowTrayIcon(bool show)
    {
        if (Settings.ShowTrayIcon == show) return;
        Settings.ShowTrayIcon = show;
        SaveSettings();
        TrayVisibilityChanged?.Invoke(show);
        SettingsChanged?.Invoke();
    }

    public void SetStartInBackground(bool silent)
    {
        if (Settings.StartInBackground == silent) return;
        Settings.StartInBackground = silent;
        SaveSettings();
        SettingsChanged?.Invoke();
    }

    public void SetLaunchAtStartup(bool enable)
    {
        if (StartupService.SetEnabled(enable))
        {
            Settings.LaunchAtStartup = enable;
            SaveSettings();
            SettingsChanged?.Invoke();
        }
    }

    public void SetLanguage(AppLanguagePreference lang)
    {
        if (Settings.Language == lang) return;
        Settings.Language = lang;
        SaveSettings();
        LocalizationService.Instance.SetLanguage(lang, notify: true);
        SettingsChanged?.Invoke();
    }

    public void SetFilterSystemNoise(bool filter)
    {
        if (Settings.FilterSystemNoise == filter) return;
        Settings.FilterSystemNoise = filter;
        SaveSettings();
        SettingsChanged?.Invoke();
        _ = ScanApplicationsAsync();
    }

    public bool IsAppsFolderScanEnabled =>
        Settings.DefaultScanFolders.Any(StartMenuScanner.IsShellAppsFolderPath) ||
        Settings.CustomScanFolders.Any(StartMenuScanner.IsShellAppsFolderPath);

    public void SetAppsFolderScanEnabled(bool enabled)
    {
        if (IsAppsFolderScanEnabled == enabled) return;

        if (enabled)
        {
            Settings.DefaultScanFolders.Add(StartMenuScanner.ShellAppsFolderToken);
        }
        else
        {
            Settings.DefaultScanFolders.RemoveAll(StartMenuScanner.IsShellAppsFolderPath);
            Settings.CustomScanFolders.RemoveAll(StartMenuScanner.IsShellAppsFolderPath);
        }

        Settings.HasMigratedAppsFolderDefault = true;
        SaveSettings();
        UpdateFolderWatchers();
        SettingsChanged?.Invoke();
        _ = ScanApplicationsAsync();
    }

    public void AddCustomScanFolder(string folderPath)
    {
        if (StartMenuScanner.IsShellAppsFolderPath(folderPath))
        {
            SetAppsFolderScanEnabled(true);
            return;
        }
        if (string.IsNullOrWhiteSpace(folderPath) || !Directory.Exists(folderPath)) return;
        if (Settings.DefaultScanFolders.Contains(folderPath, StringComparer.OrdinalIgnoreCase) ||
            Settings.CustomScanFolders.Contains(folderPath, StringComparer.OrdinalIgnoreCase))
        {
            return;
        }

        Settings.CustomScanFolders.Add(folderPath);
        SaveSettings();
        UpdateFolderWatchers();
        SettingsChanged?.Invoke();
        _ = ScanApplicationsAsync();
    }

    public void RemoveScanFolder(string folderPath, bool isDefault)
    {
        var list = isDefault ? Settings.DefaultScanFolders : Settings.CustomScanFolders;
        int removed = list.RemoveAll(p => p.Equals(folderPath, StringComparison.OrdinalIgnoreCase));
        if (removed == 0) return;

        if (StartMenuScanner.IsShellAppsFolderPath(folderPath))
        {
            Settings.HasMigratedAppsFolderDefault = true;
        }

        SaveSettings();
        UpdateFolderWatchers();
        SettingsChanged?.Invoke();
        _ = ScanApplicationsAsync();
    }

    public void ResetScanFoldersToDefault()
    {
        _ = ResetScanFoldersToDefaultAsync();
    }

    public Task ResetScanFoldersToDefaultAsync()
    {
        Settings.DefaultScanFolders = StartMenuScanner.GetSystemDefaultScanFolders();
        Settings.CustomScanFolders.Clear();
        Settings.HasMigratedAppsFolderDefault = true;
        SaveSettings();
        UpdateFolderWatchers();
        SettingsChanged?.Invoke();
        return ScanApplicationsAsync();
    }

    public void SaveWindowSize(double widthDip, double heightDip)
    {
        if (widthDip < 700 || heightDip < 500) return;
        Settings.SavedWindowWidth = Math.Round(widthDip);
        Settings.SavedWindowHeight = Math.Round(heightDip);
        SaveSettings();
    }

    public void ExportBackup(string filePath)
    {
        _persistence.ExportToFile(filePath, Settings, BuildLayoutSnapshot());
    }

    public async Task<bool> ImportBackupAsync(string filePath)
    {
        var bundle = _persistence.ImportFromFile(filePath);
        if (bundle is null) return false;

        bool modeChanged = Settings.IsFullscreenMode != bundle.Settings.IsFullscreenMode;
        Settings = bundle.Settings.Clone();
        if (Settings.DefaultScanFolders.Count == 0 && Settings.CustomScanFolders.Count == 0)
        {
            Settings.DefaultScanFolders = StartMenuScanner.GetSystemDefaultScanFolders();
        }

        _hiddenIds.Clear();
        foreach (var id in Settings.HiddenAppIds) _hiddenIds.Add(id);

        SaveSettings();
        _persistence.SaveLayout(bundle.Layout);
        LocalizationService.Instance.SetLanguage(Settings.Language, notify: true);
        UpdateFolderWatchers();

        _items.Clear();
        await ScanApplicationsAsync();

        if (modeChanged) WindowModeChanged?.Invoke(Settings.IsFullscreenMode);
        BackdropSettingsChanged?.Invoke();
        HotkeySettingsChanged?.Invoke();
        TrayVisibilityChanged?.Invoke(Settings.ShowTrayIcon);
        SettingsChanged?.Invoke();
        return true;
    }

    public static bool LaunchApp(AppItem app, bool runAsAdmin = false)
    {
        try
        {
            if (app.IsPackagedApp)
            {
                string aumid = !string.IsNullOrEmpty(app.TargetPath)
                    ? app.TargetPath
                    : app.FilePath.Replace($"{StartMenuScanner.ShellAppsFolderToken}\\", string.Empty, StringComparison.OrdinalIgnoreCase);

                Process.Start(new ProcessStartInfo
                {
                    FileName = "explorer.exe",
                    Arguments = $"{StartMenuScanner.ShellAppsFolderToken}\\{aumid}",
                    UseShellExecute = true
                });
                return true;
            }

            var psi = new ProcessStartInfo
            {
                FileName = runAsAdmin && !string.IsNullOrEmpty(app.TargetPath) && File.Exists(app.TargetPath)
                    ? app.TargetPath
                    : app.FilePath,
                Arguments = runAsAdmin && !string.IsNullOrEmpty(app.TargetPath) ? app.Arguments : string.Empty,
                UseShellExecute = true
            };

            if (runAsAdmin)
            {
                psi.Verb = "runas";
            }

            Process.Start(psi);
            return true;
        }
        catch
        {
            return false;
        }
    }

    public static void OpenFileLocation(AppItem app)
    {
        try
        {
            string target = !string.IsNullOrEmpty(app.TargetPath) && File.Exists(app.TargetPath)
                ? app.TargetPath
                : app.FilePath;

            if (File.Exists(target))
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = "explorer.exe",
                    Arguments = $"/select,\"{target}\"",
                    UseShellExecute = true
                });
            }
        }
        catch { }
    }

    public void SaveSettings() => _persistence.SaveSettings(Settings);

    public void SaveLayout() => _persistence.SaveLayout(BuildLayoutSnapshot());

    private LayoutSnapshot BuildLayoutSnapshot()
    {
        var snapshot = new LayoutSnapshot
        {
            SavedAtUtc = DateTime.UtcNow,
            Slots = []
        };

        for (int i = 0; i < _items.Count; i++)
        {
            var item = _items[i];
            if (item.IsEmpty) continue;

            int page = i / ItemsPerPage;
            int pos = i % ItemsPerPage;

            if (item.IsApp)
            {
                snapshot.Slots.Add(new LayoutSlotDto
                {
                    PageIndex = page,
                    Position = pos,
                    Kind = "app",
                    AppId = item.App!.Id
                });
            }
            else if (item.IsFolder)
            {
                snapshot.Slots.Add(new LayoutSlotDto
                {
                    PageIndex = page,
                    Position = pos,
                    Kind = "folder",
                    FolderId = item.Folder!.Id,
                    FolderName = item.Folder.Name,
                    FolderAppIds = item.Folder.Apps.Select(a => a.Id).ToList()
                });
            }
        }

        return snapshot;
    }

    private void RebuildFilteredItems()
    {
        if (string.IsNullOrWhiteSpace(_searchText))
        {
            _filteredItems = [.. _items];
            return;
        }

        _filteredItems = _searchService.Filter(_items, _searchText, _hiddenIds);
    }

    private void NormalizePagesAndSyncOpenFolder()
    {
        // Prune empty folders
        for (int i = 0; i < _items.Count; i++)
        {
            if (_items[i].IsFolder && _items[i].Folder!.Apps.Count == 0)
            {
                if (ReferenceEquals(_openFolder, _items[i].Folder))
                {
                    _openFolder = null;
                    OpenFolderChanged?.Invoke(null);
                }
                _items[i] = LaunchpadItem.CreateEmpty();
            }
        }

        var pages = SplitIntoCleanPages(_items);
        pages.RemoveAll(p => p.Count == 0);
        _items = FlattenCleanPages(pages);

        if (_openFolder is not null && !_items.Any(i => i.IsFolder && i.Folder!.Equals(_openFolder)))
        {
            _openFolder = null;
            OpenFolderChanged?.Invoke(null);
        }
    }

    private static List<List<LaunchpadItem>> SplitIntoCleanPages(List<LaunchpadItem> flat)
    {
        var pages = new List<List<LaunchpadItem>>();
        int totalPages = (flat.Count + ItemsPerPage - 1) / ItemsPerPage;
        for (int p = 0; p < totalPages; p++)
        {
            int start = p * ItemsPerPage;
            int count = Math.Min(ItemsPerPage, flat.Count - start);
            var clean = new List<LaunchpadItem>(ItemsPerPage);
            for (int i = start; i < start + count; i++)
            {
                if (!flat[i].IsEmpty) clean.Add(flat[i]);
            }
            pages.Add(clean);
        }
        return pages;
    }

    private static List<LaunchpadItem> FlattenCleanPages(List<List<LaunchpadItem>> pages)
    {
        var result = new List<LaunchpadItem>();
        for (int p = 0; p < pages.Count; p++)
        {
            result.AddRange(pages[p]);
            bool isLast = p == pages.Count - 1;
            if (!isLast)
            {
                while (result.Count % ItemsPerPage != 0)
                {
                    result.Add(LaunchpadItem.CreateEmpty());
                }
            }
        }
        TrimTrailingEmptySlots(result);
        return result;
    }

    private static void TrimTrailingEmptySlots(List<LaunchpadItem> items)
    {
        while (items.Count > 0 && items[^1].IsEmpty)
        {
            items.RemoveAt(items.Count - 1);
        }
    }

    private void UpdateFolderWatchers()
    {
        var allDirs = Settings.DefaultScanFolders.Concat(Settings.CustomScanFolders);
        _scanner.UpdateWatchers(allDirs);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _scanner.Dispose();
    }
}
