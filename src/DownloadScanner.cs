using System.Diagnostics;

namespace OakBB;

public enum ScanKind { Clean, ThreatFound, Unavailable }

/// <summary>
/// Oak Browser "virus & threat protection" for downloads, in two gates:
/// 1. VirusTotal — when the user has set their (free) API key, the file's
///    SHA-256 fingerprint is checked against ~70 antivirus engines. A verdict
///    of 2+ malicious detections deletes the file instantly and permanently
///    blocks the site it came from; a single detection is kept but flagged.
/// 2. Microsoft Defender — the local scanner (MpCmdRun.exe) runs as the
///    second gate / fallback. Threats found are quarantined (deleted) and
///    the user is warned.
/// </summary>
public static class DownloadScanner
{
    public static async Task HandleAsync(string filePath, SecurityEngine engine, string downloadHost,
        VtOptions vt, Action<string> status, Action<string> warn)
    {
        if (string.IsNullOrWhiteSpace(filePath))
        {
            status("⬇ Download finished");
            return;
        }

        var name = Path.GetFileName(filePath);

        if (!File.Exists(filePath))
        {
            status($"{name} — removed during download (threat?)");
            return;
        }

        // Gate 1 — VirusTotal (only when the user configured an API key).
        if (VirusTotalScanner.IsConfigured(vt))
        {
            status($"{name} — asking VirusTotal (70 engines)…");
            var vt1 = await VirusTotalScanner.CheckFileAsync(vt, filePath, status);
            switch (vt1.Outcome)
            {
                case VtOutcome.ThreatFound:
                    engine.Record(BlockCategory.Threats, downloadHost,
                        $"VirusTotal: {vt1.Malicious} engines flagged the download", filePath);
                    engine.BanSite(downloadHost); // the site is now blocked — red page on every future visit
                    try { if (File.Exists(filePath)) File.Delete(filePath); } catch { /* in use */ }
                    warn("Oak Browser Threat Protection\n\n" +
                         $"VirusTotal flagged this download: {vt1.Malicious} of {vt1.Engines} engines detected it as malicious" +
                         (string.IsNullOrEmpty(vt1.Detail) ? "" : $"\n\nDetection: {vt1.Detail}") +
                         "\n\nThe file was deleted before you could open it, and the site it came from is now blocked:\n\n" +
                         downloadHost);
                    return;

                case VtOutcome.Suspicious:
                    warn("Oak Browser Threat Protection\n\n" +
                         $"VirusTotal: 1 of {vt1.Engines} engines flagged \"{name}\" — single flags are often false " +
                         "positives, so the file was kept. Microsoft Defender checks it below.");
                    status($"{name} — VirusTotal: 1 flag — running Defender scan…");
                    break;

                case VtOutcome.Clean:
                    status($"{name} — VirusTotal clean ({vt1.Engines} engines) · Defender check next…");
                    break; // fall through to the local second gate

                case VtOutcome.UnknownFile:
                    status($"{name} — unknown to VirusTotal — scanning with Microsoft Defender…");
                    break;

                default: // RateLimited / BadKey / Unavailable — vt1.Detail says why
                    status($"{name} — {vt1.Detail} — falling back to Microsoft Defender…");
                    break;
            }
        }
        else if (vt.Wanted)
        {
            status($"⬇ {name} — scanning with Microsoft Defender… (tip: add a free VirusTotal key in Settings for 70-engine checks)");
        }
        else
        {
            status($"⬇ {name} — scanning with Microsoft Defender…");
        }

        // Gate 2 — local Microsoft Defender scan (second opinion / fallback).
        var (kind, output) = await ScanAsync(filePath);

        switch (kind)
        {
            case ScanKind.ThreatFound:
                engine.Record(BlockCategory.Threats, name,
                    "Malicious download blocked (Windows Defender)", filePath);
                try { if (File.Exists(filePath)) File.Delete(filePath); } catch { /* in use */ }
                warn("Oak Browser Threat Protection\n\n" +
                     "Microsoft Defender found malware in this download. The file was blocked and quarantined:\n\n" +
                     name + "\n\n" + Truncate(output));
                break;

            case ScanKind.Clean:
                status($"{name} — scanned clean");
                break;

            default:
                status($"⬇ {name} — downloaded (Defender scan unavailable)");
                break;
        }
    }

    private static async Task<(ScanKind Kind, string Output)> ScanAsync(string path)
    {
        var exe = FindDefender();
        if (exe is null) return (ScanKind.Unavailable, "Microsoft Defender scanner not found.");

        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = exe,
                Arguments = $"-Scan -ScanType 3 -File \"{path}\"",
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };

            using var p = Process.Start(psi);
            if (p is null) return (ScanKind.Unavailable, "Scanner could not be started.");

            using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(5));
            string output;
            try
            {
                output = await p.StandardOutput.ReadToEndAsync(timeout.Token);
                await p.WaitForExitAsync(timeout.Token);
            }
            catch (OperationCanceledException)
            {
                try { p.Kill(); } catch { }
                return (ScanKind.Unavailable, "Scan timed out.");
            }

            // MpCmdRun exit codes: 0 = no threats, 2 = threats found.
            return p.ExitCode switch
            {
                0 => (ScanKind.Clean, output),
                2 => (ScanKind.ThreatFound, output),
                _ => (ScanKind.Unavailable, output)
            };
        }
        catch (Exception ex)
        {
            return (ScanKind.Unavailable, ex.Message);
        }
    }

    private static string? FindDefender()
    {
        try
        {
            const string legacy = @"C:\Program Files\Windows Defender\MpCmdRun.exe";
            if (File.Exists(legacy)) return legacy;

            const string platform = @"C:\ProgramData\Microsoft\Windows Defender\Platform";
            if (Directory.Exists(platform))
                return Directory.EnumerateFiles(platform, "MpCmdRun.exe", SearchOption.AllDirectories)
                    .OrderByDescending(p => p, StringComparer.OrdinalIgnoreCase)
                    .FirstOrDefault();
        }
        catch { /* defender not present */ }
        return null;
    }

    private static string Truncate(string s)
    {
        s = s.Trim();
        return s.Length <= 600 ? s : s[..600] + "…";
    }
}
