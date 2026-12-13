using System.Text.Json;

namespace OakBB;

/// <summary>
/// Persisted settings: %APPDATA%\Oak Browser\settings.json.
/// These are the first-run defaults — every protection ships enabled.
/// </summary>
public sealed class PersistedState
{
    public string Theme { get; set; } = "Oak Green";
    public string Background { get; set; } = "White";
    public bool Ads { get; set; } = true;
    public bool Trackers { get; set; } = true;
    public bool Threats { get; set; } = true;
    public bool IpNav { get; set; } = true;
    public bool ThirdPartyCookies { get; set; } = true;
    public bool ConfirmDownloads { get; set; } = true;
    public string VirusTotalKey { get; set; } = "";
    public bool VtEnabled { get; set; } = true;
    public bool VtUploadUnknown { get; set; } = false;
    public bool BackgroundGlow { get; set; } = true;
    public string Wallpaper { get; set; } = "";
    public string Homepage { get; set; } = "oakbb.home";
    public string SearchEngine { get; set; } = "duckduckgo";
    public bool RestoreSession { get; set; } = false;
    public bool HistoryEnabled { get; set; } = true;
    public bool ClearHistoryOnExit { get; set; } = false;
    public bool SleepingTabs { get; set; } = true;
    public int SleepMinutes { get; set; } = 15;
    public bool LightweightMode { get; set; } = false;
    public string Widgets { get; set; } = "";
    public List<SavedBookmark> Bookmarks { get; set; } = new();
    public bool AutoUpdate { get; set; } = true;
    public string UpdateUrl { get; set; } = UpdateChecker.DefaultFeed;
}

public sealed record SavedBookmark(string Title, string Url);

public static class AppSettings
{
    private static readonly object _saveLock = new();

    private static string FilePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Oak Browser", "settings.json");

    public static PersistedState State { get; private set; } = new();

    /// <summary>True when settings.json didn't exist at load — the browser's first launch.</summary>
    public static bool FirstRun { get; private set; }

    public static void Load()
    {
        FirstRun = !File.Exists(FilePath);
        try
        {
            if (File.Exists(FilePath))
                State = JsonSerializer.Deserialize<PersistedState>(File.ReadAllText(FilePath)) ?? new PersistedState();
        }
        catch (Exception ex) { Program.Log(ex); State = new PersistedState(); }

        if (State.UpdateUrl == UpdateChecker.OldFeed)
            State.UpdateUrl = UpdateChecker.DefaultFeed;
        Theme.SetInitial(State.Theme);
        Theme.SetSurfaceInitial(State.Background);
    }

    public static bool Save()
    {
        try
        {
            lock (_saveLock)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
                File.WriteAllText(FilePath, JsonSerializer.Serialize(State));
                return true;
            }
        }
        catch (Exception ex) { Program.Log(ex); return false; }
    }
}
