using System.Media;

namespace OakBB;

internal sealed class ScreenshotPreview : Form
{
    private readonly Bitmap _image;
    private readonly System.Windows.Forms.Timer _dismiss = new() { Interval = 3500 };
    private static readonly Lazy<SoundPlayer> Shutter = new(() =>
    {
        using var asset = typeof(ScreenshotPreview).Assembly.GetManifestResourceStream("OakBB.assets.shutter.wav")!;
        var sound = new MemoryStream();
        asset.CopyTo(sound);
        sound.Position = 0;
        return new SoundPlayer(sound);
    });

    public ScreenshotPreview(Form owner, string file)
    {
        using var original = Image.FromFile(file);
        float scale = Math.Min(Ui.S(244) / (float)original.Width, Ui.S(150) / (float)original.Height);
        _image = new Bitmap(original, Math.Max(1, (int)(original.Width * scale)),
            Math.Max(1, (int)(original.Height * scale)));

        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        BackColor = Theme.Panel;
        Padding = new Padding(Ui.S(6));
        int captionHeight = Ui.S(25);
        ClientSize = new Size(Math.Max(Ui.S(168), _image.Width) + Padding.Horizontal,
            _image.Height + captionHeight + Padding.Vertical);

        var picture = new PictureBox { Image = _image, SizeMode = PictureBoxSizeMode.CenterImage, Dock = DockStyle.Fill };
        var caption = new Label
        {
            Text = "Screenshot saved", ForeColor = Theme.TextBright, Dock = DockStyle.Bottom,
            Height = captionHeight, TextAlign = ContentAlignment.MiddleCenter
        };
        Controls.Add(picture);
        Controls.Add(caption);
        picture.Click += (_, _) => Close();
        caption.Click += (_, _) => Close();

        var area = Screen.FromControl(owner).WorkingArea;
        Location = new Point(area.Right - Width - Ui.S(16), area.Bottom - Height - Ui.S(16));
        _dismiss.Tick += (_, _) => Close();
        Shown += (_, _) => _dismiss.Start();
    }

    protected override bool ShowWithoutActivation => true;

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _dismiss.Dispose();
            _image.Dispose();
        }
        base.Dispose(disposing);
    }

    public static void PlayShutter()
    {
        try { Shutter.Value.Play(); }
        catch (Exception ex) { Program.Log(ex); }
    }
}
