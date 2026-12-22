using System.Runtime.InteropServices;

namespace OakBB;

/// <summary>Win32 helpers for Oak Browser's custom (Firefox-style) window chrome.</summary>
public static class Chrome
{
    public const int HTCLIENT = 1;
    public const int HTCAPTION = 2;
    public const int HTLEFT = 10, HTRIGHT = 11, HTTOP = 12, HTTOPLEFT = 13,
                     HTTOPRIGHT = 14, HTBOTTOM = 15, HTBOTTOMLEFT = 16, HTBOTTOMRIGHT = 17;
    private const int WM_NCLBUTTONDOWN = 0x00A1;

    [StructLayout(LayoutKind.Sequential)]
    public struct RECT { public int Left, Top, Right, Bottom; }

    [DllImport("user32.dll")]
    private static extern bool ReleaseCapture();

    [DllImport("user32.dll", EntryPoint = "SendMessageW")]
    private static extern IntPtr SendMessage(IntPtr window, int message, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    public static extern bool IsZoomed(IntPtr hWnd);

    public static void BeginCaptionDrag(IntPtr window, Point cursor)
    {
        int coordinates = (cursor.X & 0xffff) | (cursor.Y << 16);
        ReleaseCapture();
        SendMessage(window, WM_NCLBUTTONDOWN, (IntPtr)HTCAPTION, (IntPtr)coordinates);
    }

    internal static Rectangle FitOnDisplay(Rectangle window, Rectangle from, Rectangle to)
    {
        int width = Math.Min(window.Width, to.Width);
        int height = Math.Min(window.Height, to.Height);
        int x = Math.Clamp(to.Left + (window.Left - from.Left), to.Left, to.Right - width);
        int y = Math.Clamp(to.Top + (window.Top - from.Top), to.Top, to.Bottom - height);
        return new Rectangle(x, y, width, height);
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    [DllImport("dwmapi.dll")]
    private static extern int DwmExtendFrameIntoClientArea(IntPtr hwnd, ref MARGINS margins);

    [StructLayout(LayoutKind.Sequential)]
    public struct MARGINS { public int Left, Right, Top, Bottom; }

    /// <summary>
    /// True when the Windows 11 Mica Alt backdrop is active behind the window —
    /// strip controls then paint with alpha so the blurred wallpaper shows
    /// through and the tabs read as real frosted glass.
    /// </summary>
    public static bool GlassTabs { get; private set; }

    /// <summary>
    /// Master switch for the glass chrome, currently OFF: with the Mica Alt
    /// backdrop active the DWM glass sheet bled through the omnibox pill,
    /// bookmarks bar and other double-buffered GDI+ controls (their theme
    /// colors picked up exactly the glass tint), so the search bar read as
    /// transparent. Flip to true to restore the frosted-glass tab strip once
    /// per-control alpha handling exists.
    /// </summary>
    public const bool EnableGlass = false;

    /// <summary>
    /// Puts the Windows 11 Mica Alt backdrop behind the window (the tinted,
    /// blurred-desktop material designed for tabbed title bars) and reports
    /// whether it succeeded. On older systems nothing changes and the strip
    /// keeps its solid look.
    /// </summary>
    public static void ApplyGlass(IntPtr hwnd, bool dark)
    {
        if (!EnableGlass) return;
        try
        {
            if (Environment.OSVersion.Version.Build < 22621) return; // 22H2+ ships the backdrop attribute
            int backdrop = 4; // DWMSBT_TABBEDWINDOW — Mica Alt
            if (DwmSetWindowAttribute(hwnd, 38, ref backdrop, 4) != 0) return;
            int darkMode = dark ? 1 : 0;
            DwmSetWindowAttribute(hwnd, 20, ref darkMode, 4);
            var m = new MARGINS { Left = -1, Right = -1, Top = -1, Bottom = -1 };
            DwmExtendFrameIntoClientArea(hwnd, ref m);
            GlassTabs = true;
        }
        catch { /* pre-Win11 or DWM refusal — keep the solid strip */ }
    }

    /// <summary>Rounds the window's corners on Windows 11 (harmless no-op on older systems).</summary>
    public static void RoundTopCorners(IntPtr hwnd)
    {
        try { int pref = 2; DwmSetWindowAttribute(hwnd, 33, ref pref, 4); } catch { /* pre-Win11 */ }
    }
}

/// <summary>Plain chrome panel — window dragging is handled manually by MainForm.
/// When the Mica backdrop is active it paints alpha-clear so the glass shows.</summary>
public class CaptionPanel : Panel
{
    public CaptionPanel()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                 ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
    }

    protected override void OnPaintBackground(PaintEventArgs e)
    {
        if (Chrome.GlassTabs) return; // let the DWM backdrop through
        base.OnPaintBackground(e);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        if (Chrome.GlassTabs) { e.Graphics.Clear(Color.Transparent); return; }
        base.OnPaint(e);
    }
}

public class CaptionFlow : FlowLayoutPanel
{
    public CaptionFlow()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                 ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
    }

    protected override void OnPaintBackground(PaintEventArgs e)
    {
        if (Chrome.GlassTabs) return;
        base.OnPaintBackground(e);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        if (Chrome.GlassTabs) { e.Graphics.Clear(Color.Transparent); return; }
        base.OnPaint(e);
    }
}

public class CaptionTable : TableLayoutPanel
{
}

/// <summary>
/// Panel painted with a rounded border — used for the omnibox pill.
/// Capsule mode gives a full pill (radius = half the height), Firefox urlbar style.
/// </summary>
public sealed class RoundedPanel : Panel
{
    public int Radius = 10;
    public Color BorderColor = Theme.FieldBorder;
    public bool Highlight;
    public bool Capsule;
    public Color HighlightColor => Theme.Link;

    public RoundedPanel()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                 ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        g.Clear(Parent?.BackColor ?? Theme.Bg);

        var rect = new Rectangle(0, 0, Width - 1, Height - 1);
        int d = Capsule ? Math.Max(2, Height - 2) : Math.Max(2, Ui.S(Radius) * 2);
        using var path = new System.Drawing.Drawing2D.GraphicsPath();
        path.AddArc(rect.X, rect.Y, d, d, 180, 90);
        path.AddArc(rect.Right - d, rect.Y, d, d, 270, 90);
        path.AddArc(rect.Right - d, rect.Bottom - d, d, d, 0, 90);
        path.AddArc(rect.X, rect.Bottom - d, d, d, 90, 90);
        path.CloseFigure();

        using var fill = new SolidBrush(BackColor);
        g.FillPath(fill, path);
        using var pen = new Pen(Highlight ? HighlightColor : BorderColor, Highlight ? 2f : 1f);
        g.DrawPath(pen, path);
    }
}

/// <summary>
/// Flat icon button in the Firefox style: a glyph centered in the control, with a
/// rounded hover box behind it. Uses the Segoe MDL2 Assets icon font by default,
/// or Segoe UI for text glyphs ("＋"). FullBleed turns it into a caption button
/// (─ □ ✕) whose hover fills the whole control.
/// </summary>
public sealed class GlyphButton : Control
{
    public string Glyph = "";
    public string FontFamily = "Segoe MDL2 Assets";
    public float GlyphSize = 10f;
    public bool DrawDownloadIcon;
    /// <summary>Caption-button mode: hover fills the entire control with no rounding.</summary>
    public bool FullBleed;
    public Color? HoverBackColor;
    public Color? HoverForeColor;

    private bool _hover;

    /// <summary>
    /// Set only for buttons inside the glass tab strip: they paint alpha-clear
    /// over the Mica backdrop. Toolbar buttons stay opaque.
    /// </summary>
    public bool Glass;

    public GlyphButton()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                 ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        Cursor = Cursors.Hand;
        TabStop = false;
    }

    protected override void OnTextChanged(EventArgs e) { base.OnTextChanged(e); Invalidate(); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        bool glass = Chrome.GlassTabs && Glass;
        g.Clear(glass ? Color.Transparent : (Parent?.BackColor ?? Theme.Bg));
        // Over the DWM backdrop every pixel keeps per-pixel alpha, so text must
        // go through GDI+ (GDI's TextRenderer writes alpha=0 and would vanish).
        g.TextRenderingHint = glass
            ? System.Drawing.Text.TextRenderingHint.AntiAliasGridFit
            : System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;

        if (_hover && Enabled)
        {
            var hoverBack = HoverBackColor ?? Theme.Hover;
            using var b = new SolidBrush(glass ? Color.FromArgb(110, hoverBack) : hoverBack);
            if (FullBleed)
            {
                g.FillRectangle(b, 0, 0, Width, Height);
            }
            else
            {
                int d = Math.Max(2, Ui.S(8) * 2);
                var r = new Rectangle(1, 1, Width - 3, Height - 3);
                using var path = new System.Drawing.Drawing2D.GraphicsPath();
                path.AddArc(r.X, r.Y, d, d, 180, 90);
                path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
                path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
                path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
                path.CloseFigure();
                g.FillPath(b, path);
            }
        }

        Color fore = Enabled ? (_hover ? HoverForeColor ?? ForeColor : ForeColor)
                             : Color.FromArgb(128, ForeColor);
        if (DrawDownloadIcon)
        {
            var state = g.Save();
            g.TranslateTransform(Width / 2f, Height / 2f);
            float scale = Ui.S(16) / 18f;
            g.ScaleTransform(scale, scale);
            using var pen = new Pen(fore, 1.55f)
            {
                StartCap = System.Drawing.Drawing2D.LineCap.Round,
                EndCap = System.Drawing.Drawing2D.LineCap.Round,
                LineJoin = System.Drawing.Drawing2D.LineJoin.Round
            };
            g.DrawLine(pen, 0, -8, 0, 3);
            g.DrawLines(pen, new PointF[] { new(-5, -1), new(0, 4), new(5, -1) });
            using var tray = new System.Drawing.Drawing2D.GraphicsPath();
            tray.AddLine(-7, 5, -7, 7);
            tray.AddBezier(-7, 7, -7, 8, -6, 8, -5, 8);
            tray.AddLine(-5, 8, 5, 8);
            tray.AddBezier(5, 8, 6, 8, 7, 8, 7, 7);
            tray.AddLine(7, 7, 7, 5);
            g.DrawPath(pen, tray);
            g.Restore(state);
            return;
        }
        using var font = new Font(FontFamily, GlyphSize, FontStyle.Regular,
                                  GraphicsUnit.Point);
        if (glass)
        {
            using var brush = new SolidBrush(fore);
            using var sf = new StringFormat
            {
                Alignment = StringAlignment.Center,
                LineAlignment = StringAlignment.Center,
                FormatFlags = StringFormatFlags.NoWrap
            };
            g.DrawString(Glyph, font, brush, ClientRectangle, sf);
        }
        else
        {
            TextRenderer.DrawText(g, Glyph, font, ClientRectangle, fore,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter |
                TextFormatFlags.NoPadding);
        }
    }

    protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { _hover = false; Invalidate(); base.OnMouseLeave(e); }
    protected override void OnMouseDown(MouseEventArgs e) { if (e.Button == MouseButtons.Left) Invalidate(); base.OnMouseDown(e); }
    protected override void OnMouseUp(MouseEventArgs e) { Invalidate(); base.OnMouseUp(e); }
    protected override void OnEnabledChanged(EventArgs e) { base.OnEnabledChanged(e); Invalidate(); }
}

/// <summary>
/// The protection shield in the toolbar — the embedded assets\shield.png icon
/// (green shield + check mark), tinted to the current status color at draw
/// time. Falls back to a drawn shield if the asset is missing. Clicking it
/// opens the Security Center.
/// </summary>
public sealed class ShieldButton : Control
{
    private bool _hover;
    private static Bitmap? _icon;
    private static readonly Dictionary<string, Bitmap> _tintCache = new();

    /// <summary>Semantic status colors: green = every protection on, red = something is off.</summary>
    public static readonly Color SecureGreen = Color.FromArgb(92, 184, 92);  // #5CB85C
    public static readonly Color DangerRed = Color.FromArgb(229, 57, 53);    // #E53935

    /// <summary>Cool→warm escalation steps: each protection switched OFF in
    /// the Security Center moves the shield one step toward red.</summary>
    public static readonly Color AlertLightGreen  = Color.FromArgb(129, 199, 132); // #81C784
    public static readonly Color AlertYellow      = Color.FromArgb(253, 216, 53);  // #FDD835
    public static readonly Color AlertOrange      = Color.FromArgb(251, 140, 0);   // #FB8C00
    public static readonly Color AlertBurntOrange = Color.FromArgb(204, 85, 0);    // #CC5500

    /// <summary>Shield color for how many protections are switched OFF: all
    /// on = the classic green, then lighter green → yellow → orange → burnt
    /// orange as you turn more off, red when every protection is off. Red is
    /// also the compromised state (blocklists not loaded). The mark always
    /// stays the check — the color carries the state.</summary>
    public static Color ColorForProtectionsOff(int off) => off switch
    {
        <= 0 => SecureGreen,
        1    => AlertLightGreen,
        2    => AlertYellow,
        3    => AlertOrange,
        4    => AlertBurntOrange,
        _    => DangerRed,
    };

    /// <summary>Current status color — MainForm drives this from the engine state.</summary>
    public Color StatusColor = SecureGreen;

    public ShieldButton()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                 ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        Cursor = Cursors.Hand;
        TabStop = false;
    }

    /// <summary>The embedded coverage map: white RGB + alpha carries the shape,
    /// so any status color can be applied at tint time.</summary>
    private static Bitmap? Icon
    {
        get
        {
            if (_icon is not null) return _icon;
            try
            {
                using var s = typeof(ShieldButton).Assembly.GetManifestResourceStream("OakBB.assets.shield.png");
                if (s is not null)
                {
                    using var image = new Bitmap(s);
                    const int maxSize = 192;
                    float scale = Math.Min(1f, maxSize / (float)Math.Max(image.Width, image.Height));
                    _icon = new Bitmap(image, Math.Max(1, (int)Math.Round(image.Width * scale)),
                        Math.Max(1, (int)Math.Round(image.Height * scale)));
                }
            }
            catch { /* fall back to the drawn shield */ }
            return _icon;
        }
    }

    /// <summary>Recolors the coverage map to a status color (cached per color+alpha).</summary>
    private static Bitmap? GetTinted(Color color, float alphaScale)
    {
        var coverage = Icon;
        if (coverage is null) return null;
        string key = $"{color.R},{color.G},{color.B}:{alphaScale}";
        if (_tintCache.TryGetValue(key, out var cached)) return cached;

        Bitmap tinted;
        try
        {
            tinted = new Bitmap(coverage.Width, coverage.Height, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            var rect = new Rectangle(0, 0, coverage.Width, coverage.Height);
            var sd = coverage.LockBits(rect, System.Drawing.Imaging.ImageLockMode.ReadOnly,
                                       System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            var dd = tinted.LockBits(rect, System.Drawing.Imaging.ImageLockMode.WriteOnly,
                                     System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            int len = Math.Min(sd.Stride, dd.Stride) * coverage.Height;
            var src = new byte[len];
            System.Runtime.InteropServices.Marshal.Copy(sd.Scan0, src, 0, len);
            var dst = new byte[len];
            for (int i = 0; i + 3 < len; i += 4)
            {
                dst[i] = color.B;
                dst[i + 1] = color.G;
                dst[i + 2] = color.R;
                dst[i + 3] = (byte)Math.Round(src[i + 3] * alphaScale);
            }
            System.Runtime.InteropServices.Marshal.Copy(dst, 0, dd.Scan0, len);
            coverage.UnlockBits(sd);
            tinted.UnlockBits(dd);
        }
        catch { return null; }

        _tintCache[key] = tinted;
        return tinted;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        g.Clear(Parent?.BackColor ?? Theme.Bg);

        if (_hover && Enabled)
        {
            using var hb = new SolidBrush(Theme.Hover);
            int d = Math.Max(2, Ui.S(8) * 2);
            var r = new Rectangle(1, 1, Width - 3, Height - 3);
            using var path = new System.Drawing.Drawing2D.GraphicsPath();
            path.AddArc(r.X, r.Y, d, d, 180, 90);
            path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            g.FillPath(hb, path);
        }

        var icon = GetTinted(StatusColor, Enabled ? 1f : 0.5f);
        if (icon is null) { DrawVectorShield(g, Enabled ? StatusColor : Color.FromArgb(128, StatusColor)); return; }

        int pad = Ui.S(6);
        float scale = Math.Min((Width - pad * 2f) / icon.Width, (Height - pad * 2f) / icon.Height);
        float w = icon.Width * scale, h = icon.Height * scale;
        g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
        using var attrs = new System.Drawing.Imaging.ImageAttributes();
        attrs.SetWrapMode(System.Drawing.Drawing2D.WrapMode.TileFlipXY); // no edge halo when scaling down
        g.DrawImage(icon, new Rectangle((int)Math.Round((Width - w) / 2f), (int)Math.Round((Height - h) / 2f),
                                        (int)Math.Round(w), (int)Math.Round(h)),
                    0, 0, icon.Width, icon.Height, GraphicsUnit.Pixel, attrs);
    }

    /// <summary>Hand-drawn fallback (used only when the embedded asset is missing).</summary>
    private void DrawVectorShield(Graphics g, Color status)
    {
        // Shield outline — the classic protection emblem: gently dipped top
        // edge, softly rounded top corners and sides that sweep down to a
        // pointed tip (proportions match the reference icon).
        float sw = Ui.Sf(21), sh = sw * 1.21f;      // slightly taller than wide
        float x0 = (Width - sw) / 2f, y0 = (Height - sh) / 2f;
        float cx = Width / 2f;
        float rad = sw * 0.15f;                     // softly rounded top corners
        float dip = sh * 0.04f;                     // top edge bows down a touch

        using var shield = new System.Drawing.Drawing2D.GraphicsPath();
        shield.StartFigure();
        shield.AddBezier(new PointF(x0 + rad, y0),
                         new PointF(cx, y0 + dip),
                         new PointF(cx, y0 + dip),
                         new PointF(x0 + sw - rad, y0));                        // dipped top edge
        shield.AddArc(x0 + sw - rad * 2f, y0, rad * 2f, rad * 2f, 270, 90);     // top-right corner
        shield.AddBezier(new PointF(x0 + sw, y0 + rad),
                         new PointF(x0 + sw, y0 + sh * 0.55f),
                         new PointF(cx + sw * 0.20f, y0 + sh * 0.83f),
                         new PointF(cx, y0 + sh));                              // right side → point
        shield.AddBezier(new PointF(cx, y0 + sh),
                         new PointF(cx - sw * 0.20f, y0 + sh * 0.83f),
                         new PointF(x0, y0 + sh * 0.55f),
                         new PointF(x0, y0 + rad));                             // left side ← point
        shield.AddArc(x0, y0, rad * 2f, rad * 2f, 180, 90);                     // top-left corner
        shield.CloseFigure();

        // Bold check mark — chunky arms with flat-cut ends, sitting just above
        // the shield's visual center.
        using var shieldPen = new Pen(status, sw * 0.10f);
        shieldPen.LineJoin = System.Drawing.Drawing2D.LineJoin.Round;
        g.DrawPath(shieldPen, shield);
        using var markPen = new Pen(status, sw * 0.152f);
        markPen.LineJoin = System.Drawing.Drawing2D.LineJoin.Round;
        markPen.StartCap = markPen.EndCap = System.Drawing.Drawing2D.LineCap.Flat;
        var check = new[]
        {
            new PointF(cx - sw * 0.22f,  y0 + sh * 0.435f),
            new PointF(cx - sw * 0.03f,  y0 + sh * 0.555f),
            new PointF(cx + sw * 0.225f, y0 + sh * 0.275f)
        };
        g.DrawLines(markPen, check);
    }

    protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { _hover = false; Invalidate(); base.OnMouseLeave(e); }
}

/// <summary>Dark menus for the ☰ button.</summary>
public sealed class DarkMenuRenderer : ToolStripProfessionalRenderer
{
    public DarkMenuRenderer() : base(new DarkMenuColors()) { }

    protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e)
    {
        if (e.Item.Enabled && (e.Item.Selected || e.Item.Pressed))
        {
            using var b = new SolidBrush(Theme.Hover);
            e.Graphics.FillRectangle(b, 1, 1, e.Item.Width - 2, e.Item.Height - 2);
        }
    }
}

internal sealed class DarkMenuColors : ProfessionalColorTable
{
    public override Color MenuItemSelected => Theme.Hover;
    public override Color MenuItemBorder => Theme.Hover;
    public override Color ToolStripDropDownBackground => Theme.Panel;
    public override Color ImageMarginGradientBegin => Theme.Panel;
    public override Color ImageMarginGradientMiddle => Theme.Panel;
    public override Color ImageMarginGradientEnd => Theme.Panel;
    public override Color MenuBorder => Theme.TabIdle;
    public override Color SeparatorDark => Theme.TabIdle;
    public override Color SeparatorLight => Theme.TabIdle;
    public override Color MenuItemSelectedGradientBegin => Theme.TabActive;
    public override Color MenuItemSelectedGradientEnd => Theme.TabActive;
    public override Color MenuItemPressedGradientBegin => Theme.TabActive;
    public override Color MenuItemPressedGradientEnd => Theme.TabActive;

    // Checked menu items get a filled box in the theme color. Without these
    // overrides the check falls back to the system highlight color — a pale
    // blue square that looks out of place on the dark menus.
    public override Color CheckBackground => Theme.TabActive;
    public override Color CheckSelectedBackground => Theme.TabActive;
    public override Color CheckPressedBackground => Theme.TabActive;
}

internal sealed class EngineButton : Button
{
    private readonly Dictionary<string, Bitmap> _logos = new();
    internal Image? LogoFor(string id) => _logos.GetValueOrDefault(id);
    public EngineButton()
    {
        DoubleBuffered = true;
        Cursor = Cursors.Hand;
        AccessibleRole = AccessibleRole.ButtonDropDown;
        foreach (var engine in SearchEngines.All)
        {
            if (engine.Id == "duckduckgo") continue;
            using var stream = typeof(EngineButton).Assembly.GetManifestResourceStream($"OakBB.assets.engine-{engine.Id}.png");
            if (stream == null) continue;
            using var logo = Image.FromStream(stream);
            _logos[engine.Id] = new Bitmap(logo);
        }
        try
        {
            using var image = Image.FromFile(Path.Combine(AppContext.BaseDirectory, "assets", "ddg.png"));
            _logos["duckduckgo"] = new Bitmap(image);
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or OutOfMemoryException) { }
    }
    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            foreach (var logo in _logos.Values) logo.Dispose();
            _logos.Clear();
        }
        base.Dispose(disposing);
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Theme.Bg2);
        g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        int d = Ui.S(12);
        if (Width <= d || Height <= d) return;
        using var path = new System.Drawing.Drawing2D.GraphicsPath();
        path.AddArc(0,0,d,d,180,90);
        path.AddArc(Width-d-1,0,d,d,270,90);
        path.AddArc(Width-d-1,Height-d-1,d,d,0,90);
        path.AddArc(0,Height-d-1,d,d,90,90);
        path.CloseFigure();
        using var bg = new SolidBrush(Focused || ClientRectangle.Contains(PointToClient(MousePosition))
            ? Theme.Hover : Theme.Surface == Theme.Dark ? Theme.Panel : Theme.Bg);
        g.FillPath(bg,path);
        var engine = SearchEngines.Current;
        int side = Ui.S(18);
        var rect = new Rectangle(Ui.S(6),(Height-side)/2,side,side);
        if (_logos.TryGetValue(engine.Id, out var logo))
        {
            g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
            g.DrawImage(logo,rect);
        }
        else
        {
            using var fill = new SolidBrush(engine.Fallback);
            g.FillEllipse(fill,rect);
            using var font = new Font("Segoe UI",9f,FontStyle.Bold);
            TextRenderer.DrawText(g,engine.Name[..1],font,rect,Color.White,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
        }
        using var pen = new Pen(Theme.TextBright,Ui.Sf(1.2f));
        int x = Width-Ui.S(12), y = Height/2;
        g.DrawLines(pen,new Point[]{new(x-Ui.S(4),y-Ui.S(2)),new(x,y+Ui.S(2)),new(x+Ui.S(4),y-Ui.S(2))});
    }
}
