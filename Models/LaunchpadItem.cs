using System;

namespace LaunchNow.Models;

public enum LaunchpadItemKind
{
    App,
    Folder,
    Empty
}

/// <summary>
/// A top-level slot on a Launchpad page: an App, a Folder, or an Empty placeholder.
/// </summary>
public sealed class LaunchpadItem : IEquatable<LaunchpadItem>
{
    public LaunchpadItemKind Kind { get; }
    public AppItem? App { get; }
    public FolderItem? Folder { get; }
    public string Id { get; }

    private LaunchpadItem(LaunchpadItemKind kind, string id, AppItem? app = null, FolderItem? folder = null)
    {
        Kind = kind;
        Id = id;
        App = app;
        Folder = folder;
    }

    public static LaunchpadItem FromApp(AppItem app)
        => new(LaunchpadItemKind.App, $"app:{app.Id}", app: app);

    public static LaunchpadItem FromFolder(FolderItem folder)
        => new(LaunchpadItemKind.Folder, $"folder:{folder.Id}", folder: folder);

    public static LaunchpadItem CreateEmpty(string? token = null)
        => new(LaunchpadItemKind.Empty, $"empty:{token ?? Guid.NewGuid().ToString("N")}");

    public string DisplayName => Kind switch
    {
        LaunchpadItemKind.App => App?.Name ?? string.Empty,
        LaunchpadItemKind.Folder => Folder?.Name ?? string.Empty,
        _ => string.Empty
    };

    public bool IsApp => Kind == LaunchpadItemKind.App && App is not null;
    public bool IsFolder => Kind == LaunchpadItemKind.Folder && Folder is not null;
    public bool IsEmpty => Kind == LaunchpadItemKind.Empty;

    public bool Equals(LaunchpadItem? other)
        => other is not null && string.Equals(Id, other.Id, StringComparison.OrdinalIgnoreCase);

    public override bool Equals(object? obj) => obj is LaunchpadItem other && Equals(other);

    public override int GetHashCode() => StringComparer.OrdinalIgnoreCase.GetHashCode(Id);
}
