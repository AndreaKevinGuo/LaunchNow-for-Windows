using System;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using LaunchNow.Models;

namespace LaunchNow.Services;

/// <summary>
/// Atomic JSON persistence for settings, layout, and backup export/import in %LocalAppData%\LaunchNow.
/// </summary>
public sealed class PersistenceService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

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
                var loaded = JsonSerializer.Deserialize<AppSettings>(json, JsonOptions);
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
        AtomicWriteJson(SettingsPath, settings);
    }

    public LayoutSnapshot? LoadLayout()
    {
        try
        {
            if (File.Exists(LayoutPath))
            {
                string json = File.ReadAllText(LayoutPath);
                return JsonSerializer.Deserialize<LayoutSnapshot>(json, JsonOptions);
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
        AtomicWriteJson(LayoutPath, snapshot);
    }

    public void ExportToFile(string filePath, AppSettings settings, LayoutSnapshot layout)
    {
        var bundle = new ExportBundle
        {
            ExportedAtUtc = DateTime.UtcNow,
            Settings = settings.Clone(),
            Layout = layout
        };
        AtomicWriteJson(filePath, bundle);
    }

    public ExportBundle? ImportFromFile(string filePath)
    {
        try
        {
            if (!File.Exists(filePath)) return null;
            string json = File.ReadAllText(filePath);
            var bundle = JsonSerializer.Deserialize<ExportBundle>(json, JsonOptions);
            if (bundle is null || bundle.Layout is null || bundle.Settings is null) return null;
            return bundle;
        }
        catch
        {
            return null;
        }
    }

    private static void AtomicWriteJson<T>(string path, T value)
    {
        try
        {
            string? dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

            string tempPath = path + ".tmp";
            string json = JsonSerializer.Serialize(value, JsonOptions);
            File.WriteAllText(tempPath, json);
            File.Move(tempPath, path, overwrite: true);
        }
        catch
        {
            // Best effort; never crash UI on I/O lock
        }
    }
}
