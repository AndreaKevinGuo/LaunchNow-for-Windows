using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using LaunchNow.Models;
using LaunchNow.Native;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml.Media.Imaging;

namespace LaunchNow.Services;

/// <summary>
/// Lightweight two-tier icon cache:
/// - Tier 1 (Disk): 128px PNGs in %LocalAppData%\LaunchNow\IconCache keyed by path + timestamp.
/// - Tier 2 (Memory): Bounded UI BitmapImage cache decoded at 112px, trimmable when hidden in background.
/// </summary>
public sealed class IconCacheService
{
    private readonly string _cacheDir;
    private readonly SemaphoreSlim _extractGate = new(4, 4);
    private readonly ConcurrentDictionary<string, Task<string?>> _inFlight = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, BitmapImage> _bitmapCache = new(StringComparer.OrdinalIgnoreCase);
    private const int DecodePixelSize = 88;
    private const int ExtractPixelSize = 96;

    public IconCacheService(string cacheDirectory)
    {
        _cacheDir = cacheDirectory;
        Directory.CreateDirectory(_cacheDir);
    }

    public string GetDiskCachePath(AppItem app)
    {
        string raw = $"{app.Id}|{app.LastWriteTicks}";
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(raw));
        string hex = Convert.ToHexString(hash.AsSpan(0, 10)).ToLowerInvariant();
        return Path.Combine(_cacheDir, $"{hex}.png");
    }

    /// <summary>
    /// Fast path: returns cached PNG path if already extracted on disk.
    /// </summary>
    public string? TryGetExistingIconPath(AppItem app)
    {
        if (!string.IsNullOrEmpty(app.CachedIconPath) && File.Exists(app.CachedIconPath))
        {
            return app.CachedIconPath;
        }

        string candidate = GetDiskCachePath(app);
        if (File.Exists(candidate))
        {
            app.CachedIconPath = candidate;
            return candidate;
        }

        return null;
    }

    /// <summary>
    /// Extracts high-res icon to disk cache asynchronously with bounded concurrency.
    /// </summary>
    public Task<string?> EnsureIconCachedAsync(AppItem app, CancellationToken ct = default)
    {
        string? existing = TryGetExistingIconPath(app);
        if (existing is not null)
        {
            return Task.FromResult<string?>(existing);
        }

        string destPath = GetDiskCachePath(app);
        return _inFlight.GetOrAdd(destPath, _ => ExtractCoreAsync(app, destPath, ct));
    }

    private async Task<string?> ExtractCoreAsync(AppItem app, string destPath, CancellationToken ct)
    {
        try
        {
            await _extractGate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                if (File.Exists(destPath))
                {
                    app.CachedIconPath = destPath;
                    return destPath;
                }

                // Try extracting from shortcut first (respects custom .lnk icon), then resolved target
                bool ok = await ShellInterop.ExtractIconToPngAsync(app.FilePath, destPath, ExtractPixelSize).ConfigureAwait(false);
                if (!ok && !string.IsNullOrEmpty(app.TargetPath) && File.Exists(app.TargetPath))
                {
                    ok = await ShellInterop.ExtractIconToPngAsync(app.TargetPath, destPath, ExtractPixelSize).ConfigureAwait(false);
                }

                if (ok)
                {
                    app.CachedIconPath = destPath;
                    return destPath;
                }

                return null;
            }
            finally
            {
                _extractGate.Release();
            }
        }
        catch
        {
            return null;
        }
        finally
        {
            _inFlight.TryRemove(destPath, out _);
        }
    }

    /// <summary>
    /// Must be called on the UI thread. Returns a memory-cached BitmapImage decoded to crisp tile size.
    /// </summary>
    public BitmapImage? GetOrCreateBitmap(string? pngPath)
    {
        if (string.IsNullOrEmpty(pngPath))
        {
            return null;
        }

        if (_bitmapCache.TryGetValue(pngPath, out var existing))
        {
            return existing;
        }

        if (!File.Exists(pngPath))
        {
            return null;
        }

        try
        {
            var bmp = new BitmapImage
            {
                DecodePixelWidth = DecodePixelSize,
                DecodePixelType = DecodePixelType.Logical
            };
            bmp.UriSource = new Uri(pngPath);
            _bitmapCache[pngPath] = bmp;
            return bmp;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// Preloads icons for a collection of apps in the background and invokes onReady on UI dispatcher per icon.
    /// </summary>
    public void PreloadIcons(IEnumerable<AppItem> apps, DispatcherQueue dispatcher, Action<AppItem>? onIconReady = null)
    {
        var list = new List<AppItem>(apps);
        _ = Task.Run(async () =>
        {
            var tasks = new List<Task>(list.Count);
            foreach (var app in list)
            {
                if (TryGetExistingIconPath(app) is not null) continue;
                tasks.Add(Task.Run(async () =>
                {
                    var path = await EnsureIconCachedAsync(app).ConfigureAwait(false);
                    if (path is not null && onIconReady is not null)
                    {
                        dispatcher.TryEnqueue(() => onIconReady(app));
                    }
                }));
            }
            if (tasks.Count > 0)
            {
                await Task.WhenAll(tasks).ConfigureAwait(false);
            }
        });
    }

    /// <summary>
    /// Clears in-memory BitmapImage references beyond keepPaths when hidden for an extended period.
    /// Returns the number of evicted entries. Disk PNGs remain intact for instant reload on reopen.
    /// </summary>
    public int TrimMemoryCache(HashSet<string>? keepPaths = null)
    {
        if (keepPaths is null || keepPaths.Count == 0)
        {
            int count = _bitmapCache.Count;
            _bitmapCache.Clear();
            return count;
        }

        var toRemove = new List<string>();
        foreach (var key in _bitmapCache.Keys)
        {
            if (!keepPaths.Contains(key)) toRemove.Add(key);
        }
        foreach (var key in toRemove) _bitmapCache.Remove(key);
        return toRemove.Count;
    }
}
