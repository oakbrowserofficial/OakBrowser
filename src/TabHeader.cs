namespace OakBB;

/// <summary>
/// A single clickable tab header, Firefox Proton style: the active tab is a
/// frosted, extra-rounded "floating" card with a favicon; inactive tabs melt
/// into the strip and light up on hover. Dragging it moves the whole window;
/// a click without movement activates the tab.
/// </summary>
public sealed class TabHeader : Control
{
    public bool Active;
    private bool _muted;
    [System.ComponentModel.Browsable(false)]
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public bool Muted
    {
        get => _muted;
        set
        {
            if (_muted == value) return;
            _muted = value;
            AccessibleDescription = value ? "Audio muted" : "";
            Invalidate();
        }
    }

    /// <summary>True while the tab is asleep (Sleeping tabs) — its title is drawn dimmer.</summary>
    public bool Asleep;
    public event EventHandler? Activated;
    public event EventHandler? CloseRequested;
    /// <summary>Fired repeatedly while the user drags the tab to move the window.</summary>
    public event Action<int, int>? WindowDragMove;

    private bool _hoverClose;
    private bool _hoverTab;
    private bool _pressed;
    private bool _draggingWindow;
    private Point _pressPoint;
    private Point _lastCursor;

    /// <summary>The site's favicon for this tab (null = show the Oak logo).</summary>
    [System.ComponentModel.Browsable(false)]
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public Image? Favicon { get => _tabFavicon; set { _tabFavicon = value; Invalidate(); } }
    private Image? _tabFavicon;

    private static Image? _oakLogo;
    /// <summary>Fallback icon for tabs without a site favicon (start page, etc.).</summary>
    private static Image? OakLogo
    {
        get
        {
            if (_oakLogo is null)
            {
                try
                {
                    string path = Path.Combine(AppContext.BaseDirectory, "assets", "logo.png");
                    if (File.Exists(path))
                        using (var original = new Bitmap(path))
                            _oakLogo = new Bitmap(original, new Size(32, 32)); // headroom for HiDPI
                }
                catch { _oakLogo = new Bitmap(1, 1); }
            }
            return _oakLogo;
        }
    }

    public TabHeader()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                 ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        DoubleBuffered = true;
        Height = Ui.S(48);
        Width = Ui.S(220);
        Font = new Font("Segoe UI", 10f);
        Margin = Padding.Empty;
        Cursor = Cursors.Hand;
    }

    protected override void OnTextChanged(EventArgs e) { base.OnTextChanged(e); Invalidate(); }

    private Rectangle CardRect => new(2, Ui.S(4), Width - 4, Height - Ui.S(7));
    private int CloseBoxSize => Ui.S(24);
    private Rectangle CloseRect => new(Width - CloseBoxSize - Ui.S(4), 0, CloseBoxSize, Height);

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        bool glass = Chrome.GlassTabs;
        // Glass: clear to alpha 0 so the Mica backdrop shows around the card;
        // every pixel keeps its alpha, so text must render via GDI+.
        g.Clear(glass ? Color.Transparent : (Parent?.BackColor ?? Theme.Bg));
        if (glass)
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;

        var card = CardRect;
        int d = Math.Max(2, Ui.S(8) * 2); // generous corner radius — pill-like
        using (var path = new System.Drawing.Drawing2D.GraphicsPath())
        {
            path.AddArc(card.X, card.Y, d, d, 180, 90);
            path.AddArc(card.Right - d, card.Y, d, d, 270, 90);
            path.AddArc(card.Right - d, card.Bottom - d, d, d, 0, 90);
            path.AddArc(card.X, card.Bottom - d, d, d, 90, 90);
            path.CloseFigure();

            // The strip behind is a solid color, so alpha fills give the tabs
            // a real frosted-glass transparency instead of flat cards.
            if (Active)
            {
                using var bg = new SolidBrush(_hoverTab ? Theme.Hover : Theme.Surface == Theme.Dark ? Color.FromArgb(82,82,94) : Theme.TabActive);
                g.FillPath(bg, path);
                // Faint edge keeps the floating card defined while translucent.
                using var edge = new Pen(Color.FromArgb(70, Theme.FieldBorder));
                g.DrawPath(edge, path);
            }
            else if (_hoverTab)
            {
                using var bg = new SolidBrush(Color.FromArgb(160, Theme.Hover));
                g.FillPath(bg, path);
            }
        }

        // Favicon — the site's own when known, the Oak logo otherwise.
        int textLeft = card.X + Ui.S(9);
        var favicon = Favicon ?? OakLogo;
        if (favicon is not null && favicon.Width > 1)
        {
            int iy = (Height - Ui.S(18)) / 2;
            g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
            g.DrawImage(favicon, new Rectangle(textLeft, iy, Ui.S(18), Ui.S(18)));
        }
        textLeft += Ui.S(23);
        if (Muted)
        {
            DrawMuteIcon(g, textLeft, Height / 2f);
            textLeft += Ui.S(19);
        }

        // Close ✕ — always on the active tab, on hover for inactive tabs.
        bool showClose = Active || _hoverTab || _hoverClose;
        if (showClose)
        {
            if (_hoverClose)
            {
                using var cb = new SolidBrush(Theme.TabIdle);
                var box = new Rectangle(CloseRect.X + 2, (Height - CloseBoxSize) / 2 + 1, CloseBoxSize - 4, CloseBoxSize - 4);
                int cd = Math.Max(2, Ui.S(5) * 2);
                using var cpath = new System.Drawing.Drawing2D.GraphicsPath();
                cpath.AddArc(box.X, box.Y, cd, cd, 180, 90);
                cpath.AddArc(box.Right - cd, box.Y, cd, cd, 270, 90);
                cpath.AddArc(box.Right - cd, box.Bottom - cd, cd, cd, 0, 90);
                cpath.AddArc(box.X, box.Bottom - cd, cd, cd, 90, 90);
                cpath.CloseFigure();
                g.FillPath(cb, cpath);
            }

            Color closeColor = _hoverClose ? Theme.TextBright : Theme.TextDim;
            if (glass)
            {
                using var closeFont = new Font("Segoe MDL2 Assets", 7.5f);
                using var brush = new SolidBrush(closeColor);
                using var sf = new StringFormat
                {
                    Alignment = StringAlignment.Center,
                    LineAlignment = StringAlignment.Center
                };
                g.DrawString("\uE8BB", closeFont, brush, CloseRect, sf);
            }
            else
            {
                using var closeFont = new Font("Segoe MDL2 Assets", 7.5f, FontStyle.Regular, GraphicsUnit.Point);
                TextRenderer.DrawText(g, "\uE8BB", closeFont, CloseRect,
                    closeColor,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            }
        }

        int textWidth = Width - textLeft - (showClose ? CloseRect.Width + Ui.S(2) : Ui.S(8));
        var textRect = new Rectangle(textLeft, 0, Math.Max(12, textWidth), Height);
        Color titleColor = Active ? Theme.TextBright : (Asleep ? Color.FromArgb(125, Theme.TextDim) : Theme.TextDim);
        if (glass)
        {
            using var brush = new SolidBrush(titleColor);
            using var sf = new StringFormat
            {
                Alignment = StringAlignment.Near,
                LineAlignment = StringAlignment.Center,
                Trimming = StringTrimming.EllipsisCharacter,
                FormatFlags = StringFormatFlags.NoWrap
            };
            g.DrawString(Text, Font, brush, textRect, sf);
        }
        else
        {
            TextRenderer.DrawText(g, Text, Font, textRect, titleColor,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
        }
    }

    private static void DrawMuteIcon(Graphics graphics, int left, float centerY)
    {
        var state = graphics.Save();
        graphics.TranslateTransform(left, centerY);
        float scale = Ui.S(14) / 14f;
        graphics.ScaleTransform(scale, scale);
        using var pen = new Pen(Theme.TextBright, 1.35f)
        {
            LineJoin = System.Drawing.Drawing2D.LineJoin.Round,
            StartCap = System.Drawing.Drawing2D.LineCap.Round,
            EndCap = System.Drawing.Drawing2D.LineCap.Round
        };
        graphics.DrawPolygon(pen, new PointF[] { new(0, -2), new(3, -2), new(7, -5), new(7, 5), new(3, 2), new(0, 2) });
        graphics.DrawLine(pen, 10, -2, 14, 2);
        graphics.DrawLine(pen, 14, -2, 10, 2);
        graphics.Restore(state);
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button == MouseButtons.Left)
        {
            _pressed = true;
            _pressPoint = e.Location;
            _lastCursor = Cursor.Position;
            Capture = true;
        }
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        bool hoverClose = e.X > Width - CloseRect.Width - Ui.S(2);
        if (hoverClose != _hoverClose) { _hoverClose = hoverClose; Invalidate(); }

        if (_pressed && !_draggingWindow &&
            (Math.Abs(e.X - _pressPoint.X) > SystemInformation.DragSize.Width ||
             Math.Abs(e.Y - _pressPoint.Y) > SystemInformation.DragSize.Height))
        {
            _draggingWindow = true;
            _lastCursor = Cursor.Position;
        }
        if (_draggingWindow)
        {
            var cur = Cursor.Position;
            WindowDragMove?.Invoke(cur.X - _lastCursor.X, cur.Y - _lastCursor.Y);
            _lastCursor = cur;
        }
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (e.Button == MouseButtons.Middle)
            CloseRequested?.Invoke(this, EventArgs.Empty);
        else if (e.Button == MouseButtons.Left && !_draggingWindow)
        {
            if (e.X > Width - CloseRect.Width - Ui.S(2)) CloseRequested?.Invoke(this, EventArgs.Empty);
            else Activated?.Invoke(this, EventArgs.Empty);
        }
        _pressed = false;
        _draggingWindow = false;
        Capture = false;
    }

    protected override void OnMouseEnter(EventArgs e)
    {
        base.OnMouseEnter(e);
        if (!_hoverTab) { _hoverTab = true; Invalidate(); }
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        if (_hoverTab) { _hoverTab = false; Invalidate(); }
        if (_hoverClose) { _hoverClose = false; Invalidate(); }
        base.OnMouseLeave(e);
    }
}
