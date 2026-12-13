namespace OakBB;

/// <summary>
/// Oak Browser Security Center: live block counters, per-category toggles and the
/// log of recently blocked requests.
/// </summary>
public sealed class SecurityDialog : Form
{
    private readonly SecurityEngine _engine;
    private TableLayoutPanel? _table;
    private FlowLayoutPanel? _countersPanel;
    private FlowLayoutPanel? _togglesPanel;
    private FlowLayoutPanel? _buttonsPanel;

    private readonly Label _lblTotal = MakeLabel(13f, Theme.TextBright);
    private readonly Label _lblAds = MakeLabel(10f, Theme.TextDim);
    private readonly Label _lblTrackers = MakeLabel(10f, Theme.TextDim);
    private readonly Label _lblThreats = MakeLabel(10f, Theme.TextDim);
    private readonly Label _lblCookies = MakeLabel(10f, Theme.TextDim);

    private readonly CheckBox _chkAds = MakeToggle("Block ads", "Ad networks & ad serving domains");
    private readonly CheckBox _chkTrackers = MakeToggle("Block trackers", "Analytics & cross-site tracking");
    private readonly CheckBox _chkThreats = MakeToggle("Block threats", "Malware, phishing & cryptojacking hosts");
    private readonly CheckBox _chkIp = MakeToggle("Block raw-IP sites", "Phishing guard for direct IP-address navigation");
    private readonly CheckBox _chkCookies = MakeToggle("Block third-party cookies",
        "Cookies from other sites never travel with your requests, and third parties can't plant new ones. First-party logins are untouched.");
    private readonly CheckBox _chkDlConfirm = MakeToggle("Ask before every download",
        "Oak Browser asks for confirmation before anything is saved to disk. Downloads are still scanned with Microsoft Defender afterwards.");

    private readonly ListView _list = new();
    private readonly StatusStrip _status = new();
    private readonly ToolStripStatusLabel _statusLabel = new();

    public SecurityDialog(SecurityEngine engine)
    {
        _engine = engine;

        Text = "Oak Browser Security Center";
        Size = new Size(Ui.S(860), Ui.S(560));
        MinimumSize = new Size(Ui.S(700), Ui.S(460));
        BackColor = Theme.Bg;
        ForeColor = Theme.TextBright;
        Font = new Font("Segoe UI", 9.5f);
        StartPosition = FormStartPosition.CenterParent;
        ShowInTaskbar = false;

        BuildLayout();
        WireToggles();
        RefreshAll();

        _engine.StatsChanged += OnEngineStats;
        Theme.Changed += OnThemeChanged;
        FormClosed += (_, _) =>
        {
            _engine.StatsChanged -= OnEngineStats;
            Theme.Changed -= OnThemeChanged;
        };
    }

    /// <summary>Follows the Black/White surface switch live.</summary>
    private void OnThemeChanged()
    {
        if (IsDisposed) return;
        if (InvokeRequired) { BeginInvoke(OnThemeChanged); return; }

        BackColor = Theme.Bg;
        ForeColor = Theme.TextBright;
        if (_table is not null) _table.BackColor = Theme.Bg;
        if (_countersPanel is not null) _countersPanel.BackColor = Theme.Panel;
        if (_togglesPanel is not null) _togglesPanel.BackColor = Theme.Bg;
        if (_buttonsPanel is not null) _buttonsPanel.BackColor = Theme.Bg;
        _list.BackColor = Theme.Panel;
        _list.ForeColor = Theme.TextBright;
        _status.BackColor = Theme.Panel;
        _statusLabel.ForeColor = Theme.TextDim;
        _lblTotal.ForeColor = Theme.Accent;
        _lblAds.ForeColor = Theme.TextDim;
        _lblTrackers.ForeColor = Theme.TextDim;
        _lblThreats.ForeColor = Theme.TextDim;
        _lblCookies.ForeColor = Theme.TextDim;
        foreach (var cb in new[] { _chkAds, _chkTrackers, _chkThreats, _chkIp, _chkCookies, _chkDlConfirm })
            cb.ForeColor = Theme.TextBright;
        if (_buttonsPanel is not null)
            foreach (Control c in _buttonsPanel.Controls)
                if (c is Button b) { b.BackColor = Theme.TabIdle; b.ForeColor = Theme.TextBright; }
    }

    private void BuildLayout()
    {
        var table = new TableLayoutPanel { Dock = DockStyle.Fill, BackColor = Theme.Bg, ColumnCount = 1, RowCount = 4 };
        _table = table;
        table.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        table.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        table.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        table.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        // Row 0 — counters
        var counters = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill, AutoSize = true, BackColor = Theme.Panel, Padding = new Padding(12, 10, 12, 8)
        };
        _countersPanel = counters;
        _lblTotal.AutoSize = true;
        _lblTotal.ForeColor = Theme.Accent;
        _lblTotal.Font = new Font("Segoe UI", 15f, FontStyle.Bold);
        _lblTotal.Margin = new Padding(0, 0, 24, 0);
        counters.Controls.AddRange(new Control[]
        {
            _lblTotal, _lblAds, _lblTrackers, _lblThreats, _lblCookies
        });

        // Row 1 — toggles
        var toggles = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill, AutoSize = true, BackColor = Theme.Bg,
            Padding = new Padding(10, 6, 10, 6)
        };
        _togglesPanel = toggles;
        foreach (var cb in new[] { _chkAds, _chkTrackers, _chkThreats, _chkIp, _chkCookies, _chkDlConfirm })
        {
            cb.AutoSize = true;
            cb.Margin = new Padding(8, 8, 8, 8);
            toggles.Controls.Add(cb);
        }

        // Row 2 — blocked-request log
        _list.Dock = DockStyle.Fill;
        _list.View = View.Details;
        _list.FullRowSelect = true;
        _list.MultiSelect = false;
        _list.HideSelection = true;
        _list.BackColor = Theme.Panel;
        _list.ForeColor = Theme.TextBright;
        _list.BorderStyle = BorderStyle.None;
        _list.Columns.Add("Time", 90);
        _list.Columns.Add("Category", 100);
        _list.Columns.Add("Host / file", 280);
        _list.Columns.Add("Reason", 330);

        // Row 3 — buttons
        var buttons = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill, AutoSize = true, FlowDirection = FlowDirection.RightToLeft, BackColor = Theme.Bg,
            Padding = new Padding(10)
        };
        _buttonsPanel = buttons;
        var btnClose = MakeButton("Close");
        btnClose.Click += (_, _) => Close();
        var btnFolder = MakeButton("Open blocklists folder");
        btnFolder.Click += (_, _) => OpenListFolder();
        var btnReload = MakeButton("Reload blocklists");
        btnReload.Click += (_, _) => { _engine.LoadUserLists(); RefreshAll(); };
        var btnClear = MakeButton("Clear counters");
        btnClear.Click += (_, _) => _engine.Reset();
        buttons.Controls.AddRange(new Control[] { btnClose, btnFolder, btnReload, btnClear });

        table.Controls.Add(counters, 0, 0);
        table.Controls.Add(toggles, 0, 1);
        table.Controls.Add(_list, 0, 2);
        table.Controls.Add(buttons, 0, 3);
        Controls.Add(table);

        _status.BackColor = Theme.Panel;
        _status.SizingGrip = false;
        _statusLabel.ForeColor = Theme.TextDim;
        _statusLabel.Text = "Every request is screened locally — nothing leaves your machine.";
        _status.Items.Add(_statusLabel);
        Controls.Add(_status);
    }

    private static CheckBox MakeToggle(string title, string tip)
    {
        var cb = new CheckBox
        {
            Text = title, ForeColor = Theme.TextBright, AutoSize = true,
            Font = new Font("Segoe UI", 10f)
        };
        var tip2 = new ToolTip { InitialDelay = 300 };
        tip2.SetToolTip(cb, tip);
        return cb;
    }

    private static Label MakeLabel(float size, Color color) => new()
    {
        AutoSize = true, ForeColor = color, Font = new Font("Segoe UI", size), Margin = new Padding(0, 0, 20, 0)
    };

    private static Button MakeButton(string text) => new()
    {
        Text = text, AutoSize = true,
        FlatStyle = FlatStyle.Flat,
        BackColor = Theme.TabIdle, ForeColor = Theme.TextBright,
        Font = new Font("Segoe UI", 9.5f), Margin = new Padding(6, 4, 6, 4)
    };

    private void WireToggles()
    {
        // Mirror MainForm.SetProtection: persist every change so toggles
        // survive a restart, wherever they're flipped from.
        _chkAds.CheckedChanged += (_, _) =>
        {
            _engine.BlockAds = _chkAds.Checked;
            AppSettings.State.Ads = _chkAds.Checked;
            AppSettings.Save();
            _engine.RaiseChanged();
        };
        _chkTrackers.CheckedChanged += (_, _) =>
        {
            _engine.BlockTrackers = _chkTrackers.Checked;
            AppSettings.State.Trackers = _chkTrackers.Checked;
            AppSettings.Save();
            _engine.RaiseChanged();
        };
        _chkThreats.CheckedChanged += (_, _) =>
        {
            _engine.BlockThreats = _chkThreats.Checked;
            AppSettings.State.Threats = _chkThreats.Checked;
            AppSettings.Save();
            _engine.RaiseChanged();
        };
        _chkIp.CheckedChanged += (_, _) =>
        {
            _engine.BlockIpNavigation = _chkIp.Checked;
            AppSettings.State.IpNav = _chkIp.Checked;
            AppSettings.Save();
            _engine.RaiseChanged();
        };
        _chkCookies.CheckedChanged += (_, _) =>
        {
            _engine.BlockThirdPartyCookies = _chkCookies.Checked;
            AppSettings.State.ThirdPartyCookies = _chkCookies.Checked;
            AppSettings.Save();
            _engine.RaiseChanged();
        };
        _chkDlConfirm.CheckedChanged += (_, _) =>
        {
            AppSettings.State.ConfirmDownloads = _chkDlConfirm.Checked;
            AppSettings.Save();
        };
    }

    private void OnEngineStats()
    {
        if (IsDisposed) return;
        if (InvokeRequired) { BeginInvoke(RefreshAll); return; }
        RefreshAll();
    }

    private void RefreshAll()
    {
        if (IsDisposed) return;

        _chkAds.Checked = _engine.BlockAds;
        _chkTrackers.Checked = _engine.BlockTrackers;
        _chkThreats.Checked = _engine.BlockThreats;
        _chkIp.Checked = _engine.BlockIpNavigation;
        _chkCookies.Checked = _engine.BlockThirdPartyCookies;
        _chkDlConfirm.Checked = AppSettings.State.ConfirmDownloads;

        _lblTotal.Text = $"{_engine.TotalBlocked:N0} requests blocked";
        _lblAds.Text = $"Ads {_engine.AdsBlocked:N0}";
        _lblTrackers.Text = $"Trackers {_engine.TrackersBlocked:N0}";
        _lblThreats.Text = $"Threats {_engine.ThreatsBlocked:N0}";
        _lblCookies.Text = $"Cookies {_engine.CookiesBlocked:N0}";

        var recent = _engine.RecentSnapshot;
        _list.BeginUpdate();
        _list.Items.Clear();
        for (int i = recent.Count - 1; i >= 0 && _list.Items.Count < 150; i--)
        {
            var e = recent[i];
            var item = new ListViewItem(e.Time.ToString("HH:mm:ss"))
            {
                ForeColor = e.Category == BlockCategory.Threats ? Theme.Danger : Theme.TextDim
            };
            item.SubItems.Add(e.Category.Name());
            item.SubItems.Add(e.Host);
            item.SubItems.Add(e.Reason);
            _list.Items.Add(item);
        }
        _list.EndUpdate();
        _statusLabel.Text = $"{recent.Count:N0} recent events · lists: built-in + %APPDATA%\\Oak Browser\\blocklists";
    }

    private static void OpenListFolder()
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
        catch (Exception ex)
        {
            MessageBox.Show(ex.Message, "Oak Browser", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }
}
