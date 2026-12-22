using System.Text.Json;

namespace OakBB;

/// <summary>One visited page in the local browsing history.</summary>
public sealed class HistoryEntry
{
    public string Url { get; set; } = "";
    public string Title { get; set; } = "";
    public string Time { get; set; } = "";
}

/// <summary>
/// Local browsing history: %APPDATA%\Oak Browser\history.jsonl, one JSON object per
/// line. Everything stays on this machine — recording stops when the
/// "Browsing history" setting is off, and "Clear history on exit" wipes the
/// file every time the browser closes.
/// </summary>
public sealed class HistoryStore
{
    private const int MaxEntries = 20000;
    private readonly List<HistoryEntry> _entries = new();
    private bool _loaded;

    /// <summary>True when there are unsaved changes (set by Record).</summary>
    public bool Dirty { get; private set; }

    private static string FilePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Oak Browser", "history.jsonl");

    private void EnsureLoaded()
    {
        if (_loaded) return;
        _loaded = true;
        try
        {
            if (!File.Exists(FilePath)) return;
            foreach (string line in File.ReadLines(FilePath))
            {
                if (string.IsNullOrWhiteSpace(line)) continue;
                try { _entries.Add(JsonSerializer.Deserialize<HistoryEntry>(line) ?? new HistoryEntry()); }
                catch { /* skip malformed lines */ }
            }
        }
        catch (Exception ex) { Program.Log(ex); }
    }

    /// <summary>
    /// Records a visit. A consecutive repeat of the same URL (the title arriving
    /// after the navigation finished) updates the last entry instead of adding one.
    /// </summary>
    public void Record(string url, string title)
    {
        if (url.Length == 0) return;
        EnsureLoaded();
        if (_entries.Count > 0 && _entries[^1].Url == url)
        {
            if (_entries[^1].Title != title) { _entries[^1].Title = title; Dirty = true; }
            return;
        }
        _entries.Add(new HistoryEntry
        {
            Url = url,
            Title = title,
            Time = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss")
        });
        if (_entries.Count > MaxEntries)
            _entries.RemoveRange(0, _entries.Count - MaxEntries);
        Dirty = true;
    }

    internal HistoryEntry[] Recent()
    {
        EnsureLoaded();
        return _entries.AsEnumerable().Reverse().DistinctBy(entry => entry.Url).Take(10).ToArray();
    }
    /// <summary>Rewrites the history file (only when something changed).</summary>
    public void Save()
    {
        if (!Dirty) return;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            using var w = new StreamWriter(FilePath, append: false);
            foreach (var e in _entries)
                w.WriteLine(JsonSerializer.Serialize(e));
            Dirty = false;
        }
        catch (Exception ex) { Program.Log(ex); }
    }

    /// <summary>Deletes every trace of local history.</summary>
    public void Clear()
    {
        _entries.Clear();
        Dirty = false;
        try { File.Delete(FilePath); } catch { /* nothing to delete */ }
    }
}
