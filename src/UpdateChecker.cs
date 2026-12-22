using System.Text.Json;

namespace OakBB;

/// <summary>Result of a manifest check: an update, or why there isn't one.</summary>
internal sealed class UpdateCheckResult
{
    public UpdateChecker.UpdateInfo? Update { get; init; }
    public string? Error { get; init; }
    public string? CurrentVersion { get; init; }
}

/// <summary>GitHub Releases and custom JSON feeds. Downloads require user action.</summary>
internal static class UpdateChecker
{
    private const string Repository = "oakbrowserofficial/OakBrowser-Releases";
    internal const string DefaultFeed = "https://api.github.com/repos/" + Repository + "/releases/latest";
    internal const string OldFeed = "https://raw.githubusercontent.com/oak-browser/oak-browser/main/update.json";

    internal static UpdateCheckResult ReadRelease(JsonElement root)
    {
        UpdateCheckResult Invalid(string error) => new() { Error = error, CurrentVersion = CurrentVersion };
        if (root.GetProperty("draft").GetBoolean() || root.GetProperty("prerelease").GetBoolean())
            return Invalid("No published release is available.");
        string tag = root.GetProperty("tag_name").GetString() ?? "";
        string version = tag.StartsWith('v') ? tag[1..] : tag;
        if (!Version.TryParse(version, out var parsed) || parsed.ToString() != version || parsed.Revision >= 0)
            return Invalid("Unexpected GitHub release version.");
        if (!IsNewer(version)) return new() { CurrentVersion = CurrentVersion };

        string name = $"OakBrowser-{version}-Windows.zip";
        string url = $"https://github.com/{Repository}/releases/download/{tag}/{name}";
        foreach (var asset in root.GetProperty("assets").EnumerateArray())
        {
            if (asset.GetProperty("name").GetString() != name ||
                asset.GetProperty("state").GetString() != "uploaded" ||
                asset.GetProperty("size").GetInt64() <= 0 ||
                asset.GetProperty("browser_download_url").GetString() != url) continue;
            string notes = root.TryGetProperty("body", out var body) ? body.GetString() ?? "" : "";
            return new() { CurrentVersion = CurrentVersion, Update = new(version, url, notes[..Math.Min(800, notes.Length)]) };
        }
        return Invalid("The Windows ZIP is missing from the latest GitHub release.");
    }
    internal const string BackupFeed = "https://raw.githubusercontent.com/" + Repository + "/main/updates.json";
    private const string PackageFeed = "https://github.com/" + Repository + "/releases/latest/download/";
    internal static readonly Velopack.UpdateManager Installer = new(PackageFeed);

    public sealed record UpdateInfo(string Version, string Url, string Notes,
        Velopack.UpdateInfo? Package = null);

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

            manifestUrl = manifestUrl.Trim();
            if (Installer.IsInstalled && (manifestUrl == DefaultFeed || manifestUrl == BackupFeed))
            {
                // Only Oak's official release channel can provide executable updates.
                var package = await Installer.CheckForUpdatesAsync();
                if (package == null) return new() { CurrentVersion = CurrentVersion };
                var target = package.TargetFullRelease;
                if (target.PackageId != "OakBrowser" || target.SHA256?.Length != 64)
                    throw new InvalidDataException("The Oak update package details are invalid.");
                return new()
                {
                    CurrentVersion = CurrentVersion,
                    Update = new(target.Version.ToString(), PackageFeed + target.FileName, "", package)
                };
            }

            using var request = new HttpRequestMessage(HttpMethod.Get, manifestUrl);
            request.Headers.UserAgent.ParseAdd($"OakBrowser/{CurrentVersion}");
            using var resp = await Http.SendAsync(request);
            if (!resp.IsSuccessStatusCode)
                return new UpdateCheckResult
                {
                    Error = $"The update feed answered HTTP {(int)resp.StatusCode}.",
                    CurrentVersion = CurrentVersion
                };

            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
            var root = doc.RootElement;
            if (manifestUrl.Trim() == DefaultFeed) return ReadRelease(root);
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
