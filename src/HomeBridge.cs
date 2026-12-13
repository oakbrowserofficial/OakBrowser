using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace OakBB;

/// <summary>A thin COM bridge exposed to Oak Browser pages (oakbb.home) via AddHostObjectToScript.</summary>
[ComVisible(true)]
[ClassInterface(ClassInterfaceType.AutoDual)]
public sealed class HomeBridge
{
    private readonly MainForm _form;

    public HomeBridge(MainForm form) => _form = form;

    /// <summary>Live protection statistics as JSON.</summary>
    public string GetStats() => _form.EngineStatsJson();

    /// <summary>Current theme as JSON: accent + surface colors for the web pages, plus the glow flag.</summary>
    public string GetTheme() => JsonSerializer.Serialize(new
    {
        name = Theme.Current.Name,
        background = Theme.Surface.Name,
        accent = Hex(Theme.Current.Accent),
        accentDark = Hex(Theme.Current.AccentDark),
        bg = Hex(Theme.Bg),
        bg2 = Hex(Theme.Bg2),
        card = Hex(Theme.Panel),
        line = Hex(Theme.TabIdle),
        ink = Hex(Theme.TextBright),
        dim = Hex(Theme.TextDim),
        // Lightweight mode (older PCs) skips the wallpaper and glow effects.
        glow = AppSettings.State.BackgroundGlow && !AppSettings.State.LightweightMode,
        wallpaper = AppSettings.State.LightweightMode ? "" : WallpaperUrl
    });

    /// <summary>Switches the accent color (Oak Green, Yellow, Red, Purple, Black, White).</summary>
    public void SetTheme(string name) => Theme.Apply(name);

    /// <summary>Switches the background surface (Black = dark, White = light).</summary>
    public void SetBackground(string name) => Theme.ApplyBackground(name);

    /// <summary>URL of the chosen background image on the oakbb.user virtual host (empty when unset).</summary>
    public static string WallpaperUrl => string.IsNullOrWhiteSpace(AppSettings.State.Wallpaper)
        ? "" : $"http://oakbb.user/{AppSettings.State.Wallpaper}";

    /// <summary>Opens a file picker for the Start/Settings background image.</summary>
    public void PickWallpaper() => _form.BeginInvoke(() => _form.PickWallpaper());

    /// <summary>Removes the custom background image.</summary>
    public void ClearWallpaper() => _form.BeginInvoke(() => _form.ClearWallpaper());

    /// <summary>Applies a wallpaper from the library, e.g. "space/nebula.jpg"
    /// (relative to %APPDATA%\Oak Browser\wallpaper).</summary>
    public void SetWallpaper(string relative) => _form.BeginInvoke(() => _form.ApplyWallpaper(relative));

    /// <summary>The wallpaper library sections: id = subfolder under %APPDATA%\Oak Browser\wallpaper.</summary>
    public static readonly (string Id, string Title)[] WallpaperSectionList =
    {
        ("space",  "Space"),
        ("solar",  "Solar System"),
        ("nature", "Nature"),
        ("oak",    "Oak Browser")
    };

    internal static readonly string[] WallpaperExtensions =
        { ".jpg", ".jpeg", ".png", ".webp", ".bmp", ".gif" };

    /// <summary>
    /// The wallpaper library as JSON: [{ id, title, files: ["space/nebula.jpg", …] }].
    /// Each section is scanned live, so pictures dropped into
    /// %APPDATA%\Oak Browser\wallpaper\<section> appear without a restart.
    /// </summary>
    public string GetWallpapers()
    {
        string root = MainForm.WallpaperFolder();
        var sections = new List<object>();
        foreach (var (id, title) in WallpaperSectionList)
        {
            var files = new List<string>();
            try
            {
                string dir = Path.Combine(root, id);
                if (Directory.Exists(dir))
                    files.AddRange(Directory.EnumerateFiles(dir)
                        .Where(f => WallpaperExtensions.Contains(Path.GetExtension(f).ToLowerInvariant()))
                        .Select(f => $"{id}/{Path.GetFileName(f)}")
                        .OrderBy(f => f, StringComparer.OrdinalIgnoreCase));
            }
            catch { /* unreadable section → simply shows empty */ }
            sections.Add(new { id, title, files });
        }
        return JsonSerializer.Serialize(sections);
    }

    /// <summary>Current protection toggles as JSON: { ads, trackers, threats, ipNav, cookies, confirmDl, vt, vtUpload }.</summary>
    public string GetProtection() => _form.ProtectionJson();

    /// <summary>Flips a protection toggle from the settings page.</summary>
    public void SetProtection(string key, bool value) =>
        _form.BeginInvoke(() => _form.SetProtection(key, value));

    /// <summary>General settings (homepage, session restore, history) as JSON.</summary>
    public string GetGeneral() => _form.GeneralJson();

    /// <summary>Saves the homepage from the settings page.</summary>
    public void SetHomepage(string value) => _form.BeginInvoke(() => _form.SetHomepage(value));

    /// <summary>Saves the search engine choice from the settings page (engine id).</summary>
    public void SetSearchEngine(string id) => _form.BeginInvoke(() => _form.SetSearchEngine(id));

    /// <summary>Saves the update-feed URL from the settings page (a JSON version manifest).</summary>
    public void SetUpdateUrl(string value) => _form.BeginInvoke(() => _form.SetUpdateUrl(value));

    /// <summary>Saves the sleep timer (minutes of inactivity before a tab sleeps).</summary>
    public void SetSleepMinutes(int minutes) => _form.BeginInvoke(() => _form.SetSleepMinutes(minutes));

    /// <summary>Start-page widgets as JSON [{ name, url }]. Falls back to the
    /// defaults (YouTube, Reddit, Wikipedia) when none are configured.</summary>
    public string GetWidgets() => JsonSerializer.Serialize(
        WidgetList().Select(w => new { name = w.Name, url = w.Url }));

    /// <summary>
    /// The configured widget list ("Name | URL" per line, saved in settings).
    /// Empty or unparsable lines are skipped; nothing configured → the defaults.
    /// The Start page saves "-" as the marker for "configured, but every tile
    /// was removed" — that keeps an intentionally empty list empty.
    /// </summary>
    public static List<(string Name, string Url)> WidgetList()
    {
        var result = new List<(string, string)>();
        string raw = AppSettings.State.Widgets ?? "";
        foreach (var line in raw.Split('\n'))
        {
            var part = line.Trim();
            if (part.Length == 0) continue;
            int bar = part.IndexOf('|');
            string name = bar > 0 ? part[..bar].Trim() : "";
            string url = bar > 0 ? part[(bar + 1)..].Trim() : "";
            if (name.Length == 0 || url.Length == 0) continue;
            result.Add((name, url));
        }
        if (result.Count == 0 && raw.Trim().Length == 0)
        {
            result.Add(("YouTube", "https://www.youtube.com"));
            result.Add(("Reddit", "https://www.reddit.com"));
            result.Add(("Wikipedia", "https://www.wikipedia.org"));
        }
        return result;
    }

    /// <summary>Saves the widget list from the settings page (one "Name | URL" per line).</summary>
    public void SetWidgets(string value) => _form.BeginInvoke(() => _form.SetWidgets(value));

    /// <summary>Opens a start-page widget in a new tab.</summary>
    public void OpenWidget(string url) => _form.BeginInvoke(() => _form.NewTab(url));

    /// <summary>Flips a general setting (restoreSession / history / clearHistoryOnExit).</summary>
    public void SetGeneralBool(string key, bool value) =>
        _form.BeginInvoke(() => _form.SetGeneralBool(key, value));

    /// <summary>Opens the Security Center window.</summary>
    public void OpenSecurity() => _form.BeginInvoke(() => _form.ShowSecurity());

    /// <summary>Opens %APPDATA%\Oak Browser\blocklists in Explorer.</summary>
    public void OpenBlocklistsFolder() => _form.BeginInvoke(() =>
    {
        try
        {
            Directory.CreateDirectory(SecurityEngine.UserListDirectory);
            using var proc = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = SecurityEngine.UserListDirectory,
                UseShellExecute = true
            });
            _ = proc;
        }
        catch { /* ignore */ }
    });

    /// <summary>Where bug reports are stored: %APPDATA%\Oak Browser\bugreports</summary>
    public static string BugReportDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        SecurityEngine.UserListDirName, "bugreports");

    /// <summary>Opens %APPDATA%\Oak Browser\bugreports in Explorer.</summary>
    public void OpenBugReportsFolder() => _form.BeginInvoke(() =>
    {
        try
        {
            Directory.CreateDirectory(BugReportDirectory);
            using var proc = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = BugReportDirectory,
                UseShellExecute = true
            });
            _ = proc;
        }
        catch { /* ignore */ }
    });

    /// <summary>Re-reads user blocklists from disk.</summary>
    public void ReloadBlocklists() => _form.BeginInvoke(() => _form.ReloadBlocklists());

    /// <summary>The stored VirusTotal API key (empty when unset).</summary>
    public string GetVtKey() => AppSettings.State.VirusTotalKey ?? "";

    /// <summary>Saves the VirusTotal API key from the settings page.</summary>
    public void SetVtKey(string key) => _form.BeginInvoke(() =>
    {
        AppSettings.State.VirusTotalKey = (key ?? "").Trim();
        AppSettings.Save();
    });

    public string GetVersion() => $"Oak Browser {UpdateChecker.ReleaseLabel}";

    private static string Hex(Color c) => $"#{c.R:X2}{c.G:X2}{c.B:X2}";
}
