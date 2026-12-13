using System.Text.Json;

namespace OakBB;

/// <summary>Result of a manifest check: an update, or why there isn't one.</summary>
internal sealed class UpdateCheckResult
{
    public UpdateChecker.UpdateInfo? Update { get; init; }
    public string? Error { get; init; }
    public string? CurrentVersion { get; init; }
}

/// <summary>
/// Client side of Oak Browser's automatic updates. The app polls a small JSON
/// manifest (Settings → General → "Update feed URL") shaped like:
///
///     { "version": "0.2.0", "url": "https://…/OakBrowser-0.2.0.exe", "notes": "…" }
///
/// When the manifest's version is newer than the running one, the ☰ menu gains
/// an "update available" entry that opens the download through Oak's own
/// pipeline — the same "Download this file?" confirmation and Defender /
/// VirusTotal scanning as any other download. Nothing is ever installed
/// silently, and a missing or unreadable manifest is quietly ignored (only a
/// manual "Check for updates" reports it).
/// </summary>
internal static class UpdateChecker
{
    /// <summary>One update found in the manifest.</summary>
    public sealed record UpdateInfo(string Version, string Url, string Notes);

    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(10) };

    /// <summary>Automatic checks stay polite: never more often than this.</summary>
    private static readonly TimeSpan MinInterval = TimeSpan.FromMinutes(30);
    private static DateTime _lastCheck = DateTime.MinValue;

    /// <summary>The running app's version from the csproj (single source of truth).</summary>
    public static string CurrentVersion =>
        typeof(UpdateChecker).Assembly.GetName().Version?.ToString(3) ?? "0.0.0";

    public static string ReleaseLabel =>
        typeof(UpdateChecker).Assembly
            .GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute), false)
            .OfType<System.Reflection.AssemblyInformationalVersionAttribute>()
            .FirstOrDefault()?.InformationalVersion ?? CurrentVersion;

    /// <summary>True when <paramref name="candidate"/> parses as a version newer than the running one.</summary>
    public static bool IsNewer(string candidate)
    {
        if (!Version.TryParse(candidate.Trim(), out var v)) return false;
        var current = Version.TryParse(CurrentVersion, out var c) ? c : new Version(0, 0, 0);
        return v > current;
    }

    public static async Task<UpdateCheckResult> CheckAsync(string manifestUrl, bool manual)
    {
        try
        {
            // Automatic checks throttle themselves; manual checks always run.
            if (!manual && DateTime.UtcNow - _lastCheck < MinInterval)
                return new UpdateCheckResult();
            _lastCheck = DateTime.UtcNow;

            if (string.IsNullOrWhiteSpace(manifestUrl))
                return new UpdateCheckResult { Error = "No update feed is configured.", CurrentVersion = CurrentVersion };

            using var resp = await Http.GetAsync(manifestUrl.Trim());
            if (!resp.IsSuccessStatusCode)
                return new UpdateCheckResult
                {
                    Error = $"The update feed answered HTTP {(int)resp.StatusCode}.",
                    CurrentVersion = CurrentVersion
                };

            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
            var root = doc.RootElement;
            string version = root.TryGetProperty("version", out var v) && v.ValueKind == JsonValueKind.String
                ? v.GetString() ?? "" : "";
            string url = root.TryGetProperty("url", out var u) && u.ValueKind == JsonValueKind.String
                ? u.GetString() ?? "" : "";
            string notes = root.TryGetProperty("notes", out var n) && n.ValueKind == JsonValueKind.String
                ? n.GetString() ?? "" : "";

            if (version.Length == 0 || url.Length == 0)
                return new UpdateCheckResult
                {
                    Error = "The update feed is missing a version or download url.",
                    CurrentVersion = CurrentVersion
                };

            if (!IsNewer(version))
                return new UpdateCheckResult { CurrentVersion = CurrentVersion };

            return new UpdateCheckResult
            {
                Update = new UpdateInfo(version, url, notes),
                CurrentVersion = CurrentVersion
            };
        }
        catch (Exception ex)
        {
            Program.Log(ex);
            return new UpdateCheckResult { Error = ex.Message, CurrentVersion = CurrentVersion };
        }
    }
}
