using System;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using LaunchNow.Models;

namespace LaunchNow.Services;

[JsonSourceGenerationOptions(
    WriteIndented = true,
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    UseStringEnumConverter = true)]
[JsonSerializable(typeof(AppSettings))]
[JsonSerializable(typeof(LayoutSnapshot))]
[JsonSerializable(typeof(ExportBundle))]
internal partial class LaunchNowJsonContext : JsonSerializerContext
{
}

/// <summary>
/// Atomic JSON persistence for settings, layout, and backup export/import in %LocalAppData%\LaunchNow.
/// Uses System.Text.Json source generation for full IL-trimming compatibility and zero reflection overhead.
/// </summary>
public sealed class PersistenceService
{
    public string DataDirectory { get; }
    public string SettingsPath { get; }
    public string LayoutPath { get; }
    public string IconCacheDirectory { get; }

    public PersistenceService()
    {
        string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        DataDirectory = Path.Combine(localAppData, "LaunchNow");
        Directory.CreateDirectory(DataDirectory);

        SettingsPath = Path.Combine(DataDirectory, "settings.json");
        LayoutPath = Path.Combine(DataDirectory, "layout.json");
        IconCacheDirectory = Path.Combine(DataDirectory, "IconCache");
        Directory.CreateDirectory(IconCacheDirectory);
    }

    public AppSettings LoadSettings()
    {
        try
        {
            if (File.Exists(SettingsPath))
            {
                string json = File.ReadAllText(SettingsPath);
                var loaded = JsonSerializer.Deserialize(json, LaunchNowJsonContext.Default.AppSettings);
                if (loaded is not null)
                {
                    return loaded;
                }
            }
        }
        catch
        {
            // Fallback to clean defaults on corrupt file
        }

        return new AppSettings();
    }

    public void SaveSettings(AppSettings settings)
    {
        AtomicWriteJson(SettingsPath, settings, LaunchNowJsonContext.Default.AppSettings);
    }

    public LayoutSnapshot? LoadLayout()
    {
        try
        {
            if (File.Exists(LayoutPath))
            {
                string json = File.ReadAllText(LayoutPath);
                return JsonSerializer.Deserialize(json, LaunchNowJsonContext.Default.LayoutSnapshot);
            }
        }
        catch
        {
            // Ignore malformed layout
        }

        return null;
    }

    public void SaveLayout(LayoutSnapshot snapshot)
    {
        AtomicWriteJson(LayoutPath, snapshot, LaunchNowJsonContext.Default.LayoutSnapshot);
    }

    public void ExportToFile(string filePath, AppSettings settings, LayoutSnapshot layout)
    {
        var bundle = new ExportBundle
        {
            ExportedAtUtc = DateTime.UtcNow,
            Settings = settings.Clone(),
            Layout = layout
        };
        AtomicWriteJson(filePath, bundle, LaunchNowJsonContext.Default.ExportBundle);
    }

    public ExportBundle? ImportFromFile(string filePath)
    {
        try
        {
            if (!File.Exists(filePath)) return null;
            string json = File.ReadAllText(filePath);
            var bundle = JsonSerializer.Deserialize(json, LaunchNowJsonContext.Default.ExportBundle);
            if (bundle is null || bundle.Layout is null || bundle.Settings is null) return null;
            return bundle;
        }
        catch
        {
            return null;
        }
    }

    private static void AtomicWriteJson<T>(string path, T value, JsonTypeInfo<T> jsonTypeInfo)
    {
        try
        {
            string? dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

            string tempPath = path + ".tmp";
            string json = JsonSerializer.Serialize(value, jsonTypeInfo);
            File.WriteAllText(tempPath, json);
            File.Move(tempPath, path, overwrite: true);
        }
        catch
        {
            // Best effort; never crash UI on I/O lock
        }
    }
}
