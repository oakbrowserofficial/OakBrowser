using System.Net;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace OakBB;

/// <summary>Oak Browser main window: tab strip, toolbar with DuckDuckGo omnibox, tabs, status bar.</summary>
public sealed class MainForm : Form
{
    private const string HomeUrl = "http://oakbb.home/index.html";
    private const string BugReportUrl = "http://oakbb.home/bugreport.html";
    private const string SettingsUrl = "http://oakbb.home/settings.html";

    private readonly SecurityEngine _engine = new();
    private readonly HomeBridge _bridge;
    private readonly Lazy<BugReportSpelling> _bugReportSpelling = new();
    private readonly HistoryStore _history = new();
    private readonly List<BrowserTab> _tabs = new();
    private readonly List<string> _closedTabs = new();
    private BrowserTab? _active;
    private BrowserTab? _warm;      // preloaded next tab: engine ready, start page rendered off-screen
    private bool _warmReady;
    private CoreWebView2Environment? _env;
    private readonly Task<CoreWebView2Environment> _startupEnvironment;
    private SecurityDialog? _security;

    // UI
    private readonly CaptionPanel _tabStrip = new();
    private readonly CaptionFlow _tabsFlow = new();
    private readonly GlyphButton _btnNewTab = new();
    private readonly GlyphButton _btnMin = new(), _btnMax = new(), _btnClose = new();
    private readonly CaptionPanel _toolbar = new();
    private readonly TextBox _omnibox = new();
    private readonly RoundedPanel _omniPill = new();
    private readonly ShieldButton _shield = new();
    private readonly GlyphButton _btnDownloads = new();
    private readonly GlyphButton _btnBookmarks = new();
    private readonly EngineButton _engineButton = new();
    private readonly Button _bookmarkStar = new();
    private bool _pageBookmarked;
    private readonly ContextMenuStrip _menu = new();
    private readonly ToolTip _tips = new() { InitialDelay = 400 };

    // Live re-theming registries: everything that must follow the surface color.
    private readonly List<Control> _bgControls = new();
    private readonly List<Control> _panelControls = new();
    private readonly List<GlyphButton> _navButtons = new();
    private readonly List<GlyphButton> _glyphButtons = new();
    private TableLayoutPanel? _toolTable;
    private readonly Panel _content = new();
    private ScreenshotPreview? _screenshotPreview;

    /// <summary>Periodic sweep that suspends inactive tabs (Sleeping tabs).</summary>
    private readonly System.Windows.Forms.Timer _sleepTimer = new() { Interval = 30_000 };

    /// <summary>Update checks: one ~45 s after launch, then every 6 hours.</summary>
    private readonly System.Windows.Forms.Timer _updateTimer = new() { Interval = 45_000 };
    private ToolStripMenuItem? _checkUpdatesItem;
    private ToolStripMenuItem? _updateItem;
    private UpdateChecker.UpdateInfo? _pendingUpdate;
    private bool _installingUpdate;
    private int _updateCheckId;

    /// <summary>
    /// The pane the omnibox and nav buttons act on — with split view, the side
    /// used last. Null or stale = the active tab's main pane.
    /// </summary>
    private WebView2? _omniTarget;

    public MainForm()
    {
        var boot = System.Diagnostics.Stopwatch.StartNew();
        Ui.Init(DeviceDpi);
        _startupEnvironment = CreateStartupEnvironmentAsync();
        _bridge = new HomeBridge(this);

        // Sleeping tabs: a background sweep suspends inactive tabs to free memory.
        _sleepTimer.Tick += (_, _) => _ = SweepSleepAsync();
        _sleepTimer.Start();

        // Automatic updates: a quiet check shortly after launch, then every 6 h.
        // A found update surfaces in the ☰ menu — never a silent install.
        _updateTimer.Tick += async (_, _) =>
        {
            _updateTimer.Stop();
            await RunUpdateCheckAsync(manual: false);
            if (IsDisposed) return;
            _updateTimer.Interval = (int)TimeSpan.FromHours(6).TotalMilliseconds;
            _updateTimer.Start();
        };
        _updateTimer.Start();

        // Restore saved protection toggles before any request can be screened.
        _engine.BlockAds = AppSettings.State.Ads;
        _engine.BlockTrackers = AppSettings.State.Trackers;
        _engine.BlockThreats = AppSettings.State.Threats;
        _engine.BlockIpNavigation = AppSettings.State.IpNav;
        _engine.BlockThirdPartyCookies = AppSettings.State.ThirdPartyCookies;

        Text = "Oak Browser";
        Icon = LoadAppIcon();
        StartPosition = FormStartPosition.CenterScreen;
        Size = new Size(1280, 840);
        MinimumSize = new Size(840, 560);
        BackColor = Theme.Bg;
        ForeColor = Theme.TextBright;
        Font = new Font("Segoe UI", 9.5f);
        KeyPreview = true;
        KeyDown += OnKeyDown;

        BuildUi();
        BuildMenu();
        _engine.StatsChanged += OnEngineStats;
        OnEngineStats();
        Theme.Changed += OnThemeChanged;
        OnThemeChanged();

        // First launch: defaults already have every blocker enabled — say so.
        if (AppSettings.FirstRun)
            SetStatus("Welcome to Oak Browser — every protection is on");

        Program.Mark($"MainForm constructed {boot.ElapsedMilliseconds} ms after start");
    }

    // ------------------------------------------------------------------ UI

    private void BuildUi()
    {
        SuspendLayout();

        // Tab strip — doubles as the custom title bar ------------------------
        _tabStrip.Dock = DockStyle.Top;
        _tabStrip.Height = Ui.S(48);
        _tabStrip.BackColor = Theme.Bg;
        _bgControls.Add(_tabStrip);
        _bgControls.Add(this);

        _btnNewTab.Glyph = "＋";
        _btnNewTab.FontFamily = "Segoe UI";
        _btnNewTab.GlyphSize = 12f;
        _btnNewTab.Glass = true; // strip button — frosted over the Mica backdrop
        _btnNewTab.Size = new Size(Ui.S(32), Ui.S(32));
        _btnNewTab.ForeColor = Theme.TextDim;
        _btnNewTab.Margin = new Padding(2, Ui.S(8), 2, 0);
        _btnNewTab.Click += (_, _) => NewTab();
        _glyphButtons.Add(_btnNewTab);

        // ＋ lives inside the tab flow, kept right after the last tab (NewTab reorders it).
        _tabsFlow.Controls.Add(_btnNewTab);

        _tabsFlow.Dock = DockStyle.Fill;
        _tabsFlow.WrapContents = false;
        _tabsFlow.BackColor = Theme.Bg;
        _tabsFlow.Padding = new Padding(4, 0, 2, 0); // tabs flush with the top, drag strip below
        _tabsFlow.Resize += (_, _) => RelayoutTabs();
        _tabsFlow.MouseDown += DragTitleBar;
        _tabStrip.MouseDown += DragTitleBar;
        _bgControls.Add(_tabsFlow);

        // Window buttons (─ □ ✕) pinned at the right, Firefox-style
        var winBtns = new CaptionPanel { Dock = DockStyle.Right, Width = Ui.S(46) * 3, BackColor = Theme.Bg };
        MakeWindowButton(_btnClose, "\uE8BB", (_, _) => Close(), closeButton: true);
        MakeWindowButton(_btnMax, "\uE922", (_, _) => ToggleMaximize(), closeButton: false);
        MakeWindowButton(_btnMin, "\uE921", (_, _) => WindowState = FormWindowState.Minimized, closeButton: false);
        _btnClose.Glass = _btnMax.Glass = _btnMin.Glass = true; // strip buttons
        winBtns.Controls.AddRange(new Control[] { _btnClose, _btnMax, _btnMin });
        _bgControls.Add(winBtns);
        _glyphButtons.AddRange(new[] { _btnClose, _btnMax, _btnMin });

        // ＋ flows right after the last tab
        _tabStrip.Controls.Add(_tabsFlow);
        _tabStrip.Controls.Add(winBtns);

        // Toolbar ----------------------------------------------------------
        _toolbar.Dock = DockStyle.Top;
        _toolbar.Height = Ui.S(46);
        _toolbar.BackColor = Theme.Bg;

        var toolTable = new CaptionTable { Dock = DockStyle.Fill, BackColor = Theme.Bg, ColumnCount = 3, RowCount = 1, Padding = new Padding(Ui.S(5), Ui.S(5), Ui.S(5), Ui.S(5)) };
        toolTable.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        toolTable.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        toolTable.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        toolTable.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        _toolTable = toolTable;
        _bgControls.Add(toolTable);

        var navFlow = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, WrapContents = false, BackColor = Theme.Bg, Margin = Padding.Empty };
        var back = MakeNavButton("\uE72B", "Back (Alt+←)");
        var fwd = MakeNavButton("\uE72A", "Forward");
        var reload = MakeNavButton("\uE72C", "Reload (Ctrl+R)");
        back.Click += (_, _) => { var w = TargetWeb; if (w?.CoreWebView2?.CanGoBack == true) w.CoreWebView2.GoBack(); };
        fwd.Click += (_, _) => { var w = TargetWeb; if (w?.CoreWebView2?.CanGoForward == true) w.CoreWebView2.GoForward(); };
        reload.Click += (_, _) => { try { TargetWeb?.CoreWebView2?.Reload(); } catch { } };
        navFlow.Controls.AddRange(new Control[] { back, fwd, reload });
        _navButtons.AddRange(new[] { back, fwd, reload });
        _bgControls.Add(navFlow);

        // Rounded omnibox: address/search box
        _omniPill.Dock = DockStyle.Fill;
        _omniPill.Capsule = false;
        _omniPill.Radius = 8;
        _omniPill.BackColor = Theme.Bg2;
        _omniPill.BorderColor = Color.Transparent; // no outline — Firefox-style borderless urlbar
        _omniPill.Margin = Padding.Empty;
        _omniPill.Padding = new Padding(Ui.S(4), Ui.S(3), Ui.S(4), Ui.S(3));

        _omnibox.Dock = DockStyle.Fill;
        _omnibox.Font = new Font("Segoe UI", 11f);
        _omnibox.BackColor = Theme.Bg2;
        _omnibox.ForeColor = Theme.TextBright;
        _omnibox.BorderStyle = BorderStyle.None;
        RefreshSearchButton();
        _omnibox.KeyDown += OnOmniboxKeyDown;
        // Defer so the click's caret placement doesn't override us: clicking the
        // omnibox selects the whole address — typing instantly replaces it.
        _omnibox.GotFocus += (_, _) => BeginInvoke(() => _omnibox.SelectAll());

        var input = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Bg2 };
        input.Controls.Add(_omnibox);
        input.Resize += (_, _) => input.Padding = new Padding(Ui.S(6),
            Math.Max(0, (input.Height - _omnibox.PreferredHeight) / 2), 0, 0);
        _engineButton.Dock = DockStyle.Left;
        _engineButton.Width = Ui.S(50);
        _engineButton.Click += (_, _) => ShowEngineMenu();
        _bookmarkStar.Dock = DockStyle.Right;
        _bookmarkStar.Width = Ui.S(32);
        _bookmarkStar.FlatStyle = FlatStyle.Flat;
        _bookmarkStar.FlatAppearance.BorderSize = 0;
        _bookmarkStar.Paint += PaintBookmarkStar;
        _bookmarkStar.Cursor = Cursors.Hand;
        _bookmarkStar.Click += (_, _) =>
        {
            var web = TargetWeb;
            if (CanBookmark(web)) SaveBookmark(web);
            else if (web?.Source is { } uri && IsBookmarkable(uri) &&
                     AppSettings.State.Bookmarks?.FirstOrDefault(b => b?.Url == uri.AbsoluteUri) is { } bookmark)
                RemoveBookmark(bookmark);
        };
        _omniPill.Controls.Add(input);
        _omniPill.Controls.Add(_bookmarkStar);
        _omniPill.Controls.Add(_engineButton);
        _omnibox.Enter += (_, _) => { _omniPill.Highlight = true; _omniPill.Invalidate(); };
        _omnibox.Leave += (_, _) => { _omniPill.Highlight = false; _omniPill.Invalidate(); };

        var omniWrap = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Bg, Margin = Padding.Empty };
        omniWrap.Controls.Add(_omniPill);
        omniWrap.SizeChanged += (_, _) => {
            int width = toolTable.ClientSize.Width;
            int inset = Math.Min(width / 8, (width - Ui.S(480)) / 2);
            omniWrap.Padding = new Padding(Math.Max(Ui.S(6), inset - omniWrap.Left), 0,
                Math.Max(Ui.S(6), inset - (width - omniWrap.Right)), 0);
        };
        _bgControls.Add(omniWrap);

        // Right cluster: downloads · shield · menu — LibreWolf toolbar style.
        _btnDownloads.DrawDownloadIcon = true;
        _btnDownloads.Size = new Size(Ui.S(34), Ui.S(36));
        _btnDownloads.Margin = new Padding(Ui.S(2), 0, Ui.S(2), 0);
        _btnDownloads.Click += (_, _) => ShowDownloads();
        RefreshDownloadsButton();
        _glyphButtons.Add(_btnDownloads);

        // Bookmarks menu for the current Windows profile.
        _btnBookmarks.Glyph = "\uE8F1"; // Library (book) glyph
        _btnBookmarks.GlyphSize = 11f;
        _btnBookmarks.Size = new Size(Ui.S(34), Ui.S(36));
        _btnBookmarks.Margin = new Padding(Ui.S(2), 0, Ui.S(2), 0);
        _btnBookmarks.ForeColor = Theme.TextDim;
        _btnBookmarks.Click += (_, _) => ShowBookmarks();
        _tips.SetToolTip(_btnBookmarks, "Bookmarks");
        _glyphButtons.Add(_btnBookmarks);

        _shield.Size = new Size(Ui.S(34), Ui.S(36));
        _shield.Margin = new Padding(Ui.S(2), 0, Ui.S(2), 0);
        _shield.Click += (_, _) => ShowSecurity();
        _tips.SetToolTip(_shield, "Security Center");

        var menuBtn = MakeNavButton("\uE700", "Menu");
        menuBtn.Click += (_, _) => ShowMainMenu(menuBtn);

        var rightFlow = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, WrapContents = false, BackColor = Theme.Bg, Margin = Padding.Empty };
        rightFlow.Controls.Add(_btnDownloads);
        rightFlow.Controls.Add(_btnBookmarks);
        rightFlow.Controls.Add(_shield);
        rightFlow.Controls.Add(menuBtn);
        UpdateShieldStatus(); // green/red from the saved protection state
        _bgControls.Add(rightFlow);

        toolTable.Controls.Add(navFlow, 0, 0);
        toolTable.Controls.Add(omniWrap, 1, 0);
        toolTable.Controls.Add(rightFlow, 2, 0);
        _toolbar.Controls.Add(toolTable);

        // Content ------------------------------------------------------------
        _content.Dock = DockStyle.Fill;
        _content.BackColor = Theme.Bg2;

        Controls.Add(_content);
        Controls.Add(_toolbar);
        Controls.Add(_tabStrip);

        ResumeLayout();
    }

    private GlyphButton MakeNavButton(string glyph, string tip)
    {
        var b = new GlyphButton
        {
            Glyph = glyph,
            GlyphSize = 11f,
            Size = new Size(Ui.S(34), Ui.S(36)),
            Margin = new Padding(Ui.S(2), 0, Ui.S(2), 0),
            ForeColor = Theme.TextDim
        };
        _glyphButtons.Add(b);
        _tips.SetToolTip(b, tip);
        return b;
    }

    /// <summary>Full-bleed window button (─ □ ✕) like Firefox's title-bar buttons.</summary>
    private void MakeWindowButton(GlyphButton b, string glyph, EventHandler onClick, bool closeButton)
    {
        b.Glyph = glyph;
        b.GlyphSize = closeButton ? 9f : 10f;
        b.FullBleed = true;
        b.Dock = DockStyle.Left;
        b.Size = new Size(Ui.S(46), 0);
        b.ForeColor = Theme.TextBright;
        b.HoverBackColor = closeButton ? Theme.Danger : Theme.Hover;
        b.HoverForeColor = closeButton ? Color.White : null;
        b.Margin = Padding.Empty;
        b.Click += onClick;
    }

    private void ToggleMaximize() =>
        WindowState = WindowState == FormWindowState.Maximized
            ? FormWindowState.Normal
            : FormWindowState.Maximized;

    private sealed class BrowserMenuRenderer : ToolStripProfessionalRenderer
    {
        public BrowserMenuRenderer() : base(new DarkMenuColors()) {}
        protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e)
        {
            if (!e.Item.Enabled || !(e.Item.Selected || e.Item.Pressed)) return;
            using var fill = new SolidBrush(Theme.Hover);
            e.Graphics.FillRoundedRectangle(fill, new Rectangle(1,0,e.Item.Width-2,e.Item.Height),new Size(Ui.S(4),Ui.S(4)));
        }
        protected override void OnRenderSeparator(ToolStripSeparatorRenderEventArgs e)
        {
            using var pen = new Pen(Color.FromArgb(70,Theme.TextBright));
            e.Graphics.DrawLine(pen,1,e.Item.Height/2,e.Item.Width-2,e.Item.Height/2);
        }
        protected override void OnRenderArrow(ToolStripArrowRenderEventArgs e)
        {
            var r=e.ArrowRectangle;
            int x=(e.Item?.Width ?? r.Right)-Ui.S(20), y=(e.Item?.Height ?? r.Height)/2, d=Ui.S(5);
            using var pen=new Pen(Theme.TextDim,Ui.Sf(1.25f));
            var old=e.Graphics.SmoothingMode;
            e.Graphics.SmoothingMode=System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            e.Graphics.DrawLines(pen,new Point[]{new(x,y-d),new(x+d,y),new(x,y+d)});
            e.Graphics.SmoothingMode=old;
        }
        protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
        {
            if(e.Item is ToolStripMenuItem m && m.Enabled && e.Text!=m.Text && e.Text==m.ShortcutKeyDisplayString)
                e.TextColor=Theme.TextDim;
            var bounds=new Rectangle(Ui.S(9),0,e.Item.Width-Ui.S(20),e.Item.Height);
            var right=e.Item is ToolStripMenuItem item && e.Text!=item.Text;
            TextRenderer.DrawText(e.Graphics,e.Text,e.TextFont,bounds,e.Item.Enabled?e.TextColor:Theme.TextDim,
                TextFormatFlags.VerticalCenter|TextFormatFlags.SingleLine|TextFormatFlags.NoPadding|TextFormatFlags.EndEllipsis|
                (right?TextFormatFlags.Right:TextFormatFlags.Left));
        }
    }

    private void BuildMenu()
    {
        _menu.Renderer = new BrowserMenuRenderer();
        _menu.BackColor = Theme.Panel;
        _menu.ShowImageMargin = false;
        _menu.Font = new Font("Segoe UI",9.5f);
        _menu.Padding = new Padding(1,Ui.S(6),1,Ui.S(6));
        var size = new Size(Ui.S(260), Ui.S(33));
        ToolStripMenuItem Mi(string text, Action? action=null, string keys="", ToolStripMenuItem? parent=null)
        {
            var item=new ToolStripMenuItem(text) {
                AutoSize=false,Size=size, ForeColor=Theme.TextBright,
                Padding=new Padding(Ui.S(7),0,Ui.S(7),0),ShortcutKeyDisplayString=keys
            };
            if(action!=null) item.Click+=(_,_)=>action();
            (parent?.DropDownItems ?? _menu.Items).Add(item);
            return item;
        }
        ToolStripMenuItem Sub(string name)
        {
            var group=Mi(name);
            var drop=new ToolStripDropDownMenu {ShowImageMargin=false,Renderer=_menu.Renderer,Font=_menu.Font,BackColor=Theme.Panel};
            group.DropDown=drop;
            drop.Opening+=(_,_)=>{
                drop.BackColor=Theme.Panel;
                foreach(ToolStripItem entry in drop.Items) entry.ForeColor=Theme.TextBright;
            };
            return group;
        }
        void Divider()=>_menu.Items.Add(new ToolStripSeparator());
        Mi("New Tab",()=>NewTab(),"Ctrl+T");
        Mi("Home",()=>TargetWeb?.CoreWebView2?.Navigate(ResolveHomepage()));
        Mi("Reopen Closed Tab",ReopenClosedTab,"Ctrl+Shift+T");
        Divider();
        var bookmarks=Sub("Bookmarks");
        var history=Sub("History");
        void Link(ToolStripMenuItem parent,string title,string url)
        {
            if(!Uri.TryCreate(url,UriKind.Absolute,out var uri)||!IsBookmarkable(uri)) return;
            var label=string.IsNullOrWhiteSpace(title)?uri.Host:title;
            while(label.Length>2 && TextRenderer.MeasureText(label,_menu.Font).Width>Ui.S(213))
                label=label[..^2]+"…";
            Mi(label.Replace("&","&&"),()=>NewTab(uri.AbsoluteUri),"",parent).ToolTipText=uri.AbsoluteUri;
        }
        void ResetGroup(ToolStripMenuItem group)
        {
            foreach(var child in group.DropDownItems.Cast<ToolStripItem>().ToArray()) { group.DropDownItems.Remove(child); child.Dispose(); }
        }
        Mi("Downloads",ShowDownloads,"Ctrl+J");
        Mi("Security Center",ShowSecurity);
        Divider();
        var print=Mi("Print…",()=>TargetWeb?.CoreWebView2?.ShowPrintUI(),"Ctrl+P");
        var zoomSize=new Size(Ui.S(236),size.Height);
        var zoom=new FlowLayoutPanel { Size=zoomSize,WrapContents=false,Margin=Padding.Empty,Padding=Padding.Empty };
        var caption=new Label {Text="Zoom",TextAlign=ContentAlignment.MiddleLeft,Size=new Size(Ui.S(108),size.Height),
            Margin=Padding.Empty,Padding=new Padding(Ui.S(1),0,0,0),Font=_menu.Font};
        zoom.Controls.Add(caption);
        Button ZoomButton(string text,string description,int width)
        {
            var button=new Button {Text=text,AccessibleName=description,FlatStyle=FlatStyle.Flat,Font=_menu.Font,
                Margin=new Padding(0,Ui.S(2),0,0),Size=new Size(Ui.S(width),Ui.S(29)),TabStop=true};
            button.FlatAppearance.BorderSize=0;
            button.UseVisualStyleBackColor=false;
            zoom.Controls.Add(button);
            return button;
        }
        var minus=ZoomButton("−","Zoom out",30);
        var percent=ZoomButton("100%","Reset zoom",68);
        var plus=ZoomButton("+","Zoom in",30);
        void ChangeZoom(int? delta)
        {
            if(TargetWeb is not {IsDisposed:false,CoreWebView2:not null} view) return;
            if(delta.HasValue) view.ZoomFactor=delta==0?1:Math.Clamp(Math.Round(view.ZoomFactor+delta.Value/10d,2),.25,5);
            percent.Text=$"{view.ZoomFactor:P0}".Replace(" ","");
            minus.Enabled=view.ZoomFactor>.25;
            plus.Enabled=view.ZoomFactor<5;
        }
        minus.Click+=(_,_)=>ChangeZoom(-1);
        plus.Click+=(_,_)=>ChangeZoom(1);
        percent.Click+=(_,_)=>ChangeZoom(0);
        _menu.Items.Add(new ToolStripControlHost(zoom){AutoSize=false,Size=zoomSize,Margin=Padding.Empty,Padding=Padding.Empty});
        Divider();
        Mi("Settings",()=>NewTab(SettingsUrl));
        var tools=Sub("More Tools");
        Mi("Screenshot",()=>_ = TakeScreenshotAsync(),"Ctrl+Shift+S",tools);
        Mi("Split View",ToggleSplitView,"Ctrl+Alt+S",tools);
        Mi("Move to Next Display",MoveToNextDisplay,"",tools);
        _checkUpdatesItem=Mi("Check for Updates",()=>NewTab(SettingsUrl+"#updates"));
        var help=Sub("Help");
        Mi("Report a Bug",()=>NewTab(BugReportUrl),"",help);
        Mi("About Oak Browser",()=>MessageBox.Show(this,
            $"Oak Browser {UpdateChecker.ReleaseLabel}\n\nPrivate, protection-first browsing on the Edge WebView2 engine.",
            "About Oak Browser",MessageBoxButtons.OK,MessageBoxIcon.Information),"",help);
        Divider();
        Mi("Exit",Close,"Ctrl+Shift+Q");
        _menu.Opening+=(_,_)=>{
            _menu.Items[2].Enabled=_closedTabs.Count>0;
            print.Enabled=minus.Enabled=plus.Enabled=percent.Enabled=TargetWeb?.CoreWebView2!=null;
            zoom.BackColor=Theme.Panel;
            zoom.ForeColor=caption.ForeColor=minus.ForeColor=plus.ForeColor=percent.ForeColor=Theme.TextBright;
            foreach(var b in zoom.Controls.OfType<Button>()) b.FlatAppearance.MouseOverBackColor=Theme.Hover;
            ChangeZoom(null);
            ResetGroup(bookmarks);
            Mi("Bookmark This Page",()=>SaveBookmark(TargetWeb),"",bookmarks).Enabled=CanBookmark(TargetWeb);
            Mi("Manage Bookmarks",ShowBookmarks,"",bookmarks);
            if(AppSettings.State.Bookmarks is { } list)
                foreach(var entry in list.Take(10)) if(entry!=null) Link(bookmarks,entry.Title,entry.Url);
            ResetGroup(history);
            Mi("Reopen Closed Tab",ReopenClosedTab,"Ctrl+Shift+T",history).Enabled=_closedTabs.Count>0;
            foreach(var entry in _history.Recent()) Link(history,entry.Title,entry.Url);
            if(history.DropDownItems.Count==1) Mi("No recent pages",null,"",history).Enabled=false;
            if(_updateItem!=null){_updateItem.AutoSize=false;_updateItem.Size=size;_updateItem.ForeColor=Theme.Accent;}
        };
    }


    // ------------------------------------------------- custom window chrome

    private const int WM_NCCALCSIZE = 0x83;
    private const int WM_NCHITTEST = 0x84;
    private const int WM_EXITSIZEMOVE = 0x232;

    private void DragTitleBar(object? sender, MouseEventArgs e)
    {
        if (e.Button == MouseButtons.Left) Chrome.BeginCaptionDrag(Handle, Cursor.Position);
    }

    private void MoveToNextDisplay()
    {
        var displays = Screen.AllScreens;
        if (displays.Length < 2)
        {
            MessageBox.Show(this, "Windows currently reports one display.", "Oak Browser");
            return;
        }

        var current = Screen.FromControl(this);
        int index = Array.FindIndex(displays, display => display.DeviceName == current.DeviceName);
        var target = displays[(index + 1) % displays.Length];
        bool maximized = WindowState == FormWindowState.Maximized;
        Rectangle restored = maximized ? RestoreBounds : Bounds;
        WindowState = FormWindowState.Normal;
        Bounds = Chrome.FitOnDisplay(restored, current.WorkingArea, target.WorkingArea);
        if (maximized) WindowState = FormWindowState.Maximized;
    }

    protected override void WndProc(ref Message m)
    {
        switch (m.Msg)
        {
            case WM_NCCALCSIZE:
                // Keep the native frame (resize edges, Aero snap, shadows, rounded
                // corners) but hand its space to the client — the tab strip becomes
                // the title bar.
                if (m.WParam != IntPtr.Zero)
                {
                    // Ask the OS for the real zoom state: the WinForms WindowState
                    // property lags one message behind during snap/maximize, which
                    // used to shove the whole layout under the screen edge when
                    // the window snapped to another monitor's top edge.
                    if (Chrome.IsZoomed(Handle))
                    {
                        var rc = Marshal.PtrToStructure<Chrome.RECT>(m.LParam);
                        var proposed = Rectangle.FromLTRB(rc.Left, rc.Top, rc.Right, rc.Bottom);
                        var area = Screen.FromRectangle(proposed).WorkingArea;
                        var client = Rectangle.Intersect(proposed, area);
                        if (client.Width > 0 && client.Height > 0)
                        {
                            rc.Left = client.Left; rc.Top = client.Top;
                            rc.Right = client.Right; rc.Bottom = client.Bottom;
                            Marshal.StructureToPtr(rc, m.LParam, false);
                        }
                    }
                    m.Result = IntPtr.Zero;
                    return;
                }
                break;

            case WM_EXITSIZEMOVE:
                // After a window drag (e.g. to another monitor) force the chrome
                // and content to repaint so nothing is left on a stale frame.
                _tabStrip.Invalidate(true);
                _toolbar.Invalidate(true);
                _content.Invalidate(true);
                foreach (var t in _tabs) t.Web.Invalidate();
                break;

            case WM_NCHITTEST:
                base.WndProc(ref m);
                if (m.Result.ToInt32() == Chrome.HTCLIENT && WindowState != FormWindowState.Maximized)
                {
                    var pt = PointToClient(LParamPoint(m.LParam));
                    int edge = Ui.S(6);
                    bool l = pt.X <= edge, r = pt.X >= Width - edge;
                    bool t = pt.Y <= edge, b = pt.Y >= Height - edge;
                    if (l && t) m.Result = (IntPtr)Chrome.HTTOPLEFT;
                    else if (r && t) m.Result = (IntPtr)Chrome.HTTOPRIGHT;
                    else if (l && b) m.Result = (IntPtr)Chrome.HTBOTTOMLEFT;
                    else if (r && b) m.Result = (IntPtr)Chrome.HTBOTTOMRIGHT;
                    else if (l) m.Result = (IntPtr)Chrome.HTLEFT;
                    else if (r) m.Result = (IntPtr)Chrome.HTRIGHT;
                    else if (t) m.Result = (IntPtr)Chrome.HTTOP;
                    else if (b) m.Result = (IntPtr)Chrome.HTBOTTOM;
                }
                return;
        }
        base.WndProc(ref m);
    }

    private static Point LParamPoint(IntPtr lp)
    {
        int v = lp.ToInt32();
        return new Point((short)(v & 0xFFFF), (short)((v >> 16) & 0xFFFF));
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        Chrome.RoundTopCorners(Handle);
        Chrome.ApplyGlass(Handle, dark: Theme.Bg.GetBrightness() < 0.5f);
        Program.Mark($"Mica backdrop: {Chrome.GlassTabs}");
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        if (!_btnMax.IsDisposed)
            _btnMax.Glyph = WindowState == FormWindowState.Maximized ? "\uE923" : "\uE922";
    }

    // ------------------------------------------------------------- lifecycle

    private static async Task<CoreWebView2Environment> CreateStartupEnvironmentAsync()
    {
        var userData = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Oak Browser", "WebView2");
        Directory.CreateDirectory(userData);
        return await CoreWebView2Environment.CreateAsync(userDataFolder: userData);
    }

    protected override async void OnLoad(EventArgs e)
    {
        base.OnLoad(e);

        try
        {
            // Browser startup overlaps the toolbar layout and blocklist loading.
            _env = await _startupEnvironment;
            if (IsDisposed || Disposing) return;
        }
        catch (Exception ex)
        {
            MessageBox.Show(this,
                "Oak Browser could not load the Microsoft Edge WebView2 runtime.\n\n" +
                "Install it from:\nhttps://developer.microsoft.com/microsoft-edge/webview2/\n\n" +
                "Details: " + ex.Message,
                "Oak Browser", MessageBoxButtons.OK, MessageBoxIcon.Error);
            Close();
            return;
        }

        // Restore the previous session when enabled; otherwise open the homepage.
        var restored = LoadSession();
        if (restored is { Count: > 0 })
        {
            // Older session files stored only URLs. Keep that format and remember
            // the selected position separately, so restoring never changes tab order.
            int focus = restored.Count - 1;
            try
            {
                if (File.Exists(SessionFilePath + ".active") &&
                    int.TryParse(File.ReadAllText(SessionFilePath + ".active"), out int saved)
                    && saved >= 0 && saved < restored.Count) focus = saved;
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            _restoreReady = new(TaskCreationOptions.RunContinuationsAsynchronously);
            for (int i = 0; i < restored.Count; i++)
                NewTab(restored[i], restorePosition: i == focus ? 0 : i + 1);
            _ = ReleaseRestoredTabsAsync(_restoreReady);
        }
        else
        {
            NewTab();
        }
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        SaveSession();
        if (AppSettings.State.ClearHistoryOnExit) _history.Clear();
        else if (AppSettings.State.HistoryEnabled) _history.Save();
        foreach (var t in _tabs.ToArray()) CloseTabQuiet(t);
        if (_warm is not null) { try { _warm.Dispose(); } catch { } _warm = null; }
        _security?.Close();
        base.OnFormClosing(e);
    }

    private void CloseTabQuiet(BrowserTab tab)
    {
        _restoring.Remove(tab);
        _tabs.Remove(tab);
        _tabsFlow.Controls.Remove(tab.Header);
        _content.Controls.Remove(tab.HostPanel);
        tab.Dispose();
    }

    // ----------------------------------------------------------------- tabs

    private readonly Dictionary<BrowserTab, string> _restoring = new();
    private TaskCompletionSource<bool>? _restoreReady;
    private async Task ReleaseRestoredTabsAsync(TaskCompletionSource<bool> ready)
    {
        // Slow sites must not indefinitely hold up the rest of a session.
        await Task.WhenAny(ready.Task, Task.Delay(1500));
        ready.TrySetResult(true);
        _restoreReady = null;
    }

    internal async void NewTab(string? url = null, BrowserTab? after = null, int restorePosition = -1)
    {
        if (_env is null) return;

        // Hand out the preloaded tab when one is ready — its engine is already
        // running and the start page fully rendered (occluded behind the active
        // tab), so a new tab appears instantly, with no flash.
        BrowserTab tab;
        bool preloaded;
        if (_warm is not null && _warmReady && !_warm.Web.IsDisposed)
        {
            tab = _warm;
            preloaded = true;
            _warm = null;
            _warmReady = false;
        }
        else
        {
            tab = new BrowserTab(); // a still-warming tab keeps warming for next time
            preloaded = false;
        }

        tab.Header.Activated += (_, _) => ActivateTab(tab);
        tab.Header.CloseRequested += (_, _) => CloseTab(tab);
        tab.Header.MouseUp += (_, e) =>
        {
            if (e.Button == MouseButtons.Right) ShowTabMenu(tab, e.Location);
        };
        if (!preloaded)
        {
            tab.Web.CoreWebView2InitializationCompleted += (_, args) =>
            {
                if (!_tabs.Contains(tab) || tab.Web.IsDisposed) return; // tab closed while initializing
                if (tab.Web.CoreWebView2 is null)
                {
                    Program.Log(args.InitializationException);
                    SetStatus("Web engine failed to initialize — see debug log");
                    return;
                }
                ConfigureWebView(tab, tab.Web);
            };
        }

        int afterIndex = after is null ? -1 : _tabs.IndexOf(after);
        int index = afterIndex < 0 ? _tabs.Count : afterIndex + 1;
        _tabs.Insert(index, tab);
        _tabsFlow.Controls.Add(tab.Header);
        _tabsFlow.Controls.SetChildIndex(tab.Header, index);
        if (_tabsFlow.Controls.Contains(_btnNewTab))
            _tabsFlow.Controls.SetChildIndex(_btnNewTab, _tabsFlow.Controls.Count - 1); // ＋ stays right after the last tab
        // A warm tab is already parked inside _content (visible, behind the active
        // tab) — re-adding it would needlessly churn the z-order.
        if (!_content.Controls.Contains(tab.HostPanel))
            _content.Controls.Add(tab.HostPanel);

        if (restorePosition >= 0 && url is not null)
        {
            _restoring[tab] = url;
            if (Uri.TryCreate(url, UriKind.Absolute, out var saved)) tab.Header.Text = HostOf(saved);
            if (restorePosition > 0 && _restoreReady is { } gate)
            {
                await gate.Task;
                if (tab != _active) await Task.Delay(Math.Min(restorePosition - 1, 16) * 100);
                if (!_tabs.Contains(tab) || tab.Web.IsDisposed) return;
            }
        }

        // The web engine can fail to start right after the app (or a previous
        // instance) closed — its background processes hold the profile folder
        // for a few seconds. Retry patiently before falling back to a fresh one.
        // (Preloaded tabs skip all of this — their engine is already running.)
        if (!preloaded && tab.Web.CoreWebView2 is null)
        {
            Exception? lastError = null;
            for (int attempt = 1; attempt <= 3; attempt++)
            {
                if (!_tabs.Contains(tab)) return; // closed while waiting
                try
                {
                    if (attempt > 1) await Task.Delay(1500);
                    await tab.Web.EnsureCoreWebView2Async(_env);
                    lastError = null;
                    break;
                }
                catch (ObjectDisposedException) { return; } // tab closed mid-init
                catch (Exception ex)
                {
                    lastError = ex;
                    Program.Log(ex);
                    SetStatus($"Web engine starting… (attempt {attempt}/3)");
                }
            }

            if (lastError is not null && _tabs.Contains(tab))
            {
                // Profile locked or corrupted — self-heal with a brand-new folder.
                try
                {
                    string fresh = Path.Combine(
                        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                        "Oak Browser", "WebView2-" + DateTime.Now.ToString("yyyyMMdd-HHmmss"));
                    _env = await CoreWebView2Environment.CreateAsync(userDataFolder: fresh);
                    await tab.Web.EnsureCoreWebView2Async(_env);
                }
                catch (ObjectDisposedException) { return; }
                catch (Exception ex2)
                {
                    Program.Log(ex2);
                    if (!_tabs.Contains(tab)) return;
                    MessageBox.Show(this,
                        "Oak Browser could not start the web engine:\n\n" + ex2.Message,
                        "Oak Browser", MessageBoxButtons.OK, MessageBoxIcon.Error);
                }
            }

            if (!_tabs.Contains(tab)) return; // tab was closed while initializing
        }

        // No web content may load before the protection lists are ready.
        try { await _engine.WhenReady; }
        catch (Exception ex)
        {
            Program.Log(ex);
            if (!IsDisposed && _tabs.Contains(tab))
            {
                MessageBox.Show(this, "Could not load protection lists. Restart Oak to retry.", "Oak Browser");
                Close();
            }
            return;
        }
        if (!_tabs.Contains(tab) || tab.Web.IsDisposed) return;
        if (!preloaded || url is not null || ResolveHomepage() != HomeUrl || tab.Web.Source?.AbsoluteUri != HomeUrl)
        {
            if (tab.MainAdShieldReady is { } script) await script;
            if (!_tabs.Contains(tab) || tab.Web.IsDisposed) return;
            try { tab.Web.Source = new Uri(SecurityEngine.StripTrackingParams(url ?? ResolveHomepage())); }
            catch (Exception ex) { Program.Log(ex); }
        }
        RelayoutTabs();
        if (restorePosition < 0 || tab == _active || (restorePosition == 0 && _active is null)) ActivateTab(tab);

        // A reused Start page has no new navigation event to schedule its replacement.
        if (preloaded) WarmTab();
    }

    /// <summary>
    /// Prepares the next new tab in the background: engine started, protections
    /// wired, start page fully rendered — occluded behind the active tab, so the
    /// engine really presents frames. NewTab() hands it out instantly, which
    /// removes the new-tab flash.
    /// </summary>
    private async void WarmTab()
    {
        if (_env is null || _warm is not null || IsDisposed || AppSettings.State.LightweightMode) return;

        var tab = new BrowserTab();
        _warm = tab;

        // Park the warming tab inside the form, fully occluded by the active tab.
        // A hidden WebView2 suspends presentation, so a tab warmed while invisible
        // would have no rendered frame when shown — the split-second blank flash.
        // Visible-but-covered keeps the engine compositing, so handing the tab out
        // is just a z-order swap: the fully rendered start page appears instantly.
        _content.Controls.Add(tab.HostPanel);
        tab.HostPanel.Visible = true;
        tab.HostPanel.SendToBack();

        tab.Web.CoreWebView2InitializationCompleted += (_, args) =>
        {
            if (tab.Web.IsDisposed) return;
            if (tab != _warm && !_tabs.Contains(tab)) return; // no longer the warm tab
            if (tab.Web.CoreWebView2 is null)
            {
                Program.Log(args.InitializationException);
                return;
            }
            ConfigureWebView(tab, tab.Web);
        };

        try
        {
            await tab.Web.EnsureCoreWebView2Async(_env);
            if (tab.MainAdShieldReady is { } script) await script;
            if (_warm != tab || tab.Web.IsDisposed) { tab.Dispose(); return; }

            // Never fetch a custom website just to prepare a spare tab.
            if (ResolveHomepage() != HomeUrl) { _warmReady = true; return; }

            // Wait (bounded) for the start page to finish rendering.
            var shown = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            void OnShown(object? s, CoreWebView2NavigationCompletedEventArgs e) => shown.TrySetResult(true);
            tab.Web.NavigationCompleted += OnShown;
            try
            {
                tab.Web.Source = new Uri(HomeUrl);
                await Task.WhenAny(shown.Task, Task.Delay(8000));
            }
            finally { tab.Web.NavigationCompleted -= OnShown; }

            if (_warm == tab && !tab.Web.IsDisposed) _warmReady = true;
            else if (_warm != tab) tab.Dispose();
        }
        catch (ObjectDisposedException) { /* form or tab went away mid-warm */ }
        catch (Exception ex)
        {
            Program.Log(ex);
            if (_warm == tab) { _warmReady = false; _warm = null; }
            try { tab.Dispose(); } catch { /* already gone */ }
        }
    }

    private void CloseTab(BrowserTab tab)
    {
        int idx = _tabs.IndexOf(tab);
        if (idx < 0) return;
        if (IsBookmarkable(tab.Web.Source))
        {
            _closedTabs.Add(tab.Web.Source!.AbsoluteUri);
            if (_closedTabs.Count > 20) _closedTabs.RemoveAt(0);
        }
        bool wasActive = tab == _active;
        CloseTabQuiet(tab);
        RelayoutTabs();

        if (wasActive)
        {
            _active = null;
            if (_tabs.Count == 0) { NewTab(); return; }
            ActivateTab(_tabs[Math.Min(idx, _tabs.Count - 1)]);
        }
    }

    private void ActivateTab(BrowserTab tab)
    {
        if (_active is { SplitView: false, SplitWeb: not null } previous && previous != tab)
            previous.CloseSplit();
        _active = tab;
        if (_restoring.ContainsKey(tab) && tab.Web.CoreWebView2 is null) _restoreReady?.TrySetResult(true);
        tab.LastActiveUtc = DateTime.UtcNow;
        WakeTab(tab);
        foreach (var t in _tabs)
        {
            bool isActive = t == tab;
            t.HostPanel.Visible = isActive;
            t.Header.Active = isActive;
            t.Header.Invalidate();
        }
        tab.HostPanel.BringToFront();
        _omniTarget = tab.Web; // the omnibox follows the main pane until a split pane is clicked
        UpdateOmnibox(tab, tab.Web, tab.Web.Source);
        OnTitleChanged(tab);
        if (tab.Web.CoreWebView2 is not null && tab.PendingTopNav is null) _ = WarmSplitViewAsync(tab);
    }

    private void ShowTabMenu(BrowserTab tab, Point location)
    {
        if (!_tabs.Contains(tab)) return;
        var menu = CreatePopupMenu(this);
        int ScaleMenu(int n) => LogicalToDeviceUnits(n);
        var menuFont = new Font("Segoe UI", 9f, FontStyle.Regular, GraphicsUnit.Point);
        menu.Font = menuFont;
        menu.Disposed += (_, _) => menuFont.Dispose();
        menu.Padding = new Padding(ScaleMenu(4), ScaleMenu(3), ScaleMenu(4), ScaleMenu(3));
        void Divider() => menu.Items.Add(new ToolStripSeparator { Margin = new Padding(ScaleMenu(3), ScaleMenu(2), ScaleMenu(3), ScaleMenu(2)) });
        void Command(string label, Action action, bool enabled = true)
        {
            var item = new ToolStripMenuItem(label) { Enabled = enabled, ForeColor = Theme.TextBright };
            item.AutoSize = false;
            item.Size = new Size(Math.Max(ScaleMenu(188), TextRenderer.MeasureText(label, menuFont).Width + ScaleMenu(28)),
                Math.Max(ScaleMenu(30), menuFont.Height + ScaleMenu(10)));
            item.Padding = new Padding(ScaleMenu(7), 0, ScaleMenu(7), 0);
            item.Click += (_, _) => action();
            menu.Items.Add(item);
        }

        Command("Ne&w Tab to Right", () => NewTab(after: tab));
        Command(tab.SplitView ? "Close Split View" : "Add Split View", () =>
        {
            if (tab != _active) ActivateTab(tab);
            ToggleSplitView();
        });
        Divider();
        Command("&Reload Tab", () => { WakeTab(tab); tab.Web.CoreWebView2?.Reload(); }, tab.Web.CoreWebView2 is not null);
        Command(tab.Header.Muted ? "Un&mute Tab" : "&Mute Tab", () =>
        {
            tab.Header.Muted = !tab.Header.Muted;
            if (tab.Web.CoreWebView2 is { } main) main.IsMuted = tab.Header.Muted;
            if (tab.SplitWeb?.CoreWebView2 is { } split) split.IsMuted = tab.Header.Muted;
        });
        var uri = tab.Web.Source;
        Command("&Duplicate Tab", () => NewTab(uri?.AbsoluteUri, tab), IsBookmarkable(uri));
        Divider();
        Command("&Bookmark Tab", () => SaveBookmark(tab.Web), CanBookmark(tab.Web));
        Divider();
        Command("&Close Tab", () => CloseTab(tab));
        Command("Re&open Closed Tab", ReopenClosedTab, _closedTabs.Count > 0);
        menu.Show(tab.Header, location);
    }

    private static ContextMenuStrip CreatePopupMenu(Control owner)
    {
        var menu = new ContextMenuStrip
        {
            Renderer = new DarkMenuRenderer(), BackColor = Theme.Panel,
            ForeColor = Theme.TextBright, ShowImageMargin = false
        };
        // WinForms closes a dropdown before invoking the selected item's Click.
        menu.Closed += (_, _) =>
        {
            if (owner.IsHandleCreated && !owner.IsDisposed) owner.BeginInvoke(menu.Dispose);
            else menu.Dispose();
        };
        return menu;
    }

    private void ReopenClosedTab()
    {
        if (_closedTabs.Count == 0) return;
        string url = _closedTabs[^1];
        _closedTabs.RemoveAt(_closedTabs.Count - 1);
        NewTab(url);
    }

    /// <summary>True when inactive tabs should sleep (Lightweight mode forces it on).</summary>
    internal bool EffectiveSleepEnabled => AppSettings.State.SleepingTabs || AppSettings.State.LightweightMode;

    /// <summary>Minutes a background tab stays awake; Lightweight mode shortens it to 2.</summary>
    internal int EffectiveSleepMinutes => AppSettings.State.LightweightMode
        ? 2
        : Math.Clamp(AppSettings.State.SleepMinutes, 1, 720);

    /// <summary>
    /// Sleeping tabs: a tab left in the background has its WebView2 suspended
    /// (CoreWebView2.TrySuspendAsync), freeing most of its memory; it wakes
    /// instantly when clicked. Tabs mid-navigation, playing media or with
    /// active downloads simply refuse the suspend and try again next sweep.
    /// </summary>
    private async Task SweepSleepAsync()
    {
        if (!EffectiveSleepEnabled) return;
        int minutes = EffectiveSleepMinutes;
        var now = DateTime.UtcNow;
        foreach (var t in _tabs.ToArray())
        {
            if (t == _active || t.IsAsleep || t.Web.IsDisposed) continue;
            if (t.PendingTopNav is not null) continue; // navigation in flight — wait for it to settle
            if ((now - t.LastActiveUtc).TotalMinutes < minutes) continue;
            try
            {
                var core = t.Web.CoreWebView2;
                if (core is null) continue;
                if (await core.TrySuspendAsync())
                {
                    t.IsAsleep = true;
                    t.Header.Asleep = true;
                    t.Header.Invalidate();
                }
            }
            catch { /* suspended state refused — retry on the next sweep */ }
        }
    }

    /// <summary>Wakes a sleeping tab (its suspended WebView2 gets a Resume).</summary>
    private void WakeTab(BrowserTab tab)
    {
        if (!tab.IsAsleep || tab.Web.IsDisposed) return;
        tab.IsAsleep = false;
        tab.Header.Asleep = false;
        tab.Header.Invalidate();
        try { tab.Web.CoreWebView2?.Resume(); }
        catch { /* WebView2 also auto-resumes on visibility/input */ }
    }

    private void RelayoutTabs()
    {
        int count = _tabs.Count;
        if (count == 0) return;
        int avail = _tabsFlow.ClientSize.Width - _tabsFlow.Padding.Horizontal - _btnNewTab.Width - _btnNewTab.Margin.Horizontal;
        int w = Math.Clamp(avail / count, Ui.S(76), Ui.S(224));
        foreach (var t in _tabs) t.Header.Width = w;
    }

    // ------------------------------------------------------------------ webview

    /// <summary>
    /// Injected into every page: on duckduckgo.com only, it hides/removes the
    /// "install our browser" nags — you're already using it. Covers the classic
    /// "Install DuckDuckGo" badges and the newer promos whose visible text never
    /// says "DuckDuckGo": the "Get Our Windows Browser" card ("Protect your data
    /// as you search, browse, and use AI.") and the "Protection. Privacy.
    /// Peace of mind." tagline strip (only the text is hidden — the ☰ menu keeps
    /// working). The promo card is found by shape, since DDG uses hashed class
    /// names: it never contains a form control, only its own Download button.
    /// </summary>
    private const string DdgDeclutterScript = """
(function () {
  if (!/(^|\.)duckduckgo\.com$/i.test(location.hostname)) return;
  // Phrases that actually mention DuckDuckGo ("Install DuckDuckGo", "Switch to DuckDuckGo").
  var PATTERN = /(install|download|add|get|try|switch\s+to)[^.\n]{0,40}duckduckgo/i;
  // The browser-promo nags — none of them mention DuckDuckGo in their text:
  //   "Get Our Windows Browser" · "Protect your data as you search, browse, and use AI."
  //   "Protection. Privacy. Peace of mind." · "Download our app/browser".
  var NAG_PHRASE = /(get\s+our\s+(windows|mac|android|ios|iphone|ipad|linux)\s+browser|protect\s+your\s+data\s+as\s+you\s+(search|browse)|protection\.?\s*privacy\.?\s*peace\s+of\s+mind|(install|download|get|try)\s+our\s+(new\s+)?(desktop\s+)?(browser|app)(\s+(for|on)\s+(windows|mac|android|ios))?(?![a-z]))/i;
  var TAGLINE = /protection\.?\s*privacy\.?\s*peace\s+of\s+mind/i;
  var BANNER_SEL = 'dialog,[role="dialog"],aside,header,[class*="banner"],[class*="promo"],[class*="onboarding"],[class*="badge"],[class*="ribbon"],[class*="marketing"],[class*="modal"],[class*="nag"],[data-testid*="banner" i],[data-testid*="promo" i],[data-testid*="install" i],[data-testid*="cta" i],[id*="banner" i],[id*="promo" i],[id*="install" i]';
  var RESULTS_SEL = '#links, .react-results--main, [data-testid="results"], ol, #vertical_wrapper';
  // A nag card's only controls are its own CTA ("Download") — anything else
  // (search box, menu buttons, result links) means "real UI, don't touch".
  var CTA = /download|install|get\s|try\s|open|continue|dismiss|close|^\s*[×✕✖x]\s*$/i;
  try {
    var style = document.createElement('style');
    style.textContent = '.badge-link,.badge-link--container,#badge_modal,.js-badge-link,[class*="badge-link"]{display:none!important}';
    (document.head || document.documentElement).appendChild(style);
  } catch (e) {}

  function inResults(el) {
    try { return !!(el.closest && el.closest(RESULTS_SEL)); } catch (e) { return false; }
  }
  function bannerAncestor(el) {
    try {
      if (inResults(el)) return null;
      return el.closest && el.closest(BANNER_SEL);
    } catch (e) { return null; }
  }
  // Newest promos use hashed class names, so find the card by shape: the widest
  // ancestor that stays small enough to be a promo card and holds no controls
  // other than the promo's own CTA button.
  function nagCard(el) {
    try {
      if (inResults(el)) return null;
      var n = el, card = null;
      for (var i = 0; n && i < 8; i++) {
        var tag = n.tagName;
        if (tag === 'BODY' || tag === 'HTML') break;
        if (((n.textContent || '').trim()).length > 320) break;
        if (n.querySelector) {
          var ctl = n.querySelectorAll('input,textarea,select,button,a[href],[role="button"]');
          for (var k = 0; k < ctl.length; k++) {
            var t = (ctl[k].textContent || '').trim();
            if (!CTA.test(t)) return card; // real UI above us — stop here
          }
        }
        card = n;
        n = n.parentElement;
      }
      if (card && card !== document.body && card.tagName !== 'MAIN' && card.tagName !== 'HEADER') return card;
      return null;
    } catch (e) { return null; }
  }
  function kill(el) {
    try { if (el.parentNode) el.parentNode.removeChild(el); } catch (e) {}
  }

  function sweep(root) {
    try {
      for (var pass = 0; pass < 10; pass++) {
        var removed = false;
        var walker = document.createTreeWalker(root, NodeFilter.SHOW_ELEMENT, null, false);
        var node = walker.nextNode();
        while (node) {
          var text = (node.textContent || '').trim();
          if (text && text.length <= 400 && (PATTERN.test(text) || NAG_PHRASE.test(text))) {
            var banner = bannerAncestor(node) || nagCard(node);
            if (banner && banner !== document.body && banner !== document.documentElement &&
                (banner.textContent || '').trim().length <= 600) {
              kill(banner); removed = true;
              break; // DOM changed — restart the walk
            }
          }
          node = walker.nextNode();
        }
        if (!removed) break;
      }
    } catch (e) {}
  }

  // The tagline strip shares its header with the ☰ menu button — hide only the
  // text itself so the menu keeps working.
  function hideTaglines(root) {
    try {
      if (inResults(root)) return;
      var walker = document.createTreeWalker(root, NodeFilter.SHOW_ELEMENT, null, false);
      var node = walker.nextNode();
      while (node) {
        var ok = true;
        try { ok = !(node.querySelector && node.querySelector('button,a[href],input,select,[role="button"]')); } catch (e) {}
        if (ok) {
          var own = '';
          for (var c = node.firstChild; c; c = c.nextSibling) if (c.nodeType === 3) own += c.textContent || '';
          if (TAGLINE.test(own)) { try { node.style.setProperty('display', 'none', 'important'); } catch (e) {} }
        }
        node = walker.nextNode();
      }
    } catch (e) {}
  }

  function start() {
    try {
      var root = document.body || document.documentElement;
      if (!root) return;
      sweep(root);
      hideTaglines(root);
      var mo = new MutationObserver(function (muts) {
        for (var i = 0; i < muts.length; i++) {
          var added = muts[i].addedNodes;
          for (var j = 0; j < added.length; j++) {
            var n = added[j];
            if (n.nodeType === 1) {
              var t = n.textContent || '';
              if (PATTERN.test(t) || NAG_PHRASE.test(t) || TAGLINE.test(t)) { sweep(n); hideTaglines(n); }
            }
          }
        }
      });
      mo.observe(root, { childList: true, subtree: true });
    } catch (e) {}
  }

  if (document.readyState === 'loading') document.addEventListener('DOMContentLoaded', start);
  else start();
})();
""";

    /// <summary>
    /// Wires every protection and behavior into one pane's WebView2 — the main
    /// pane of a tab, or (with <paramref name="isSplit"/>) a split-screen pane.
    /// Split panes share the tab's blocklists and cookie guard; the tab header,
    /// title, favicon and omnibox follow the main pane (the omnibox follows the
    /// split pane only while it holds focus).
    /// </summary>
    private void ConfigureWebView(BrowserTab tab, WebView2 web, bool isSplit = false)
    {
        var core = web.CoreWebView2;
        if (core is null || web.IsDisposed) return;

        // Each piece is isolated: if one fails, the rest of the browser still works.
        void Safe(string what, Action action)
        {
            try { action(); }
            catch (Exception ex) { Program.Log(ex); SetStatus($"{what} failed — see debug log"); }
        }

        Safe("browser settings", () =>
        {
            core.Settings.IsStatusBarEnabled = false;
            core.IsMuted = tab.Header.Muted;
            try { core.Settings.UserAgent += $" OakBrowser/{UpdateChecker.CurrentVersion}"; } catch { }
        });
        Safe("website theme", () => SyncWebsiteTheme(core));

        Safe("start page mapping", () =>
            core.SetVirtualHostNameToFolderMapping("oakbb.home", AssetsFolder(),
                CoreWebView2HostResourceAccessKind.Allow));

        // The user's chosen background image. DenyCors: pages may load it as a
        // CSS background or <img>, but scripts on web pages can't read its bytes.
        Safe("wallpaper mapping", () =>
            core.SetVirtualHostNameToFolderMapping("oakbb.user", Directory.CreateDirectory(WallpaperFolder()).FullName,
                CoreWebView2HostResourceAccessKind.DenyCors));

        // DuckDuckGo already IS this browser — hide its "install me" banners.
        Safe("duckduckgo de-nag", () => _ = core.AddScriptToExecuteOnDocumentCreatedAsync(DdgDeclutterScript));

        Safe("request screening", () =>
        {
            core.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All);
            core.WebResourceRequested += (s, e) => OnWebResourceRequested(tab, web, s, e);
        });

        Safe("third-party cookie guard", () =>
            core.WebResourceResponseReceived += (s, e) => OnResponseReceived(tab, web, e));

        Safe("navigation events", () =>
        {
            core.NavigationStarting += (_, args) => OnNavigationStarting(tab, web, args);
            core.SourceChanged += (_, _) =>
            {
                if (tab == _active && web == _omniTarget && !web.IsDisposed)
                    UpdateOmnibox(tab, web, web.Source);
            };
            core.NavigationCompleted += (_, args) =>
            {
                tab.SetPendingNavigation(web, null);
                if (!isSplit && tab.Web.Source is not null) _restoring.Remove(tab);
                if (!isSplit && tab == _active) _restoreReady?.TrySetResult(true);
                if (args.IsSuccess)
                {
                    if (!isSplit && tab == _active) _ = ShowWelcomeLeavesAsync(core);
                    if (!isSplit && tab == _active) _ = WarmSplitViewAsync(tab);
                }
                if (!isSplit && tab == _active && _warm is null && !IsDisposed && IsHandleCreated) BeginInvoke(WarmTab);
                if (!args.IsSuccess)
                {
                    var failedUrl = web.Source?.ToString() ?? "unknown";
                    Program.Log(new Exception(
                        $"Navigation failed ({args.WebErrorStatus}, HTTP {args.HttpStatusCode}): {failedUrl}"));
                    SetStatus($"Page failed to load ({args.WebErrorStatus})");
                }
                UpdateOmnibox(tab, web, web.Source);
                if (isSplit) return; // header, title and favicon follow the main pane
                OnTitleChanged(tab);
                if (args.IsSuccess) UpdateTabFavicon(tab);
                RecordHistory(tab, web);
            };
            core.DocumentTitleChanged += (_, _) =>
            {
                if (!isSplit) { OnTitleChanged(tab); UpdateTabFavicon(tab); }
                RecordHistory(tab, web);
            };
        });

        Safe("pop-up handling", () =>
        {
            core.NewWindowRequested += (_, args) =>
            {
                try
                {
                    string uriStr = args.Uri ?? "";

                    if (!args.IsUserInitiated)
                    {
                        // Script-opened windows with no user gesture are the
                        // classic popup-ad pattern — never given a window.
                        args.Handled = true;
                        string popupHost = "";
                        if (Uri.TryCreate(uriStr, UriKind.Absolute, out var pu)) popupHost = pu.Host;
                        _engine.Record(BlockCategory.Ads, popupHost.Length > 0 ? popupHost : "(no host)",
                            "Popup blocked: opened without a user gesture", uriStr);
                        SetStatus("Unrequested popup blocked");
                        return;
                    }

                    if (Uri.TryCreate(uriStr, UriKind.Absolute, out var u) &&
                        u.Scheme is "http" or "https")
                    {
                        var verdict = _engine.Evaluate(u, isDocument: true);
                        if (verdict.Blocked)
                        {
                            // Even user-clicked popups to known ad/threat hosts die here.
                            args.Handled = true;
                            _engine.Record(verdict.Category, u.Host,
                                "Popup blocked: " + verdict.Reason, uriStr);
                            SetStatus($"Popup blocked ({verdict.Category.Name().ToLowerInvariant()}): {u.Host}");
                            return;
                        }
                    }
                }
                catch { /* fall through to default behavior */ }

                args.Handled = true; // pop-ups and middle-clicks become Oak Browser tabs
                NewTab(args.Uri);
            };
        });

        Safe("download scanning", () => core.DownloadStarting += (_, args) => OnDownloadStarting(args));

        Safe("crash recovery", () =>
        {
            core.ProcessFailed += (_, args) =>
            {
                Program.Log(new Exception($"WebView2 process failed: {args.ProcessFailedKind}"));
                if (args.ProcessFailedKind is CoreWebView2ProcessFailedKind.RenderProcessExited
                    or CoreWebView2ProcessFailedKind.RenderProcessUnresponsive)
                {
                    try { core.Reload(); SetStatus("A page crashed — reloading"); } catch { }
                }
            };
        });

        Safe("start-page bridge", () => core.AddHostObjectToScript("OakBridge", _bridge));
        Safe("bug reports", () => core.WebMessageReceived += (_, args) => HandleBugReport(core, args));
        var adShield = RegisterAdShieldAsync(core);
        if (isSplit) tab.SplitAdShieldReady = adShield;
        else tab.MainAdShieldReady = adShield;

        // Split view: the omnibox and nav buttons follow the pane used last.
        web.GotFocus += (_, _) =>
        {
            _omniTarget = web;
            try { UpdateOmnibox(tab, web, web.Source); } catch { /* focus must never break */ }
        };
    }

    private static async Task RegisterAdShieldAsync(CoreWebView2 core)
    {
        try { await core.AddScriptToExecuteOnDocumentCreatedAsync(AdShield.Script); }
        catch (Exception ex) { Program.Log(ex); }
    }

    // --------------------------------------------------- request interception

    private void OnWebResourceRequested(BrowserTab tab, WebView2 web, object? sender, CoreWebView2WebResourceRequestedEventArgs e)
    {
        var core = (CoreWebView2)sender!;
        var request = e.Request;
        string rawUrl = request.Uri;
        if (!Uri.TryCreate(rawUrl, UriKind.Absolute, out var u)) return;

        var scheme = u.Scheme;
        if (scheme is "about" or "data" or "blob" or "file" or "javascript" or "edge" or "chrome")
            return;
        if (u.Host.Equals("oakbb.home", StringComparison.OrdinalIgnoreCase)
            || u.Host.Equals("oakbb.user", StringComparison.OrdinalIgnoreCase))
            return; // local virtual hosts: start/settings pages and the wallpaper image

        var context = e.ResourceContext;
        bool isDocument = context == CoreWebView2WebResourceContext.Document;
        var headers = request.Headers;

        // 1) Domain lists (built-in + user-supplied).
        var verdict = _engine.Evaluate(u, isDocument);

        // 2) Third-party path heuristics — catches ad/tracker endpoints served
        //    from shared CDNs that no domain list can cover.
        if (!verdict.Blocked)
        {
            string? topHost = !isDocument ? tab.PendingNavigation(web)?.Host ?? web.Source?.Host : null;
            verdict = _engine.EvaluateResourcePath(u, isDocument, topHost);
        }

        if (verdict.Blocked)
        {
            string destination = headers.Contains("Sec-Fetch-Dest")
                ? headers.GetHeader("Sec-Fetch-Dest") : "";
            bool showBlockPage = isDocument && IsTopLevelRequest(u, tab.PendingNavigation(web), destination);
            if (showBlockPage) tab.SetNavigationBlocked(web, true);
            _engine.Record(verdict.Category, u.Host, verdict.Reason, rawUrl);
            if (showBlockPage) SetStatus($"Blocked {verdict.Category.Name()}: {u.Host}");

            // A synthetic 403 still resolves a no-cors fetch as an opaque success.
            // A local, non-HTTP redirect makes Fetch reject without contacting the host.
            bool rejectFetch = !isDocument &&
                (context is CoreWebView2WebResourceContext.Fetch or CoreWebView2WebResourceContext.XmlHttpRequest ||
                 (destination == "empty" && headers.Contains("Sec-Fetch-Mode") &&
                  headers.GetHeader("Sec-Fetch-Mode") == "no-cors"));
            byte[] body = showBlockPage ? Encoding.UTF8.GetBytes(BlockPageHtml(verdict, u)) : Array.Empty<byte>();
            e.Response = core.Environment.CreateWebResourceResponse(
                new MemoryStream(body), rejectFetch ? 302 : 403, rejectFetch ? "Found" : "Forbidden",
                "Content-Type: text/html; charset=utf-8\r\nCache-Control: no-store" +
                (rejectFetch ? "\r\nLocation: about:blank" : ""));
            return;
        }

        // 3) Third-party cookie guard: requests to a different site never carry
        //    cookies, so third parties can't follow you between pages.
        if (_engine.BlockThirdPartyCookies && IsThirdPartyForCookies(tab, web, u, isDocument))
        {
            try
            {
                if (headers.Contains("Cookie"))
                {
                    headers.RemoveHeader("Cookie");
                    _engine.RecordCookieBlock(u.Host);
                }
            }
            catch { /* header fiddling must never break a request */ }
        }

        // 4) Privacy hardening on everything that gets through:
        //    trim Referer to just the origin (no full-URL leaks), and send
        //    Do-Not-Track / Global-Privacy-Control signals.
        HardenRequest(headers);
    }

    private static bool IsTopLevelRequest(Uri request, Uri? pending, string destination)
    {
        if (destination.Length > 0)
            return destination.Equals("document", StringComparison.OrdinalIgnoreCase);
        return pending is not null &&
            Uri.Compare(request, pending, UriComponents.HttpRequestUrl, UriFormat.UriEscaped,
                StringComparison.Ordinal) == 0;
    }

    /// <summary>
    /// True when the request targets a site other than the one you're on — i.e.
    /// its cookies are third-party. Two things always stay first-party:
    /// the site's own subdomains, and the site you're actively navigating to
    /// (top-level document + its subresources — otherwise logins would break).
    /// </summary>
    private static bool IsThirdPartyForCookies(BrowserTab tab, WebView2 web, Uri u, bool isDocument)
    {
        // A top-level navigation is in flight: the destination site is already
        // first-party, for its document AND everything it loads.
        var pending = tab.PendingNavigation(web);
        if (pending is not null && SecurityEngine.SameParty(u.Host, pending.Host)) return false;

        var current = web.Source;
        if (current is not null && SecurityEngine.SameParty(u.Host, current.Host)) return false;

        // While a top-level navigation is in flight, a document on yet another
        // site is almost certainly a redirect hop of that navigation (SSO /
        // sign-in flows) — never strip it.
        if (isDocument && pending is not null) return false;

        return true;
    }

    /// <summary>
    /// Response side of the cookie guard: a third party may still try to plant
    /// cookies via Set-Cookie on its responses. Those cookies are deleted from
    /// the profile immediately, so nothing accumulates or persists. Skipped
    /// while a top-level navigation is in flight so redirect/SSO flows can
    /// sign you in undisturbed.
    /// </summary>
    private void OnResponseReceived(BrowserTab tab, WebView2 web, CoreWebView2WebResourceResponseReceivedEventArgs e)
    {
        if (!_engine.BlockThirdPartyCookies) return;
        try
        {
            if (tab.PendingNavigation(web) is not null) return; // don't disturb in-flight sign-ins
            if (!Uri.TryCreate(e.Request.Uri, UriKind.Absolute, out var u)) return;
            if (u.Host.Equals("oakbb.home", StringComparison.OrdinalIgnoreCase)) return;
            if (SecurityEngine.SameParty(u.Host, web.Source?.Host ?? "")) return;

            var headers = e.Response.Headers;
            if (!headers.Contains("Set-Cookie")) return;

            var manager = web.CoreWebView2?.CookieManager;
            if (manager is null) return;

            _ = DeletePlantedCookiesAsync(manager, u.AbsoluteUri);
            _engine.RecordCookieBlock(u.Host);
        }
        catch { /* never break a page over cookies */ }
    }

    private static async Task DeletePlantedCookiesAsync(CoreWebView2CookieManager manager, string uri)
    {
        try
        {
            var cookies = await manager.GetCookiesAsync(uri);
            foreach (var cookie in cookies)
            {
                try { manager.DeleteCookie(cookie); } catch { }
            }
        }
        catch { /* cookie cleanup is best-effort */ }
    }

    private static void HardenRequest(CoreWebView2HttpRequestHeaders headers)
    {
        try
        {
            var referer = headers.Contains("Referer") ? headers.GetHeader("Referer") : null;
            if (Uri.TryCreate(referer, UriKind.Absolute, out var r))
            {
                var origin = r.GetLeftPart(UriPartial.Authority);
                if (!string.Equals(origin, referer, StringComparison.OrdinalIgnoreCase))
                    headers.SetHeader("Referer", origin);
            }
        }
        catch { }
        try
        {
            headers.SetHeader("DNT", "1");
            headers.SetHeader("Sec-GPC", "1");
        }
        catch { }
    }

    private static string BlockPageHtml(Verdict v, Uri u)
    {
        const string tpl = """
<!doctype html>
<html><head><meta charset="utf-8"><title>Blocked by Oak Browser</title>
<style>
  body{margin:0;font-family:'Segoe UI',sans-serif;background:#160d0d;color:#f0dede;
       display:flex;align-items:center;justify-content:center;min-height:100vh}
  .card{max-width:560px;background:#221212;border:1px solid #6b2f2f;border-radius:14px;padding:38px 42px}
  h1{margin:0 0 6px;font-size:24px;color:#e88073}
  .sub{color:#b99;margin:0 0 18px}
  .row{background:#2c1616;border-radius:8px;padding:10px 14px;margin:8px 0;font-size:14px}
  .row b{color:#f0dede;word-break:break-all}
  a{display:inline-block;margin:16px 14px 0 0;color:#9fd08a;text-decoration:none;font-weight:600}
  a:hover{text-decoration:underline}
  .shield{font-size:44px}
</style></head><body>
<div class="card">
  <div class="shield"></div>
  <h1>{TITLE} blocked by Oak Browser</h1>
  <p class="sub">Oak Browser threat protection stopped this request before it left your machine.</p>
  <div class="row">Host: <b>{HOST}</b></div>
  <div class="row">Reason: <b>{REASON}</b></div>
  <a href="http://oakbb.home/index.html">Oak Browser Start</a>
  <a href="https://duckduckgo.com/?q={QUERY}">Search DuckDuckGo instead</a>
  <a href="#" onclick="history.back();return false">← Go back</a>
</div></body></html>
""";

        string title = v.Category switch
        {
            BlockCategory.Threats => "Threat",
            BlockCategory.Ads => "Ad",
            BlockCategory.Trackers => "Tracker",
            _ => "Request"
        };

        return tpl.Replace("{TITLE}", title)
                  .Replace("{HOST}", WebUtility.HtmlEncode(u.Host))
                  .Replace("{REASON}", WebUtility.HtmlEncode(v.Reason))
                  .Replace("{QUERY}", Uri.EscapeDataString(u.Host));
    }

    // ------------------------------------------------------------ navigation

    private void OnNavigationStarting(BrowserTab tab, WebView2 web, CoreWebView2NavigationStartingEventArgs e)
    {
        if (!_engine.Ready) { e.Cancel = true; return; }
        if (!Uri.TryCreate(e.Uri, UriKind.Absolute, out var u)) return;

        // Remember the site the user is navigating to — the cookie guard uses
        // this to keep top-level (and SSO-redirect) logins fully first-party.
        tab.SetPendingNavigation(web, u);
        tab.SetNavigationBlocked(web, false);

        // The oakbb.home virtual host maps files directly over http — normalize
        // the root to index.html and pin the scheme so the upgrader never
        // fights the local mapping.
        if (u.Host.Equals("oakbb.home", StringComparison.OrdinalIgnoreCase))
        {
            if (u.Scheme == Uri.UriSchemeHttps)
            {
                e.Cancel = true;
                try { web.CoreWebView2?.Navigate("http://" + u.Authority + u.PathAndQuery + u.Fragment); } catch { }
                return;
            }
            if (u.AbsolutePath is "/" or "")
            {
                e.Cancel = true;
                try { web.CoreWebView2?.Navigate(HomeUrl); } catch { }
            }
            return;
        }

        // HTTPS-only upgrade: silently upgrade http:// to https:// (once per host, loop-safe).
        if (u.Scheme == Uri.UriSchemeHttp && u.HostNameType == UriHostNameType.Dns &&
            !u.IsLoopback && !u.Host.Equals("localhost", StringComparison.OrdinalIgnoreCase) &&
            tab.HttpsUpgraded.Add(u.Host))
        {
            e.Cancel = true;
            try { web.CoreWebView2?.Navigate("https://" + u.Authority + u.PathAndQuery + u.Fragment); } catch { }
            SetStatus("Upgraded to HTTPS: " + u.Host);
            return;
        }

        UpdateOmnibox(tab, web, u);
        SetStatus(string.Empty);
    }

    private void OnTitleChanged(BrowserTab tab)
    {
        var core = tab.Web.CoreWebView2;
        if (core is null) return;
        string title = string.IsNullOrWhiteSpace(core.DocumentTitle) ? HostOf(tab.Web.Source) : core.DocumentTitle;
        tab.Header.Text = title;
        if (tab == _active) Text = title + " — Oak Browser";
    }

    private static string HostOf(Uri? u) => u?.Host is { Length: > 0 } h ? h : "New tab";

    // ---- Tab favicons -------------------------------------------------------
    // Fetched from the WebView2 favicon service after each successful top-level
    // navigation (and title change — favicons often arrive late), cached per
    // host so every tab of a site shows the same icon instantly. Cosmetic only:
    // any failure just keeps the Oak logo on the tab.

    private static readonly Dictionary<string, Image> _faviconCache = new(StringComparer.OrdinalIgnoreCase);

    private async void UpdateTabFavicon(BrowserTab tab)
    {
        try
        {
            Uri? u = tab.Web.Source;
            if (u is null) return;
            if (u.Host.Equals("oakbb.home", StringComparison.OrdinalIgnoreCase) ||
                u.Scheme is "about" or "data" or "javascript")
            {
                tab.Header.Favicon = null; // internal pages wear the Oak logo
                return;
            }

            if (_faviconCache.TryGetValue(u.Host, out var cached))
            {
                tab.Header.Favicon = cached;
                return;
            }

            var core = tab.Web.CoreWebView2;
            if (core is null) return;
            using var stream = await core.GetFaviconAsync(CoreWebView2FaviconImageFormat.Png);
            if (stream is null || !stream.CanRead) return;
            using var decoded = new Bitmap(stream);
            if (tab.Web.IsDisposed || tab.Web.Source?.Host != u.Host) return;
            if (_faviconCache.TryGetValue(u.Host, out cached)) { tab.Header.Favicon = cached; return; }
            var icon = new Bitmap(decoded); // independent copy — detached from the stream
            lock (_faviconCache) _faviconCache[u.Host] = icon;
            tab.Header.Favicon = icon;
        }
        catch { /* no favicon for this site — the Oak logo stays */ }
    }

    // -------------------------------------------------------------- omnibox

    private void OnOmniboxKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.KeyCode == Keys.Enter)
        {
            e.SuppressKeyPress = true;
            Go();
        }
        else if (e.KeyCode == Keys.Escape)
        {
            e.SuppressKeyPress = true;
            var web = TargetWeb;
            if (_active is not null && web is not null) UpdateOmnibox(_active, web, web.Source);
        }
    }

    private void Go()
    {
        var core = TargetWeb?.CoreWebView2;
        if (core is null) return;

        string t = _omnibox.Text.Trim();
        if (t.Length == 0) return;

        string? correctedFrom = null;
        string target = t.Equals("oakbb.home", StringComparison.OrdinalIgnoreCase)
            ? HomeUrl
            : SecurityEngine.StripTrackingParams(ToTarget(t, out correctedFrom));

        if (correctedFrom is not null)
        {
            // Auto-correct kicked in: show the fix and tell the user what happened.
            SetStatus($"'{correctedFrom}' looked misspelled — going to {target}");
            _omnibox.Text = target;
        }

        try { core.Navigate(target); } catch { }
    }

    /// <summary>Convenience overload for static callers — resolves omnibox
    /// input with the active engine's search fallback.</summary>
    internal static string ToTarget(string input) => ToTarget(input, out _);

    /// <summary>
    /// Omnibox resolution: absolute URL, bare host (auto-corrected when clearly
    /// misspelled), or a web search with the active engine.
    /// <paramref name="correctedFrom"/> receives the original text when
    /// auto-correction kicked in.
    /// </summary>
    internal static string ToTarget(string input, out string? correctedFrom)
    {
        correctedFrom = null;
        string t = input.Trim();

        // Misspellings: "htps://gogle.com", "google.con", "amazin" …
        string? fixedTarget = DomainCorrector.TryCorrect(t);
        if (fixedTarget is not null)
        {
            correctedFrom = t;
            return fixedTarget;
        }

        if (Uri.TryCreate(t, UriKind.Absolute, out var abs) &&
            (abs.Scheme == Uri.UriSchemeHttp || abs.Scheme == Uri.UriSchemeHttps) &&
            abs.Host.Length > 0)
            return abs.ToString();

        if (LooksLikeHost(t))
        {
            int cut = t.IndexOfAny(['/', '?']);
            string rest = cut >= 0 ? t[cut..] : string.Empty;
            return "https://" + t[..(cut >= 0 ? cut : t.Length)] + rest;
        }

        // Default: web search with the chosen engine (DuckDuckGo unless
        // changed in Settings — see SearchEngines).
        return SearchEngines.SearchUrl(t);
    }

    private static bool LooksLikeHost(string t)
    {
        if (t.EndsWith('.') || t.Contains(' ')) return false;
        int cut = t.IndexOfAny(['/', '?']);
        string host = cut >= 0 ? t[..cut] : t;

        // Localhost with or without a port ("localhost", "localhost:8080") is always an address.
        if (host.Equals("localhost", StringComparison.OrdinalIgnoreCase) ||
            host.StartsWith("localhost:", StringComparison.OrdinalIgnoreCase)) return true;
        if (!host.Contains('.')) return false;

        foreach (char c in host)
            if (!(char.IsLetterOrDigit(c) || c is '.' or '-' or ':'))
                return false;
        return true;
    }

    private void UpdateOmnibox(BrowserTab tab, WebView2 web, Uri? u)
    {
        if (tab != _active || web != _omniTarget) return;
        RefreshBookmarkStar();
        if (u is null) return;
        if (_omnibox.Focused) return;

        if (u.Host.Equals("oakbb.home", StringComparison.OrdinalIgnoreCase))
        {
            _omnibox.Text = u.AbsolutePath is "/" or "/index.html" ? "" : "oakbb.home";
            _tips.SetToolTip(_omnibox, "Oak Browser internal page");
            return;
        }

        _omnibox.Text = u.ToString();
        _tips.SetToolTip(_omnibox, u.Scheme switch
        {
            "https" => "Secure · HTTPS",
            "http" => "Not secure · HTTP",
            "file" => "Local file",
            _ => u.Scheme
        });
    }

    private static bool IsBookmarkable(Uri? uri) =>
        uri is { IsAbsoluteUri: true, Scheme: "http" or "https" };

    private static bool CanBookmark(WebView2? web) =>
        IsBookmarkable(web?.Source) &&
        !(AppSettings.State.Bookmarks?.Any(b => b?.Url == web!.Source!.AbsoluteUri) ?? false);

    private void PaintBookmarkStar(object? sender, PaintEventArgs e)
    {
        var g = e.Graphics;
        var state = g.Save();
        g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        g.TranslateTransform(_bookmarkStar.Width / 2f, _bookmarkStar.Height / 2f);
        float scale = Ui.S(16) / 16f;
        g.ScaleTransform(scale, scale);
        using var star = new System.Drawing.Drawing2D.GraphicsPath();
        // Draw one softly rounded point and valley, then rotate for the other four.
        for (int i = 0; i < 5; i++)
        {
            float angle = i * (MathF.Tau / 5);
            float c = MathF.Cos(angle), s = MathF.Sin(angle);
            PointF P(float x, float y) => new(x*c - y*s, x*s + y*c);
            star.AddBezier(P(-.85f,-6.6f), P(-.5f,-7.6f), P(.5f,-7.6f), P(.85f,-6.6f));
            star.AddLine(P(.85f,-6.6f), P(2.04f,-3.55f));
            star.AddBezier(P(2.04f,-3.55f), P(2.18f,-3.2f), P(2.4f,-3.05f), P(2.78f,-3.02f));
        }
        star.CloseFigure();
        var color = _bookmarkStar.ForeColor;
        if (_pageBookmarked)
        {
            using var fill = new SolidBrush(color);
            g.FillPath(fill, star);
        }
        using var pen = new Pen(_bookmarkStar.Enabled ? color : Theme.TextDim, 1.25f)
            { LineJoin = System.Drawing.Drawing2D.LineJoin.Round };
        g.DrawPath(pen, star);
        g.Restore(state);
    }

    private void RefreshBookmarkStar()
    {
        var web = TargetWeb;
        bool available = IsBookmarkable(web?.Source);
        bool saved = available && !CanBookmark(web);
        _bookmarkStar.Enabled = available;
        _pageBookmarked = saved;
        _bookmarkStar.Invalidate();
        _bookmarkStar.ForeColor = saved ? (Theme.Surface == Theme.Dark ? Color.FromArgb(68, 203, 127) : Color.FromArgb(15, 136, 72)) : Theme.TextBright;
        _bookmarkStar.AccessibleName = saved ? "Remove bookmark" : "Bookmark this page";
        _tips.SetToolTip(_bookmarkStar, _bookmarkStar.AccessibleName);
    }

    private void SaveBookmark(WebView2? web)
    {
        if (!CanBookmark(web)) return;
        var uri = web!.Source!;
        var bookmarks = AppSettings.State.Bookmarks ??= new();
        string title = web.CoreWebView2?.DocumentTitle?.Trim() ?? "";
        bookmarks.Add(new SavedBookmark(title.Length == 0 ? uri.Host : title, uri.AbsoluteUri));
        bool saved = AppSettings.Save();
        if (!saved) bookmarks.RemoveAt(bookmarks.Count - 1);
        RefreshBookmarkStar();
        _tips.Show(saved ? "Bookmark saved" : "Couldn't save the bookmark", _btnBookmarks, 1600);
    }

    private void RemoveBookmark(SavedBookmark bookmark)
    {
        var bookmarks = AppSettings.State.Bookmarks;
        int index = bookmarks.IndexOf(bookmark);
        if (index < 0) return;
        bookmarks.RemoveAt(index);
        bool saved = AppSettings.Save();
        if (!saved) bookmarks.Insert(index, bookmark);
        RefreshBookmarkStar();
        _tips.Show(saved ? "Bookmark removed" : "Couldn't remove the bookmark", _btnBookmarks, 1600);
    }

    private void ShowBookmarks()
    {
        var bookmarks = AppSettings.State.Bookmarks ??= new();
        var web = TargetWeb;
        var menu = CreatePopupMenu(this);
        var add = menu.Items.Add("Bookmark this page");
        add.Enabled = CanBookmark(web);
        add.Click += (_, _) => SaveBookmark(web);
        menu.Items.Add(new ToolStripSeparator());
        var remove = new ToolStripMenuItem("Remove a bookmark");
        foreach (var bookmark in bookmarks.ToArray())
        {
            if (!Uri.TryCreate(bookmark?.Url, UriKind.Absolute, out var savedUri) || !IsBookmarkable(savedUri))
                continue;
            string title = string.IsNullOrWhiteSpace(bookmark!.Title) ? savedUri.Host : bookmark.Title;
            if (title.Length > 76) title = title[..75] + "…";
            var entry = new ToolStripMenuItem(title.Replace("&", "&&")) { ToolTipText = savedUri.AbsoluteUri };
            entry.Click += (_, _) => NewTab(savedUri.AbsoluteUri);
            remove.DropDownItems.Add(title.Replace("&", "&&"), null, (_, _) => RemoveBookmark(bookmark));
            menu.Items.Add(entry);
        }
        if (menu.Items.Count == 2) menu.Items.Add("No bookmarks yet").Enabled = false;
        else menu.Items.Add(remove);
        menu.Show(_btnBookmarks, new Point(0, _btnBookmarks.Height));
    }

    // ------------------------------------------------------------ downloads

    private void HandleBugReport(CoreWebView2 core, CoreWebView2WebMessageReceivedEventArgs args)
    {
        if (args.Source != BugReportUrl || core.Source != BugReportUrl) return;
        string json = args.WebMessageAsJson;
        if (json.Length > 13000) return;

        BugReportRequest? request;
        try { request = JsonSerializer.Deserialize<BugReportRequest>(json); }
        catch (JsonException) { return; }
        if (request?.Type != "bugReport" || request.Text is null || request.Text.Length > 2000) return;

        void Reply(string status, int words = 0, int corrections = 0, long retrySeconds = 0)
        {
            core.PostWebMessageAsJson(JsonSerializer.Serialize(new
            {
                type = "bugReportResult", revision = request.Revision, status, words, corrections, retrySeconds
            }));
        }

        (string Text, int Words, int Corrections) report;
        try { report = _bugReportSpelling.Value.Analyze(request.Text.Trim()); }
        catch (Exception ex) when (ex is COMException or InvalidCastException or ArgumentException)
        {
            Reply("dictionaryUnavailable");
            return;
        }

        if (!request.Submit || report.Words is < 10 or > 100)
        {
            long retrySeconds = 0;
            try
            {
                var remaining = BugReportStore.TimeUntilNext(HomeBridge.BugReportDirectory, DateTimeOffset.Now);
                retrySeconds = (long)Math.Ceiling(remaining.TotalSeconds);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // The save attempt still checks the cooldown under its exclusive lock.
            }
            Reply("checked", report.Words, report.Corrections, retrySeconds);
            return;
        }

        TimeSpan wait;
        try
        {
            wait = BugReportStore.Save(HomeBridge.BugReportDirectory, report.Text, _bridge.GetVersion(), DateTimeOffset.Now);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Reply("saveFailed", report.Words, report.Corrections);
            return;
        }

        Reply(wait == TimeSpan.Zero ? "saved" : "cooldown", report.Words, report.Corrections,
            (long)Math.Ceiling(wait.TotalSeconds));
    }

    private sealed record BugReportRequest(string Type, int Revision, string Text, bool Submit);

    private void ShowDownloads()
    {
        if (_pendingUpdate is not { } update)
        {
            OpenDownloadHistory();
            return;
        }

        var menu = CreatePopupMenu(this);
        menu.Items.Add("View downloads", null, (_, _) => OpenDownloadHistory());
        menu.Items.Add(new ToolStripSeparator());
        string action = update.Package == null
            ? $"Download Oak Browser {update.Version} update"
            : $"Update to {update.Version} and restart";
        var updateItem = menu.Items.Add(_installingUpdate ? "Preparing update…" : action, null, (_, _) => OpenUpdate());
        updateItem.Enabled = !_installingUpdate;
        updateItem.ToolTipText = update.Notes;
        menu.Show(_btnDownloads, new Point(0, _btnDownloads.Height));
    }

    private void OpenDownloadHistory()
    {
        try
        {
            if (TargetWeb?.CoreWebView2 is { } core) core.OpenDefaultDownloadDialog();
            else SetStatus("Downloads will be available when the tab is ready.");
        }
        catch (Exception ex)
        {
            Program.Log(ex);
            SetStatus("Couldn't open Downloads");
        }
    }

    private void RefreshDownloadsButton()
    {
        string label = _pendingUpdate is { } update
            ? $"Downloads · Oak Browser {update.Version} update available"
            : "Downloads";
        _btnDownloads.ForeColor = _pendingUpdate is null
            ? Theme.TextDim
            : Theme.Bg.GetBrightness() > .5f ? Color.DarkGreen : Color.LightGreen;
        _btnDownloads.AccessibleName = label;
        _tips.SetToolTip(_btnDownloads, label);
        _btnDownloads.Invalidate();
    }

    private void OnDownloadStarting(CoreWebView2DownloadStartingEventArgs e)
    {
        var op = e.DownloadOperation;
        string host = op.Uri is { Length: > 0 } src && Uri.TryCreate(src, UriKind.Absolute, out var du)
            ? du.Host : "unknown source";

        // First gate: ask before anything touches the disk.
        if (AppSettings.State.ConfirmDownloads)
        {
            string file = Path.GetFileName(op.ResultFilePath ?? "");
            bool ok;
            try { ok = DownloadDialog.Confirm(this, file, host, op.ResultFilePath ?? ""); }
            catch (Exception ex)
            {
                Program.Log(ex);
                ok = true; // a broken dialog must never wedge downloads
            }
            if (!ok)
            {
                e.Cancel = true;
                SetStatus("✕ Download canceled");
                return;
            }
        }

        SetStatus("⬇ Download started — VirusTotal + Microsoft Defender will check it…");

        op.StateChanged += (_, _) =>
        {
            try
            {
                if (op.State == CoreWebView2DownloadState.Completed && op.ResultFilePath is { Length: > 0 } path)
                    _ = ScanDownloadAsync(path, host);
                else if (op.State == CoreWebView2DownloadState.Interrupted)
                    SetStatus("Download interrupted");
            }
            catch { /* keep browsing alive */ }
        };
    }

    private async Task ScanDownloadAsync(string path, string host)
    {
        try
        {
            var vt = AppSettings.State.VtEnabled
                ? new VtOptions(
                    string.IsNullOrWhiteSpace(AppSettings.State.VirusTotalKey) ? null : AppSettings.State.VirusTotalKey.Trim(),
                    AppSettings.State.VtUploadUnknown)
                : new VtOptions(null, false, Wanted: false);
            await DownloadScanner.HandleAsync(path, _engine, host, vt, SetStatus,
                msg => MessageBox.Show(this, msg, "Oak Browser Threat Protection",
                    MessageBoxButtons.OK, MessageBoxIcon.Error));
        }
        catch { /* never crash over a scan */ }
    }

    // --------------------------------------------------------------- status

    private void SetStatus(string s)
    {
        void Apply()
        {
            if (!IsDisposed)
            {
                _content.AccessibleDescription = s;
                _tips.SetToolTip(_toolbar, s);
            }
        }
        if (InvokeRequired) BeginInvoke(Apply); else Apply();
    }

    /// <summary>The shield cools to warm as protections get switched off in
    /// the Security Center: all on = the classic green, then lighter green →
    /// yellow → orange → burnt orange → red when every protection is off.
    /// The checkmark always stays — the color carries the state.</summary>
    private void UpdateShieldStatus()
    {
        int off = 0;
        if (!_engine.BlockAds) off++;
        if (!_engine.BlockTrackers) off++;
        if (!_engine.BlockThreats) off++;
        if (!_engine.BlockIpNavigation) off++;
        if (!_engine.BlockThirdPartyCookies) off++;

        bool ready = _engine.Ready;
        var color = ready ? ShieldButton.ColorForProtectionsOff(off) : ShieldButton.DangerRed;
        if (_shield.StatusColor == color) return;
        _shield.StatusColor = color;
        _shield.Invalidate();
    }

    private void OnEngineStats()
    {
        void Apply()
        {
            if (IsDisposed) return;
            UpdateShieldStatus();
            _tips.SetToolTip(_shield, $"Security Center — {_engine.TotalBlocked:N0} blocked");
        }
        if (InvokeRequired) BeginInvoke(Apply); else Apply();
    }

    public void ShowSecurity()
    {
        if (_security is null || _security.IsDisposed)
        {
            _security = new SecurityDialog(_engine);
            _security.Show(this);
        }
        else
        {
            _security.Visible = true;
            _security.Activate();
        }
    }

    // ------------------------------------------- split view · screenshots · updates

    /// <summary>The pane the omnibox and nav buttons act on: the last pane used
    /// in the active tab — with split view, clicking a side hands it the address
    /// bar. Falls back to the main pane whenever the tracked pane is gone.</summary>
    private WebView2? TargetWeb
    {
        get
        {
            if (_active is null) return null;
            if (_omniTarget is not null && !_omniTarget.IsDisposed && _active.HostPanel.Contains(_omniTarget))
                return _omniTarget;
            return _active.Web;
        }
    }

    /// <summary>
    /// Split view on the active tab: a second, fully protected WebView2 beside
    /// the main one, split by a draggable divider. The omnibox and back/forward/
    /// reload act on whichever pane was used last.
    /// </summary>
    private async void ToggleSplitView()
    {
        var tab = _active;
        if (tab is null || _env is null) return;

        if (tab.SplitView)
        {
            tab.CloseSplit();
            _omniTarget = tab.Web;
            UpdateOmnibox(tab, tab.Web, tab.Web.Source);
            SetStatus("Split view closed");
            _ = WarmSplitViewAsync(tab);
            return;
        }

        WebView2 web;
        try
        {
            web = tab.PrepareSplitWeb();
            tab.ShowSplit();
            _omniTarget = tab.Web;
        }
        catch (Exception ex) { Program.Log(ex); SetStatus("Split view failed to start"); return; }

        bool ready = await (tab.SplitInitialization ??= InitializeSplitPaneAsync(tab, web));
        if (tab.SplitWeb != web || !tab.SplitView || web.IsDisposed) return;
        if (!ready)
        {
            tab.CloseSplit();
            SetStatus("Split view failed to start — try again");
            return;
        }

        try
        {
            string home = ResolveHomepage();
            if (tab.PreparedSplitUrl != home) web.Source = new Uri(home);
        }
        catch (Exception ex) { Program.Log(ex); }
        SetStatus("Split view on — click a side, then type in the address bar");
    }

    private async Task WarmSplitViewAsync(BrowserTab tab)
    {
        if (AppSettings.State.LightweightMode || tab.SplitWeb is not null) return;
        await Task.Delay(900);
        if (IsDisposed || _active != tab || tab.SplitWeb is not null || AppSettings.State.LightweightMode) return;
        try
        {
            var web = tab.PrepareSplitWeb();
            bool ready = await (tab.SplitInitialization ??= InitializeSplitPaneAsync(tab, web));
            if (!ready && tab.SplitWeb == web && !tab.SplitView) tab.CloseSplit();
        }
        catch (Exception ex) { Program.Log(ex); }
    }

    private async Task<bool> InitializeSplitPaneAsync(BrowserTab tab, WebView2 web)
    {
        if (_env is null) return false;
        try
        {
            await web.EnsureCoreWebView2Async(_env);
            if (web.IsDisposed || tab.SplitWeb != web || !_tabs.Contains(tab)) return false;
            ConfigureWebView(tab, web, isSplit: true);
            if (tab.SplitAdShieldReady is { } script) await script;
            if (web.IsDisposed || tab.SplitWeb != web) return false;
            // Preload only Oak's local Start page. Custom homepages start when
            // the user opens Split View, with the controller already available.
            if (!tab.SplitView && ResolveHomepage() == HomeUrl)
            {
                web.Source = new Uri(HomeUrl);
                tab.PreparedSplitUrl = HomeUrl;
            }
            return true;
        }
        catch (ObjectDisposedException) { return false; }
        catch (Exception ex) { Program.Log(ex); return false; }
    }

    /// <summary>Captures the pane the omnibox targets (ScreenshotTool does the work).</summary>
    private async Task TakeScreenshotAsync()
    {
        var web = TargetWeb;
        if (web is null) return;
        string? path = null;
        try
        {
            if (_screenshotPreview is { IsDisposed: false }) _screenshotPreview.Close();
            path = await ScreenshotTool.CaptureAsync(web, SetStatus);
            if (path is null || IsDisposed) return;
            ScreenshotPreview.PlayShutter();
            if (_screenshotPreview is { IsDisposed: false }) _screenshotPreview.Close();
            _screenshotPreview = new ScreenshotPreview(this, path);
            _screenshotPreview.Show(this);
        }
        catch (Exception ex)
        {
            Program.Log(ex);
            string message = path is null ? "Couldn't take a screenshot" : "Screenshot saved. Preview unavailable";
            SetStatus(message);
            if (!IsDisposed) _tips.Show(message, _toolbar, _toolbar.Width - Ui.S(280), _toolbar.Height, 2200);
        }
    }

    /// <summary>
    /// One update check. Automatic checks run quietly (45 s after launch, then
    /// every 6 h) and only surface a menu entry; a manual check always reports
    /// its result. Installed copies use Velopack for official releases.
    /// </summary>
    private volatile string _updateStatus = "{}";
    private bool _manualChecking;
    internal string UpdateStatusJson() => _updateStatus;
    internal void CheckUpdatesFromSettings() => _ = RunUpdateCheckAsync(manual: true);
    internal void InstallUpdateFromSettings() => OpenUpdate();
    private void SetUpdateStatus(string state, string message = "", string version = "") =>
        _updateStatus = JsonSerializer.Serialize(new { state, message, version });

    private async Task RunUpdateCheckAsync(bool manual)
    {
        if (IsDisposed || _installingUpdate || _manualChecking) return;
        if (!manual && !AppSettings.State.AutoUpdate) return;
        if (manual) { _manualChecking = true; SetUpdateStatus("checking"); }
        int checkId = ++_updateCheckId;
        string feedUrl = AppSettings.State.UpdateUrl;
        try
        {
            var result = await UpdateChecker.CheckAsync(feedUrl, manual);
            if (IsDisposed || checkId != _updateCheckId || AppSettings.State.UpdateUrl != feedUrl)
            {
                if (manual) SetUpdateStatus("error", "Update settings changed. Please check again.");
                return;
            }
            if (result.Update is { } upd)
            {
                _pendingUpdate = upd;
                ShowUpdateMenuItem(upd);
                RefreshDownloadsButton();
                SetStatus($"Oak Browser {upd.Version} is available in Downloads");
                SetUpdateStatus("available", "An update is available.", upd.Version);
                return;
            }
            if (result.Error is null && result.CurrentVersion is not null)
            {
                ClearPendingUpdate();
                SetUpdateStatus("current", "Oak Browser is up to date.", result.CurrentVersion);
            }
            else if (manual) SetUpdateStatus("error", result.Error ?? "Couldn't check for updates.");
        }
        catch (Exception ex)
        {
            Program.Log(ex);
            if (manual) SetUpdateStatus("error", "Couldn't check for updates. Please try again.");
        }
        finally { if (manual) _manualChecking = false; }
    }

    private void ClearPendingUpdate()
    {
        _pendingUpdate = null;
        if (_updateItem is not null)
        {
            _menu.Items.Remove(_updateItem);
            _updateItem.Dispose();
            _updateItem = null;
        }
        RefreshDownloadsButton();
    }

    /// <summary>Shows (or updates) the "update available" entry in the ☰ menu.</summary>
    private void ShowUpdateMenuItem(UpdateChecker.UpdateInfo upd)
    {
        if (_updateItem is not null)
        {
            _updateItem.Text = $"⬆  Update available — {upd.Version}";
            return;
        }
        _updateItem = new ToolStripMenuItem($"⬆  Update available — {upd.Version}") { ForeColor = Theme.Accent };
        _updateItem.Click += (_, _) => OpenUpdate();
        int at = _checkUpdatesItem is null ? _menu.Items.Count : _menu.Items.IndexOf(_checkUpdatesItem);
        _menu.Items.Insert(Math.Max(0, at), _updateItem);
    }

    private async void OpenUpdate()
    {
        if (_pendingUpdate is not { } update || _installingUpdate) return;
        if (update.Package is not { } package)
        {
            try { TargetWeb?.CoreWebView2?.Navigate(update.Url); }
            catch (Exception ex) { Program.Log(ex); SetStatus("Couldn't open the update download"); }
            return;
        }

        _installingUpdate = true;
        ++_updateCheckId;
        if (_updateItem != null) _updateItem.Enabled = false;
        using var progress = new Form
        {
            Text = $"Updating Oak Browser to {update.Version}",
            FormBorderStyle = FormBorderStyle.FixedDialog,
            StartPosition = FormStartPosition.CenterParent,
            MinimizeBox = false, MaximizeBox = false,
            ClientSize = new Size(400, 100),
            BackColor = Theme.Bg, ForeColor = Theme.TextBright
        };
        var bar = new ProgressBar { Left = 16, Top = 53, Width = 368 };
        progress.Controls.Add(new Label { Left = 16, Top = 16, Width = 368,
            Text = "Downloading update. Close this window to cancel." });
        progress.Controls.Add(bar);
        using var cancel = new CancellationTokenSource();
        progress.FormClosing += (_, _) => cancel.Cancel();
        IProgress<int> report = new Progress<int>(percent =>
        {
            if (!bar.IsDisposed) bar.Value = Math.Clamp(percent, 0, 100);
        });
        try
        {
            progress.Show(this);
            await UpdateChecker.Installer.DownloadUpdatesAsync(package, report.Report, cancel.Token);
            if (cancel.IsCancellationRequested || IsDisposed || _pendingUpdate != update) return;
            UpdateChecker.Installer.WaitExitThenApplyUpdates(package.TargetFullRelease, silent: false, restart: true);
            Close();
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested) { }
        catch (Exception ex)
        {
            Program.Log(ex);
            if (!IsDisposed) MessageBox.Show(this, $"Update failed. You can retry from Downloads.\n\n{ex.Message}",
                "Oak Browser", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        finally
        {
            _installingUpdate = false;
            if (!IsDisposed && _updateItem != null) _updateItem.Enabled = true;
        }
    }

    // ----------------------------------------------------- general settings

    /// <summary>
    /// The homepage to open for new tabs and the Home button: the configured
    /// homepage, with the built-in start page as the default.
    /// </summary>
    internal static string ResolveHomepage()
    {
        string t = (AppSettings.State.Homepage ?? "").Trim();
        if (t.Length == 0 || t.Contains("oakbb.home", StringComparison.OrdinalIgnoreCase))
            return HomeUrl;
        return ToTarget(t);
    }

    public string GeneralJson() => JsonSerializer.Serialize(new
    {
        homepage = AppSettings.State.Homepage,
        searchEngine = SearchEngines.Current.Id,
        // action: the search endpoint — the Start page builds its form's GET
        // action from it and detects engine switches by watching it change.
        engines = SearchEngines.All.Select(e => new { id = e.Id, name = e.Name, action = e.Action, warning = e.Warning }),
        restoreSession = AppSettings.State.RestoreSession,
        history = AppSettings.State.HistoryEnabled,
        clearHistoryOnExit = AppSettings.State.ClearHistoryOnExit,
        sleepingTabs = AppSettings.State.SleepingTabs,
        sleepMinutes = AppSettings.State.SleepMinutes,
        lightweight = AppSettings.State.LightweightMode,
        widgets = AppSettings.State.Widgets ?? "",
        autoUpdate = AppSettings.State.AutoUpdate,
        updateUrl = AppSettings.State.UpdateUrl ?? ""
    });

    public void SetGeneralBool(string key, bool value)
    {
        switch (key)
        {
            case "restoreSession": AppSettings.State.RestoreSession = value; break;
            case "history": AppSettings.State.HistoryEnabled = value; break;
            case "clearHistoryOnExit": AppSettings.State.ClearHistoryOnExit = value; break;
            case "sleepingTabs": AppSettings.State.SleepingTabs = value; break;
            case "lightweight": AppSettings.State.LightweightMode = value; break;
            case "autoUpdate": AppSettings.State.AutoUpdate = value; break;
            default: return;
        }
        AppSettings.Save();
    }

    public void SetSleepMinutes(int minutes)
    {
        AppSettings.State.SleepMinutes = Math.Clamp(minutes, 1, 720);
        AppSettings.Save();
    }

    public void SetWidgets(string value)
    {
        AppSettings.State.Widgets = value ?? "";
        AppSettings.Save();
    }

    /// <summary>Saves the search engine choice from the settings page (an
    /// engine id from SearchEngines.All) and refreshes the omnibox hint.</summary>
    public void SetSearchEngine(string id)
    {
        var engine = SearchEngines.All.FirstOrDefault(e => e.Id == id);
        if (engine is null) return;
        var previous = AppSettings.State.SearchEngine;
        AppSettings.State.SearchEngine = engine.Id;
        if (!AppSettings.Save())
        {
            AppSettings.State.SearchEngine = previous;
            MessageBox.Show(this, "Oak couldn't save the search engine.", "Search engine");
        }
        RefreshSearchButton();
        foreach (var web in _tabs.SelectMany(t => new[] { t.Web, t.SplitWeb }))
        {
            try
            {
                if (web is { IsDisposed: false } && web.Source?.Host == "oakbb.home")
                    web.CoreWebView2?.PostWebMessageAsString("oak-search-changed");
            }
            catch (InvalidOperationException) { /* tab closed during the change */ }
        }
    }

    private void ShowMainMenu(Control button)
    {
        var area = (Screen.PrimaryScreen ?? Screen.FromControl(this)).WorkingArea;
        var anchor = button.PointToScreen(new Point(button.Width, button.Height + Ui.S(3)));
        if (!area.Contains(button.PointToScreen(new Point(button.Width / 2, 0))))
            anchor = new Point(area.Right - Ui.S(8), area.Top + _tabStrip.Height + _toolbar.Height);
        _menu.MaximumSize = area.Size;
        _menu.Show(MenuOrigin(area, anchor, _menu.GetPreferredSize(area.Size)));
        // Opening can add items and WinForms can rescale the menu for the monitor.
        if (_menu.Visible) _menu.Location = MenuOrigin(area, anchor, _menu.Size);
    }

    internal static Point MenuOrigin(Rectangle area, Point anchor, Size size) => new(
        Math.Clamp(anchor.X - size.Width, area.Left, Math.Max(area.Left, area.Right - size.Width)),
        Math.Clamp(anchor.Y, area.Top, Math.Max(area.Top, area.Bottom - size.Height)));

    private void ShowEngineMenu()
    {
        var menu = CreatePopupMenu(this);
        menu.ShowCheckMargin = true;
        menu.ShowImageMargin = true;
        menu.ImageScalingSize = new Size(Ui.S(16), Ui.S(16));
        foreach (var engine in SearchEngines.All)
        {
            var item = new ToolStripMenuItem(engine.Name) {
                Image = _engineButton.LogoFor(engine.Id),
                Margin = new Padding(0, Ui.S(3), 0, Ui.S(3)),
                Checked = engine.Id == SearchEngines.Current.Id, ForeColor = Theme.TextBright
            };
            item.Click += (_, _) => {
                if (engine.Id != SearchEngines.Current.Id)
                {
                    if (engine.Id != "duckduckgo" && MessageBox.Show(this,
                        $"Send searches from the address bar and Start page to {engine.Name}?",
                        "Change search engine", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
                    SetSearchEngine(engine.Id);
                }
                _omnibox.Focus();
            };
            menu.Items.Add(item);
        }
        menu.Show(_engineButton, new Point(0, _engineButton.Height + Ui.S(5)));
    }

    private void RefreshSearchButton()
    {
        var engine = SearchEngines.Current;
        _engineButton.AccessibleName = $"Change search engine, currently {engine.Name}";
        _tips.SetToolTip(_engineButton, $"Change search engine ({engine.Name})");
        _engineButton.Invalidate();
        _omnibox.PlaceholderText = $"Search with {engine.Name} or enter address";
    }

    public void SetHomepage(string value)
    {
        AppSettings.State.Homepage = (value ?? "").Trim();
        AppSettings.Save();
    }

    /// <summary>Saves the update-feed URL from the settings page — a JSON manifest
    /// with the newest version, the download URL and optional release notes.</summary>
    public void SetUpdateUrl(string value)
    {
        string url = (value ?? "").Trim();
        if (url == AppSettings.State.UpdateUrl) return;
        AppSettings.State.UpdateUrl = url;
        ClearPendingUpdate();
        AppSettings.Save();
    }

    private bool _welcomeLeavesTaken;

    /// <summary>
    /// Runs the welcome once, on the first finished page in the active tab.
    /// </summary>
    private async Task ShowWelcomeLeavesAsync(CoreWebView2 core)
    {
        if (_welcomeLeavesTaken || AppSettings.State.LightweightMode) return;
        if (!Uri.TryCreate(core.Source, UriKind.Absolute, out var source) ||
            source.Scheme is not ("http" or "https")) return;
        _welcomeLeavesTaken = true;
        try { await core.ExecuteScriptAsync(WelcomeLeaves.Script); }
        catch (Exception ex) { Program.Log(ex); }
    }

    // ------------------------------------------------------ background image

    /// <summary>
    /// Picks a picture for the Start/Settings background. The file is copied
    /// into %APPDATA%\Oak Browser\wallpaper so the original can move or disappear;
    /// the pages pick the change up on their next theme poll.
    /// </summary>
    public void PickWallpaper()
    {
        using var dlg = new OpenFileDialog
        {
            Title = "Choose a background image",
            Filter = "Images|*.jpg;*.jpeg;*.png;*.webp;*.bmp;*.gif;*.jfif|All files|*.*"
        };
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        try
        {
            string dir = WallpaperFolder();
            Directory.CreateDirectory(dir);
            foreach (var old in Directory.GetFiles(dir, "wallpaper.*"))
                try { File.Delete(old); } catch { /* best effort */ }
            string name = "wallpaper" + Path.GetExtension(dlg.FileName).ToLowerInvariant();
            File.Copy(dlg.FileName, Path.Combine(dir, name), overwrite: true);
            AppSettings.State.Wallpaper = name;
            AppSettings.Save();
            SetStatus("Background image updated");
        }
        catch (Exception ex) { Program.Log(ex); SetStatus("Couldn't set the background image"); }
    }

    /// <summary>Removes the custom background image and its stored copy.</summary>
    public void ClearWallpaper()
    {
        try
        {
            string dir = WallpaperFolder();
            if (Directory.Exists(dir))
                foreach (var f in Directory.GetFiles(dir, "wallpaper.*"))
                    try { File.Delete(f); } catch { /* best effort */ }
        }
        catch (Exception ex) { Program.Log(ex); }
        AppSettings.State.Wallpaper = "";
        AppSettings.Save();
    }

    // ------------------------------------------------------ session restore

    private static string SessionFilePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Oak Browser", "session.json");

    private void SaveSession()
    {
        try
        {
            if (!AppSettings.State.RestoreSession)
            {
                File.Delete(SessionFilePath + ".active");
                File.Delete(SessionFilePath); // no-op when the file doesn't exist
                return;
            }
            if (_tabs.Count == 0) return; // Closed during initialization.
            var urls = new List<string>();
            int focus = -1;
            foreach (var tab in _tabs)
            {
                var url = tab.Web.Source?.AbsoluteUri;
                if (string.IsNullOrEmpty(url) || url == "about:blank")
                    url = _restoring.GetValueOrDefault(tab) ?? url;
                if (string.IsNullOrEmpty(url)) continue;
                if (tab == _active) focus = urls.Count;
                urls.Add(url);
            }
            Directory.CreateDirectory(Path.GetDirectoryName(SessionFilePath)!);
            File.WriteAllText(SessionFilePath, JsonSerializer.Serialize(urls));
            File.WriteAllText(SessionFilePath + ".active", focus.ToString());
        }
        catch (Exception ex) { Program.Log(ex); }
    }

    private static List<string>? LoadSession()
    {
        try
        {
            if (!AppSettings.State.RestoreSession || !File.Exists(SessionFilePath)) return null;
            return JsonSerializer.Deserialize<List<string>>(File.ReadAllText(SessionFilePath));
        }
        catch (Exception ex) { Program.Log(ex); return null; }
    }

    // -------------------------------------------------------------- history

    private void RecordHistory(BrowserTab tab, WebView2 web)
    {
        if (!AppSettings.State.HistoryEnabled || tab.NavigationWasBlocked(web)) return;
        try
        {
            var u = web.Source;
            if (u is null || u.Host.Equals("oakbb.home", StringComparison.OrdinalIgnoreCase)) return;
            string? title = web.CoreWebView2?.DocumentTitle;
            if (string.IsNullOrWhiteSpace(title)) title = HostOf(u);
            _history.Record(u.ToString(), title);
        }
        catch { /* history is best-effort */ }
    }

    private static void SyncWebsiteTheme(CoreWebView2 core)
    {
        bool dark = Theme.Surface == Theme.Dark;
        core.Profile.PreferredColorScheme = dark
            ? CoreWebView2PreferredColorScheme.Dark
            : CoreWebView2PreferredColorScheme.Light;

        // DuckDuckGo stores its kae theme preference in the ae cookie.
        // Keep the preference on its own site without changing search URLs.
        var cookies = core.CookieManager;
        var preference = cookies.CreateCookie("ae", dark ? "d" : "-1", ".duckduckgo.com", "/");
        preference.IsSecure = true;
        cookies.AddOrUpdateCookie(preference);
    }

    private SurfaceTheme? _appliedWebsiteSurface;

    private void OnThemeChanged()
    {
        void Apply()
        {
            if (IsDisposed) return;
            bool surfaceChanged = _appliedWebsiteSurface != Theme.Surface;
            _appliedWebsiteSurface = Theme.Surface;
            _content.BackColor = Theme.Bg2;

            // Surfaces (background switch: Black ↔ White)
            foreach (var c in _bgControls) c.BackColor = Theme.Bg;
            foreach (var c in _panelControls) c.BackColor = Theme.Panel;
            if (_toolTable is not null) _toolTable.BackColor = Theme.Bg;
            if (_toolTable is not null) foreach (Control c in _toolTable.Controls) if (c is not TextBox) c.BackColor = Theme.Bg;

            _tabStrip.BackColor = _tabsFlow.BackColor = _btnMin.Parent!.BackColor =
                Theme.Surface == Theme.Dark ? Theme.Bg2 : Theme.Bg;
            _omnibox.Parent!.BackColor = Theme.Bg2;
            _bookmarkStar.BackColor = Theme.Bg2;
            _bookmarkStar.FlatAppearance.MouseOverBackColor = Theme.Hover;
            RefreshBookmarkStar();
            _engineButton.Invalidate();
            _omniPill.BackColor = Theme.Bg2;
            _omniPill.BorderColor = Color.Transparent;
            _omnibox.BackColor = Theme.Bg2;
            _omnibox.ForeColor = Theme.TextBright;
            _omniPill.Invalidate();

            // Icon buttons repaint straight from Theme.*
            _btnNewTab.ForeColor = Theme.TextDim;
            RefreshDownloadsButton();
            _btnBookmarks.ForeColor = Theme.TextDim;
            foreach (var b in _navButtons) b.ForeColor = Theme.TextDim;
            _btnMin.ForeColor = Theme.TextBright;
            _btnMax.ForeColor = Theme.TextBright;
            _btnClose.ForeColor = Theme.TextBright;
            foreach (var b in _glyphButtons) b.Invalidate();
            _shield.Invalidate();

            // Tabs and web content follow the surface too.
            foreach (var t in _tabs)
            {
                t.HostPanel.BackColor = t.Split.Panel1.BackColor = t.Split.Panel2.BackColor = Theme.Bg2;
                t.Web.DefaultBackgroundColor = Theme.Bg2;
                t.Header.Invalidate();
                if (t.SplitWeb is { IsDisposed: false } split) split.DefaultBackgroundColor = Theme.Bg2;
            }
            if (surfaceChanged)
            {
                Program.SetWebViewBackground();
                // All panes using the same profile pick up the setting together.
                var core = _tabs.SelectMany(t => new[] { t.Web, t.SplitWeb })
                    .Append(_warm?.Web)
                    .FirstOrDefault(web => web is { IsDisposed: false, CoreWebView2: not null })?.CoreWebView2;
                if (core is not null)
                {
                    try { SyncWebsiteTheme(core); }
                    catch (Exception ex) { Program.Log(ex); }
                }
            }
            if (_warm is not null)
            {
                _warm.HostPanel.BackColor = _warm.Split.Panel1.BackColor = _warm.Split.Panel2.BackColor = Theme.Bg2;
                _warm.Web.DefaultBackgroundColor = Theme.Bg2;
            }

            // Menu follows.
            _menu.BackColor = Theme.Panel;
            foreach (ToolStripItem item in _menu.Items) item.ForeColor = Theme.TextBright;

            // Mica tint follows the theme (glass tab strip, Windows 11).
            Chrome.ApplyGlass(Handle, dark: Theme.Bg.GetBrightness() < 0.5f);
            _tabStrip.Invalidate(true);
        }
        if (InvokeRequired) BeginInvoke(Apply); else Apply();
    }

    public void ReloadBlocklists() => _engine.LoadUserLists();

    public string ProtectionJson() => JsonSerializer.Serialize(new
    {
        ads = _engine.BlockAds,
        trackers = _engine.BlockTrackers,
        threats = _engine.BlockThreats,
        ipNav = _engine.BlockIpNavigation,
        cookies = _engine.BlockThirdPartyCookies,
        confirmDl = AppSettings.State.ConfirmDownloads,
        vt = AppSettings.State.VtEnabled,
        vtUpload = AppSettings.State.VtUploadUnknown
    });

    public void SetProtection(string key, bool value)
    {
        switch (key)
        {
            case "ads": _engine.BlockAds = value; AppSettings.State.Ads = value; break;
            case "trackers": _engine.BlockTrackers = value; AppSettings.State.Trackers = value; break;
            case "threats": _engine.BlockThreats = value; AppSettings.State.Threats = value; break;
            case "ipnav": _engine.BlockIpNavigation = value; AppSettings.State.IpNav = value; break;
            case "cookies": _engine.BlockThirdPartyCookies = value; AppSettings.State.ThirdPartyCookies = value; break;
            case "confirmdl": AppSettings.State.ConfirmDownloads = value; break;
            case "vt": AppSettings.State.VtEnabled = value; break;
            case "vtupload": AppSettings.State.VtUploadUnknown = value; break;
        }
        AppSettings.Save();
        _engine.RaiseChanged();
    }

    public string EngineStatsJson() => JsonSerializer.Serialize(new
    {
        version = UpdateChecker.CurrentVersion,
        engine = SearchEngines.Current.Name,
        ads = _engine.AdsBlocked,
        trackers = _engine.TrackersBlocked,
        threats = _engine.ThreatsBlocked,
        cookies = _engine.CookiesBlocked,
        total = _engine.TotalBlocked
    });

    // -------------------------------------------------------------- shortcuts

    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.KeyData == (Keys.Control | Keys.J)) { e.SuppressKeyPress=true; ShowDownloads(); }
        else if (e.KeyData == (Keys.Control | Keys.P)) { e.SuppressKeyPress=true; TargetWeb?.CoreWebView2?.ShowPrintUI(); }
        else if (e.KeyData == (Keys.Control | Keys.Shift | Keys.Q)) { e.SuppressKeyPress=true; Close(); }
        else if (e.Control && e.Shift && e.KeyCode == Keys.T) { e.Handled = true; ReopenClosedTab(); }
        else if (e.Control && e.KeyCode == Keys.T) { e.Handled = true; NewTab(); }
        else if (e.Control && e.KeyCode == Keys.W) { e.Handled = true; if (_active is not null) CloseTab(_active); }
        else if (e.Control && e.KeyCode == Keys.L) { e.Handled = true; _omnibox.Focus(); _omnibox.SelectAll(); }
        else if (e.Control && e.Shift && e.KeyCode == Keys.S) { e.Handled = true; _ = TakeScreenshotAsync(); }
        else if (e.Control && e.Alt && e.KeyCode == Keys.S) { e.Handled = true; ToggleSplitView(); }
    }

    private static string AssetsFolder() => Path.Combine(AppContext.BaseDirectory, "assets");

    /// <summary>Where the chosen background image lives: %APPDATA%\Oak Browser\wallpaper.</summary>
    public static string WallpaperFolder() => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Oak Browser", "wallpaper");

    /// <summary>Oak tree logo, embedded as assets\app.ico (16–256 px).</summary>
    private static Icon? LoadAppIcon()
    {
        try
        {
            using var s = typeof(MainForm).Assembly.GetManifestResourceStream("OakBB.assets.app.ico");
            return s is null ? null : new Icon(s);
        }
        catch { return null; }
    }
}
