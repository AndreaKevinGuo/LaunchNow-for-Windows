using System;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace LaunchNow.Services;

public sealed record UpdateCheckResult(
    bool Succeeded,
    bool HasUpdate,
    string CurrentVersion,
    string? LatestTag,
    string? ReleaseUrl);

/// <summary>
/// Async GitHub Release update checker with SemVer comparison matching LaunchNow v2.0.0.
/// </summary>
public sealed class UpdaterService
{
    public const string CurrentVersion = "1.0.0";
    public const string RepositoryOwner = "AndreaKevinGuo";
    public const string RepositoryName = "LaunchNow-for-Windows";
    public const string RepositoryUrl = $"https://github.com/{RepositoryOwner}/{RepositoryName}";
    public const string ReleasesUrl = $"{RepositoryUrl}/releases";

    private static readonly HttpClient SharedClient = CreateClient();

    private static HttpClient CreateClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(12) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd($"LaunchNow-Windows/{CurrentVersion}");
        client.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        return client;
    }

    public async Task<UpdateCheckResult> CheckForUpdatesAsync(CancellationToken ct = default)
    {
        try
        {
            string url = $"https://api.github.com/repos/{RepositoryOwner}/{RepositoryName}/releases/latest";
            using var response = await SharedClient.GetAsync(url, ct);
            if (!response.IsSuccessStatusCode)
            {
                return new UpdateCheckResult(false, false, CurrentVersion, null, ReleasesUrl);
            }

            using var stream = await response.Content.ReadAsStreamAsync(ct);
            using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct);
            var root = doc.RootElement;

            string tag = root.TryGetProperty("tag_name", out var tagProp) ? tagProp.GetString() ?? string.Empty : string.Empty;
            string htmlUrl = root.TryGetProperty("html_url", out var urlProp) ? urlProp.GetString() ?? ReleasesUrl : ReleasesUrl;
            if (string.IsNullOrWhiteSpace(tag))
            {
                return new UpdateCheckResult(false, false, CurrentVersion, null, ReleasesUrl);
            }

            bool hasUpdate = IsVersionGreaterThan(tag, CurrentVersion);
            return new UpdateCheckResult(true, hasUpdate, CurrentVersion, tag, htmlUrl);
        }
        catch
        {
            return new UpdateCheckResult(false, false, CurrentVersion, null, ReleasesUrl);
        }
    }

    /// <summary>
    /// SemVer comparison handling 'v' prefixes and prerelease tags (e.g. "v2.0.0" > "v2.0.0-beta1").
    /// </summary>
    public static bool IsVersionGreaterThan(string versionA, string versionB)
    {
        var (coreA, preA) = ParseSemVer(versionA);
        var (coreB, preB) = ParseSemVer(versionB);

        int maxLen = Math.Max(coreA.Length, coreB.Length);
        for (int i = 0; i < maxLen; i++)
        {
            int a = i < coreA.Length ? coreA[i] : 0;
            int b = i < coreB.Length ? coreB[i] : 0;
            if (a != b) return a > b;
        }

        return (preA, preB) switch
        {
            (null, null) => false,
            (null, not null) => true,
            (not null, null) => false,
            (not null, not null) => string.Compare(preA, preB, StringComparison.OrdinalIgnoreCase) > 0
        };
    }

    private static (int[] Core, string? Prerelease) ParseSemVer(string raw)
    {
        string trimmed = (raw ?? string.Empty).Trim();
        if (trimmed.StartsWith('v') || trimmed.StartsWith('V'))
        {
            trimmed = trimmed[1..];
        }

        int hyphen = trimmed.IndexOf('-');
        string corePart = hyphen >= 0 ? trimmed[..hyphen] : trimmed;
        string? pre = hyphen >= 0 ? trimmed[(hyphen + 1)..] : null;

        string[] parts = corePart.Split('.', StringSplitOptions.RemoveEmptyEntries);
        int[] core = new int[parts.Length];
        for (int i = 0; i < parts.Length; i++)
        {
            int len = 0;
            while (len < parts[i].Length && char.IsDigit(parts[i][len])) len++;
            core[i] = len > 0 && int.TryParse(parts[i][..len], out int v) ? v : 0;
        }
        return (core, pre);
    }
}
