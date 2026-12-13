using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace OakBB;

/// <summary>
/// Built-in screenshot tool: captures the page area of one WebView2 pane (the
/// one the omnibox currently targets), saves it as a PNG under
/// Pictures\Oak Browser Screenshots and copies it to the clipboard.
/// Everything stays on this machine — nothing is uploaded anywhere.
/// </summary>
internal static class ScreenshotTool
{
    public static string Folder => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "Oak Browser Screenshots");

    /// <summary>Captures <paramref name="web"/> and reports the result via <paramref name="status"/>.</summary>
    public static async Task<string?> CaptureAsync(WebView2 web, Action<string> status)
    {
        var core = web.CoreWebView2;
        if (core is null)
        {
            status("Nothing to capture yet — the page is still starting");
            return null;
        }

        // CapturePreviewAsync renders the pane's current viewport exactly as shown.
        using var ms = new MemoryStream();
        await core.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, ms);
        byte[] png = ms.ToArray();
        if (png.Length == 0)
        {
            status("Screenshot failed — try again");
            return null;
        }

        Directory.CreateDirectory(Folder);
        string file = Path.Combine(Folder, $"oak-{DateTime.Now:yyyy-MM-dd-HH-mm-ss-fffffff}.png");
        File.WriteAllBytes(file, png);

        // Clipboard copy is the fast path — paste straight into chat, mail, an
        // editor. Best-effort: saving the file is the part that must not fail.
        bool copied = false;
        try
        {
            using var stream = new MemoryStream(png);
            using var img = new Bitmap(stream);
            Clipboard.SetImage(img); // copies (copy:true) — safe after dispose
            copied = true;
        }
        catch { /* clipboard unavailable (e.g. RDP) — the file is still saved */ }

        status(copied
            ? $"📷 Screenshot saved to {Folder} and copied to the clipboard"
            : $"📷 Screenshot saved to {file}");
        return file;
    }
}
