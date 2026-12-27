using System;

namespace LaunchNow.Models;

/// <summary>
/// Represents a discovered Windows application shortcut from the Start Menu or custom folders.
/// </summary>
public sealed class AppItem : IEquatable<AppItem>
{
    /// <summary>
    /// Normalized lowercase full file path of the shortcut (.lnk / .url / .appref-ms / .exe).
    /// Used as the stable unique identifier across sessions.
    /// </summary>
    public required string Id { get; init; }

    /// <summary>
    /// Full file path of the shortcut.
    /// </summary>
    public required string FilePath { get; init; }

    /// <summary>
    /// Localized display name (from Windows Shell IShellItem / desktop.ini).
    /// </summary>
    public required string Name { get; init; }

    /// <summary>
    /// Resolved executable or target path (if .lnk), used for deduplication, search, and Open File Location.
    /// </summary>
    public string TargetPath { get; init; } = string.Empty;

    /// <summary>
    /// Optional shortcut arguments (used for deduplication when two shortcuts launch the same exe with different args).
    /// </summary>
    public string Arguments { get; init; } = string.Empty;

    /// <summary>
    /// Cached high-DPI PNG icon path on disk (populated asynchronously by IconCacheService).
    /// </summary>
    public string? CachedIconPath { get; set; }

    /// <summary>
    /// True when discovered from Windows' virtual shell:AppsFolder (Microsoft Store / UWP / MSIX apps).
    /// </summary>
    public bool IsPackagedApp { get; init; }

    /// <summary>
    /// Last write timestamp in UTC ticks, used to invalidate disk icon cache when an app updates.
    /// </summary>
    public long LastWriteTicks { get; init; }

    public bool Equals(AppItem? other)
        => other is not null && string.Equals(Id, other.Id, StringComparison.OrdinalIgnoreCase);

    public override bool Equals(object? obj) => obj is AppItem other && Equals(other);

    public override int GetHashCode() => StringComparer.OrdinalIgnoreCase.GetHashCode(Id);
}
