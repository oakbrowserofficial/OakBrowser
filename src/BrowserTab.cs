using Microsoft.Web.WebView2.WinForms;

namespace OakBB;

/// <summary>
/// One browser tab: its WebView2, hosting panel and header button — plus the
/// optional split-screen second pane.
/// </summary>
public sealed class BrowserTab : IDisposable
{
    public Panel HostPanel { get; }
    public WebView2 Web { get; }
    public TabHeader Header { get; }

    /// <summary>
    /// Split-screen host: Panel1 always carries the main WebView, Panel2 the
    /// optional second one. Panel2 starts collapsed, so a split-capable tab
    /// costs nothing until split view is switched on for it.
    /// </summary>
    public SplitContainer Split { get; }

    /// <summary>The optional second pane (lazily created by <see cref="CreateSplitWeb"/>).</summary>
    public WebView2? SplitWeb { get; private set; }
    internal Task<bool>? SplitInitialization { get; set; }
    internal string? PreparedSplitUrl { get; set; }
    internal Task? MainAdShieldReady { get; set; }
    internal Task? SplitAdShieldReady { get; set; }

    /// <summary>True while this tab shows two panes side by side.</summary>
    public bool SplitView { get; private set; }

    /// <summary>Hosts we have already attempted an HTTPS upgrade for (prevents redirect loops).</summary>
    public HashSet<string> HttpsUpgraded { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Top-level navigation currently in flight (set in NavigationStarting, cleared on
    /// completion). Lets the cookie guard tell "the user is navigating to this site"
    /// (first-party — keep logins working) apart from subframe/subresource loads.
    /// </summary>
    public Uri? PendingTopNav;
    private Uri? _pendingSplitNavigation;

    /// <summary>The top-level document currently on screen was blocked by the security engine (skip history).</summary>
    public bool LastTopNavBlocked;
    private bool _lastSplitNavigationBlocked;

    public Uri? PendingNavigation(WebView2 pane) => pane == Web ? PendingTopNav : _pendingSplitNavigation;

    public void SetPendingNavigation(WebView2 pane, Uri? uri)
    {
        if (pane == Web) PendingTopNav = uri;
        else _pendingSplitNavigation = uri;
    }

    public bool NavigationWasBlocked(WebView2 pane) => pane == Web ? LastTopNavBlocked : _lastSplitNavigationBlocked;

    public void SetNavigationBlocked(WebView2 pane, bool blocked)
    {
        if (pane == Web) LastTopNavBlocked = blocked;
        else _lastSplitNavigationBlocked = blocked;
    }

    /// <summary>When this tab was last the active tab (UTC) — drives tab sleeping.</summary>
    public DateTime LastActiveUtc = DateTime.UtcNow;

    /// <summary>True while the tab's WebView2 is suspended to save memory (Sleeping tabs).</summary>
    public bool IsAsleep;

    public BrowserTab()
    {
        Header = new TabHeader { Text = "New tab" };
        // Blank-frame color must match the start page's own background (index.html
        // uses #ffffff / #1c1b22 = Theme.Bg2), so the engine's first presented
        // frames are indistinguishable from the loaded page — no visible flash.
        HostPanel = new Panel { Dock = DockStyle.Fill, Visible = false, BackColor = Theme.Bg2 };
        Web = new WebView2 { Dock = DockStyle.Fill, DefaultBackgroundColor = Theme.Bg2 };

        Split = new SplitContainer
        {
            Dock = DockStyle.Fill,
            BackColor = Theme.Field,               // the divider strip between the panes
            SplitterWidth = Math.Max(3, Ui.S(5)),
            Panel2Collapsed = true,                // zero cost until split view is on
            TabStop = false,
        };
        Split.Panel1.BackColor = Theme.Bg2;
        Split.Panel2.BackColor = Theme.Bg2;
        Split.Panel1.Controls.Add(Web);
        HostPanel.Controls.Add(Split);
    }

    /// <summary>
    /// Creates or reuses the second pane without changing the visible layout.
    /// </summary>
    internal WebView2 PrepareSplitWeb()
    {
        if (SplitWeb is { IsDisposed: false } existing) return existing;

        var web = new WebView2 { Dock = DockStyle.Fill, DefaultBackgroundColor = Theme.Bg2 };
        SplitWeb = web;
        Split.Panel2.Controls.Add(web);
        return web;
    }

    internal void ShowSplit()
    {
        Split.Panel2Collapsed = false;
        SplitView = true;

        void Place(object? s, EventArgs e)
        {
            try { Split.SplitterDistance = Math.Max(Ui.S(160), Split.Width / 2); }
            catch { /* layout not ready yet — the next Resize retries */ }
            Split.Resize -= Place;
        }
        Split.Resize += Place;
        if (Split.Width > Ui.S(340)) Place(null, EventArgs.Empty);
    }

    /// <summary>Collapses the split and frees the second pane's WebView2 entirely.</summary>
    public void CloseSplit()
    {
        _pendingSplitNavigation = null;
        _lastSplitNavigationBlocked = false;
        SplitInitialization = null;
        PreparedSplitUrl = null;
        SplitAdShieldReady = null;
        SplitView = false;
        Split.Panel2Collapsed = true;
        if (SplitWeb is not null)
        {
            try { SplitWeb.Dispose(); } catch { /* already gone */ }
            SplitWeb = null;
        }
    }

    public void Dispose()
    {
        Web.Dispose();
        if (SplitWeb is not null)
        {
            try { SplitWeb.Dispose(); } catch { /* already gone */ }
            SplitWeb = null;
        }
        Split.Dispose();
        HostPanel.Dispose();
        Header.Dispose();
    }
}
