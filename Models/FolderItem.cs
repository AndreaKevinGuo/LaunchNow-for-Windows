using System;
using System.Collections.Generic;

namespace LaunchNow.Models;

/// <summary>
/// Represents a Launchpad folder containing ordered applications.
/// </summary>
public sealed class FolderItem : IEquatable<FolderItem>
{
    public string Id { get; init; } = Guid.NewGuid().ToString("N");

    public string Name { get; set; } = "Untitled";

    public List<AppItem> Apps { get; set; } = [];

    public DateTime CreatedAtUtc { get; init; } = DateTime.UtcNow;

    public bool Equals(FolderItem? other)
        => other is not null && string.Equals(Id, other.Id, StringComparison.Ordinal);

    public override bool Equals(object? obj) => obj is FolderItem other && Equals(other);

    public override int GetHashCode() => StringComparer.Ordinal.GetHashCode(Id);
}
