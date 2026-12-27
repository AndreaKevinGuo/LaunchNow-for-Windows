using System;
using System.Collections.Generic;

namespace LaunchNow.Models;

public sealed class LayoutSlotDto
{
    public int PageIndex { get; set; }
    public int Position { get; set; }
    public string Kind { get; set; } = "empty"; // "app" | "folder" | "empty"
    public string? AppId { get; set; }
    public string? FolderId { get; set; }
    public string? FolderName { get; set; }
    public List<string>? FolderAppIds { get; set; }
}

public sealed class LayoutSnapshot
{
    public int SchemaVersion { get; set; } = 1;
    public DateTime SavedAtUtc { get; set; } = DateTime.UtcNow;
    public List<LayoutSlotDto> Slots { get; set; } = [];
}

public sealed class ExportBundle
{
    public int SchemaVersion { get; set; } = 1;
    public string App { get; set; } = "LaunchNow-Windows";
    public DateTime ExportedAtUtc { get; set; } = DateTime.UtcNow;
    public AppSettings Settings { get; set; } = new();
    public LayoutSnapshot Layout { get; set; } = new();
}
