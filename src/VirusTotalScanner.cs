using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;

namespace OakBB;

public enum VtOutcome { Clean, ThreatFound, Suspicious, UnknownFile, RateLimited, BadKey, Unavailable }

/// <summary>The outcome of a VirusTotal check for one downloaded file. Detail holds the
/// detection label for flagged files, or the failure reason for error outcomes.</summary>
public sealed record VtResult(VtOutcome Outcome, int Malicious, int Suspicious, int Engines, string Detail);

/// <summary>VirusTotal configuration: the user's API key, the upload-unknowns preference,
/// and whether the feature is switched on at all. No key → the scanner is inert.</summary>
public sealed record VtOptions(string? ApiKey, bool UploadUnknown, bool Wanted = true);

/// <summary>
/// VirusTotal download checking. A completed download's SHA-256 fingerprint is
/// looked up against VirusTotal's database (~70 antivirus engines) — only the
/// fingerprint leaves the machine, never the file itself. Files VT has never
/// seen fall back to the local Microsoft Defender scan, or — if the user opted
/// in via Settings — are uploaded for a fresh multi-engine scan.
/// </summary>
public static class VirusTotalScanner
{
    private const int UploadLimitBytes = 32 * 1024 * 1024; // free-tier upload cap
    private static readonly HttpClient Http = new() { Timeout = Timeout.InfiniteTimeSpan };

    public static bool IsConfigured(VtOptions vt) => !string.IsNullOrWhiteSpace(vt.ApiKey);

    /// <summary>Checks one downloaded file against VirusTotal. Never throws.</summary>
    public static async Task<VtResult> CheckFileAsync(VtOptions vt, string filePath, Action<string> status)
    {
        try
        {
            string hash = await ComputeSha256Async(filePath);

            var (code, body) = await GetAsync(vt, $"https://www.virustotal.com/api/v3/files/{hash}", 20);
            switch (code)
            {
                case 200:
                    return FromFileReport(body);
                case 404:
                    return await HandleUnknownAsync(vt, filePath, status);
                case 401 or 403:
                    return new VtResult(VtOutcome.BadKey, 0, 0, 0, "API key rejected by VirusTotal");
                case 429:
                    return new VtResult(VtOutcome.RateLimited, 0, 0, 0, "VirusTotal rate limit reached");
                default:
                    return new VtResult(VtOutcome.Unavailable, 0, 0, 0, $"VirusTotal replied HTTP {code}");
            }
        }
        catch (Exception ex)
        {
            Program.Log(ex);
            return new VtResult(VtOutcome.Unavailable, 0, 0, 0, "VirusTotal unreachable");
        }
    }

    // ---- classification -----------------------------------------------------

    internal static VtResult FromFileReport(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var attrs = doc.RootElement.GetProperty("data").GetProperty("attributes");
        var stats = attrs.GetProperty("last_analysis_stats");

        int mal = IntOf(stats, "malicious");
        int susp = IntOf(stats, "suspicious");
        int engines = mal + susp + IntOf(stats, "harmless") + IntOf(stats, "undetected");

        string label = "";
        if (attrs.TryGetProperty("popular_threat_classification", out var ptc) &&
            ptc.ValueKind == JsonValueKind.Object &&
            ptc.TryGetProperty("suggested_threat_label", out var lbl) &&
            lbl.ValueKind == JsonValueKind.String)
            label = lbl.GetString() ?? "";

        return Classify(mal, susp, engines, label);
    }

    private static VtResult Classify(int mal, int susp, int engines, string detail) => new(
        mal >= 2 ? VtOutcome.ThreatFound :
        mal == 1 ? VtOutcome.Suspicious :
        VtOutcome.Clean,
        mal, susp, engines, detail);

    private static int IntOf(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.TryGetInt32(out int i) ? i : 0;

    // ---- unknown files (optional upload) --------------------------------------

    private static async Task<VtResult> HandleUnknownAsync(VtOptions vt, string filePath, Action<string> status)
    {
        var info = new FileInfo(filePath);
        if (!vt.UploadUnknown || info.Length > UploadLimitBytes)
            return new VtResult(VtOutcome.UnknownFile, 0, 0, 0, "not in VirusTotal's database");

        // User opted in: upload the file itself for a fresh multi-engine scan.
        try
        {
            status($"⬆ {info.Name} is new to VirusTotal — uploading for a fresh scan ({info.Length / 1024.0:N0} KB)…");
            string analysisId = await UploadAsync(vt, filePath);
            var stats = await PollAnalysisAsync(vt, analysisId, status);
            return stats is null
                ? new VtResult(VtOutcome.UnknownFile, 0, 0, 0, "VirusTotal scan did not finish in time")
                : Classify(stats.Value.Malicious, stats.Value.Suspicious, stats.Value.Engines, "");
        }
        catch (Exception ex)
        {
            Program.Log(ex);
            return new VtResult(VtOutcome.Unavailable, 0, 0, 0, ex.Message);
        }
    }

    private static async Task<string> UploadAsync(VtOptions vt, string filePath)
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        await using var fs = File.OpenRead(filePath);
        using var content = new MultipartFormDataContent();
        var fileContent = new StreamContent(fs);
        fileContent.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        content.Add(fileContent, "file", Path.GetFileName(filePath));

        using var req = new HttpRequestMessage(HttpMethod.Post, "https://www.virustotal.com/api/v3/files")
        {
            Content = content
        };
        req.Headers.Add("x-apikey", vt.ApiKey);

        using var resp = await Http.SendAsync(req, cts.Token);
        string body = await resp.Content.ReadAsStringAsync(cts.Token);
        int code = (int)resp.StatusCode;
        if (code is 401 or 403) throw new Exception("API key rejected by VirusTotal");
        if (code == 429) throw new Exception("VirusTotal rate limit reached");
        resp.EnsureSuccessStatusCode();

        using var doc = JsonDocument.Parse(body);
        return doc.RootElement.GetProperty("data").GetProperty("id").GetString()
               ?? throw new Exception("VirusTotal sent no analysis id");
    }

    private static async Task<(int Malicious, int Suspicious, int Engines)?> PollAnalysisAsync(
        VtOptions vt, string analysisId, Action<string> status)
    {
        for (int attempt = 1; attempt <= 30; attempt++)
        {
            await Task.Delay(5000);
            var (code, body) = await GetAsync(vt, $"https://www.virustotal.com/api/v3/analyses/{analysisId}", 20);
            if (code != 200) continue;

            using var doc = JsonDocument.Parse(body);
            var attrs = doc.RootElement.GetProperty("data").GetProperty("attributes");
            if (attrs.TryGetProperty("status", out var st) && st.GetString() == "completed")
            {
                var stats = attrs.GetProperty("stats");
                int mal = IntOf(stats, "malicious");
                int susp = IntOf(stats, "suspicious");
                return (mal, susp, mal + susp + IntOf(stats, "harmless") + IntOf(stats, "undetected"));
            }
            if (attempt % 3 == 0) status($"⬆ VirusTotal is scanning the upload ({attempt * 5}s)…");
        }
        return null;
    }

    // ---- plumbing --------------------------------------------------------------

    private static async Task<(int Status, string Body)> GetAsync(VtOptions vt, string url, int seconds)
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(seconds));
        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        req.Headers.Add("x-apikey", vt.ApiKey);
        using var resp = await Http.SendAsync(req, cts.Token);
        string body = await resp.Content.ReadAsStringAsync(cts.Token);
        return ((int)resp.StatusCode, body);
    }

    private static async Task<string> ComputeSha256Async(string filePath)
    {
        await using var fs = File.OpenRead(filePath);
        var bytes = await SHA256.HashDataAsync(fs);
        return Convert.ToHexString(bytes).ToLowerInvariant();
    }
}
