using System.Threading;

namespace OakBB;

internal static class Program
{
    private static Mutex? _instanceMutex;

    [STAThread]
    private static void Main()
    {
        Velopack.VelopackApp.Build().SetAutoApplyOnStartup(false).Run();
        // One Oak Browser at a time — a second instance would fight over the
        // WebView2 user-data folder and end up with a blank window.
        _instanceMutex = new Mutex(true, @"Local\OakBrowser.SingleInstance", out bool isNew);
        if (!isNew) return;

        // One-time carry-over of pre-rename data: %APPDATA%\OakBB and
        // %LOCALAPPDATA%\OakBB became "Oak Browser", so existing settings,
        // history, wallpapers and user blocklists survive the rename.
        MigrateLegacyDataFolders();

        ApplicationConfiguration.Initialize();

        // Never crash silently: log everything to %LOCALAPPDATA%\Oak Browser\debug.log
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.ThreadException += (_, e) => Log(e.Exception);
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Log(e.ExceptionObject as Exception);

        AppSettings.Load();
        SetWebViewBackground();
        Application.Run(new MainForm());
    }

    internal static void SetWebViewBackground() =>
        Environment.SetEnvironmentVariable("WEBVIEW2_DEFAULT_BACKGROUND_COLOR", $"{Theme.Bg2.ToArgb():X8}");

    /// <summary>
    /// One-time move of the pre-rename data folders (%APPDATA%\OakBB and
    /// %LOCALAPPDATA%\OakBB) to "Oak Browser". A missing destination gets the
    /// old folder moved whole; an existing one (the %LOCALAPPDATA% side already
    /// holds the WebView2 profile) is merged — only entries it doesn't have yet
    /// are carried across. Never fatal: failures are logged and the old folder
    /// is left in place rather than deleted.
    /// </summary>
    private static void MigrateLegacyDataFolders()
    {
        foreach (var root in new[] { Environment.SpecialFolder.ApplicationData,
                                     Environment.SpecialFolder.LocalApplicationData })
        {
            try
            {
                string oldDir = Path.Combine(Environment.GetFolderPath(root), "OakBB");
                if (!Directory.Exists(oldDir)) continue;

                string newDir = Path.Combine(Environment.GetFolderPath(root), "Oak Browser");
                if (!Directory.Exists(newDir))
                {
                    Directory.Move(oldDir, newDir);
                    continue;
                }

                foreach (string src in Directory.EnumerateFileSystemEntries(oldDir).ToArray())
                {
                    string dst = Path.Combine(newDir, Path.GetFileName(src));
                    if (Directory.Exists(dst) || File.Exists(dst)) continue;
                    Directory.Move(src, dst);
                }
                Directory.Delete(oldDir); // only succeeds once nothing is left inside
            }
            catch (Exception ex) { Log(ex); }
        }
    }

    internal static void Log(Exception? ex)
    {
        if (ex is null) return;
        try
        {
            lock (_logLock)
            {
                string dir = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Oak Browser");
                Directory.CreateDirectory(dir);
                File.AppendAllText(Path.Combine(dir, "debug.log"),
                    $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {ex.GetType().Name}: {ex.Message}\n" +
                    (ex.StackTrace ?? "  (no stack)") + "\n\n");
            }
        }
        catch { /* logging must never crash the app */ }
    }

    /// <summary>Performance trace line into the same debug log: "[ts] PERF …".</summary>
    internal static void Mark(string message)
    {
        try
        {
            lock (_logLock)
            {
                string dir = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Oak Browser");
                Directory.CreateDirectory(dir);
                File.AppendAllText(Path.Combine(dir, "debug.log"),
                    $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}] PERF {message}\n");
            }
        }
        catch { /* logging must never crash the app */ }
    }

    private static readonly object _logLock = new();
}
