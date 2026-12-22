using System.Collections.Concurrent;
using System.Reflection;

namespace OakBB;

public enum BlockCategory { Ads, Trackers, Threats }

public static class BlockCategoryExtensions
{
    public static string Name(this BlockCategory c) => c switch
    {
        BlockCategory.Ads => "Ad",
        BlockCategory.Trackers => "Tracker",
        BlockCategory.Threats => "Threat",
        _ => "Blocked"
    };
}

public readonly record struct Verdict(bool Blocked, BlockCategory Category, string Reason);

/// <summary>One blocked request, kept for the Security Center log.</summary>
public sealed record BlockedEntry(DateTime Time, string Host, BlockCategory Category, string Reason, string Url);

/// <summary>
/// Oak Browser's request-screening engine. Checks every WebView2 request against
/// built-in + user-supplied blocklists (one domain per line, '#' = comment).
/// Suffix matching means listing "doubleclick.net" also blocks every subdomain.
/// </summary>
public sealed class SecurityEngine
{
    public const string UserListDirName = "Oak Browser";

    // ---- Toggles (Security Center) ---------------------------------------
    public bool BlockAds { get; set; } = true;
    public bool BlockTrackers { get; set; } = true;
    public bool BlockThreats { get; set; } = true;
    /// <summary>Blocks top-level navigation to raw IP-address sites — a common phishing pattern.</summary>
    public bool BlockIpNavigation { get; set; } = true;
    /// <summary>
    /// Third-party cookie guard: requests to a site other than the one you're on
    /// never carry cookies, and third parties can't plant new ones on you.
    /// First-party logins (including redirect/SSO hops you navigate to) are untouched.
    /// </summary>
    public bool BlockThirdPartyCookies { get; set; } = true;

    // ---- Counters (updated with Interlocked; may be bumped off the UI thread) ----
    private int _adsCount;
    private int _trackersCount;
    private int _threatsCount;
    private int _cookiesCount;

    public int AdsBlocked => _adsCount;
    public int TrackersBlocked => _trackersCount;
    public int ThreatsBlocked => _threatsCount;
    public int CookiesBlocked => _cookiesCount;
    public int TotalBlocked => AdsBlocked + TrackersBlocked + ThreatsBlocked;

    public event Action? StatsChanged;
    private int _statsPending;

    private readonly object _recentLock = new();
    private readonly List<BlockedEntry> _recent = new();

    public static string UserListDirectory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), UserListDirName, "blocklists");

    // ---- List storage ------------------------------------------------------
    // Pre-sized for the built-in lists (measured at startup) so the initial
    // ~196k inserts never trigger a resize/rehash.
    private readonly ConcurrentDictionary<string, byte> _ads =
        new(Environment.ProcessorCount, 64_000);
    private readonly ConcurrentDictionary<string, byte> _trackers =
        new(Environment.ProcessorCount, 1_024);
    private readonly ConcurrentDictionary<string, byte> _threats =
        new(Environment.ProcessorCount, 192_000);
    private readonly ConcurrentDictionary<string, byte> _downloadThreats = new();
    private sealed class UserLists
    {
        public readonly ConcurrentDictionary<string, byte> Ads = new();
        public readonly ConcurrentDictionary<string, byte> Trackers = new();
        public readonly ConcurrentDictionary<string, byte> Threats = new();
    }
    private volatile UserLists _userLists = new();

    // ---- Startup -----------------------------------------------------------
    // Parsing ~196k list entries takes a few hundred ms — done on a worker
    // thread, overlapped with window construction and WebView2 startup, so it
    // never blocks the UI. No tab exists before WhenReady completes, so the
    // gate below is belt-and-suspenders: while lists load, only list-independent
    // checks (bare-IP phishing guard) are active, and the only plausible
    // traffic is the local start page.
    private volatile bool _ready;
    private readonly Task _loadTask;

    /// <summary>Completes when every blocklist is loaded and screening is fully armed.</summary>
    public Task WhenReady => _loadTask;

    /// <summary>False while the blocklists are still parsing — blocking cannot work yet.</summary>
    public bool Ready => _ready;

    public SecurityEngine()
    {
        _loadTask = Task.Run(() =>
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            LoadBuiltInLists();
            _ = PublicSuffixRules.BuiltIn.Value;
            long builtInMs = sw.ElapsedMilliseconds;
            LoadUserLists();
            _ready = true;
            Program.Mark($"blocklists ready: built-in {builtInMs} ms, user lists +{sw.ElapsedMilliseconds - builtInMs} ms " +
                         $"(ads {_ads.Count}, trackers {_trackers.Count}, threats {_threats.Count})");
            try { StatsChanged?.Invoke(); } catch { /* UI listeners must not break loading */ }
        });
    }

    // ---- Evaluation -------------------------------------------------------

    public Verdict Evaluate(Uri uri, bool isDocument)
    {
        string host = NormalizeHost(uri.Host);

        // Phishing heuristic: navigating straight to a bare IP address.
        if (isDocument && BlockIpNavigation &&
            (uri.HostNameType == UriHostNameType.IPv4 || uri.HostNameType == UriHostNameType.IPv6))
            return new Verdict(true, BlockCategory.Threats, "Direct IP-address navigation (phishing guard)");

        if (!_ready) return default; // lists still loading (see startup note above)

        var user = _userLists;
        if (BlockThreats && (Matches(_threats, host) || Matches(user.Threats, host) || Matches(_downloadThreats, host)))
            return new Verdict(true, BlockCategory.Threats, "Known malware/phishing host");
        if (BlockTrackers && (Matches(_trackers, host) || Matches(user.Trackers, host)))
            return new Verdict(true, BlockCategory.Trackers, "Tracking domain");
        if (BlockAds && (Matches(_ads, host) || Matches(user.Ads, host)))
            return new Verdict(true, BlockCategory.Ads, "Advertising domain");

        return default;
    }

    // ---- Third-party path heuristics ---------------------------------------
    // These catch ad/tracker endpoints that aren't on any domain list (e.g.
    // self-hosted on shared CDNs). Only applied to THIRD-PARTY subresources,
    // never to top-level documents, to keep false positives near zero.

    private static readonly HashSet<string> AdPathHints = new(StringComparer.OrdinalIgnoreCase)
    {
        "ads", "adserver", "adframe", "adrequest", "advert", "pagead", "banner", "banners",
        "prebid", "prebid.js", "impression", "adview", "adsystem", "adcall", "adserve",
        "popunder", "interstitial", "pubads", "showad", "ads.js", "fandom-ae-assets", "ad-engine"
    };

    private static readonly HashSet<string> TrackerPathHints = new(StringComparer.OrdinalIgnoreCase)
    {
        "analytics", "analytics.js", "gtag", "gtm.js", "gtm", "collect", "beacon", "pixel",
        "track", "tracking", "telemetry", "sitecatalyst", "omniture"
    };

    /// <summary>
    /// Path patterns so distinctive they are blocked even when served from
    /// the page's own site — first-party ad pipelines like Fandom's
    /// "silver-surfer" iframe, popunders and self-hosted /ads.js scripts.
    /// Unlike the lists above these also apply to iframe documents.
    /// </summary>
    private static readonly HashSet<string> AnyPartyAdPathHints = new(StringComparer.OrdinalIgnoreCase)
    {
        "popunder", "silver-surfer", "silver-surfer.html", "ads.js", "fandom-ae-assets"
    };

    public Verdict EvaluatePath(Uri uri, string topHost)
    {
        if (!_ready || !uri.IsAbsoluteUri) return default;
        return MatchThirdPartyPath(uri, topHost,
            MatchPath(uri, (BlockAds ? PathRule.Ad : 0) | (BlockTrackers ? PathRule.Tracker : 0)));
    }

    /// <summary>Any-party check for the strongest ad path patterns (documents included).</summary>
    public Verdict EvaluatePathAlways(Uri uri)
    {
        if (_ready && BlockAds && uri.IsAbsoluteUri && MatchPath(uri, PathRule.AnyPartyAd) != 0)
            return new Verdict(true, BlockCategory.Ads, "Ad endpoint (path pattern)");
        return default;
    }

    internal Verdict EvaluateResourcePath(Uri uri, bool isDocument, string? topHost)
    {
        if (!_ready || !uri.IsAbsoluteUri) return default;
        if (BlockAds && !isDocument && topHost is "minecraftskins.com" or "www.minecraftskins.com" &&
            IsSkindexAdLoader(uri))
            return new Verdict(true, BlockCategory.Ads, "Skindex advertising loader");
        if (BlockTrackers && !isDocument && !string.IsNullOrEmpty(topHost) &&
            IsEmbeddedTelemetry(uri.Host) && !SameParty(uri.Host, topHost))
            return new Verdict(true, BlockCategory.Trackers, "Third-party telemetry");
        PathRule enabled = BlockAds ? PathRule.AnyPartyAd : 0;
        if (!isDocument && !string.IsNullOrEmpty(topHost))
        {
            if (BlockAds) enabled |= PathRule.Ad;
            if (BlockTrackers) enabled |= PathRule.Tracker;
        }
        var matched = MatchPath(uri, enabled);
        var thirdPartyVerdict = MatchThirdPartyPath(uri, topHost, matched);
        if (thirdPartyVerdict.Blocked) return thirdPartyVerdict;
        return (matched & PathRule.AnyPartyAd) != 0
            ? new Verdict(true, BlockCategory.Ads, "Ad endpoint (path pattern)") : default;
    }

    private static bool IsSkindexAdLoader(Uri uri) =>
        // Skindex's floating Venatus player uses IMA and a dedicated Bunny Stream library.
        // Skindex also serves a fallback ad SDK and proxies its creatives locally.
        (uri.IdnHost is "www.minecraftskins.com" or "minecraftskins.com" &&
         (uri.AbsolutePath is "/s/adag/sdk.js" or "/miscjs/vnt.js" ||
          uri.AbsolutePath.StartsWith("/ndwk/rvr/", StringComparison.Ordinal))) ||
        (uri.IdnHost == "page-kit.io" && uri.AbsolutePath == "/sdk.js") ||
        uri.IdnHost == "imasdk.googleapis.com" ||
        (uri.IdnHost == "vz-442f45b2-c3e.b-cdn.net" &&
         uri.AbsolutePath.EndsWith(".m3u8", StringComparison.OrdinalIgnoreCase)) ||
        uri.AbsolutePath.StartsWith("/ad-shield/e/", StringComparison.OrdinalIgnoreCase) ||
        (uri.AbsolutePath.Equals("/loader.min.js", StringComparison.OrdinalIgnoreCase) &&
         uri.IdnHost is "html-load.com" or "content-loader.com" or "css-load.com");

    // Keep dashboards and business tools available when the user visits them directly.
    private static bool IsEmbeddedTelemetry(string host) => host is
        "api.bugsnag.com" or "app.bugsnag.com" or "browser.sentry-cdn.com" or
        "business-api.tiktok.com" or "freshmarketer.com";

    private static Verdict MatchThirdPartyPath(Uri uri, string? topHost, PathRule rules)
    {
        if ((rules & (PathRule.Ad | PathRule.Tracker)) == 0 || string.IsNullOrEmpty(topHost) ||
            SameParty(uri.Host, topHost)) return default;
        return (rules & PathRule.Ad) != 0
            ? new Verdict(true, BlockCategory.Ads, "Third-party ad endpoint (path pattern)")
            : new Verdict(true, BlockCategory.Trackers, "Third-party tracking endpoint (path pattern)");
    }

    [Flags]
    private enum PathRule { Ad = 1, Tracker = 2, AnyPartyAd = 4 }

    private static PathRule MatchPath(Uri uri, PathRule enabled)
    {
        if (enabled == 0) return 0;
        var ads = AdPathHints.GetAlternateLookup<ReadOnlySpan<char>>();
        var trackers = TrackerPathHints.GetAlternateLookup<ReadOnlySpan<char>>();
        var anyPartyAds = AnyPartyAdPathHints.GetAlternateLookup<ReadOnlySpan<char>>();
        ReadOnlySpan<char> path = uri.AbsolutePath;
        PathRule found = 0;
        foreach (var range in path.Split('/'))
        {
            var segment = path[range];
            if (segment.IsEmpty) continue;
            if (segment.Contains('%')) segment = Uri.UnescapeDataString(segment.ToString()).AsSpan();
            if ((enabled & PathRule.Ad) != 0 && ads.Contains(segment)) found |= PathRule.Ad;
            if ((enabled & PathRule.Tracker) != 0 && trackers.Contains(segment)) found |= PathRule.Tracker;
            if ((enabled & PathRule.AnyPartyAd) != 0 && anyPartyAds.Contains(segment)) found |= PathRule.AnyPartyAd;
            if (found == enabled) break;
        }
        return found;
    }

    // ---- Tracking-parameter stripping ---------------------------------------
    // Removes click-tracking query parameters (utm_*, fbclid, gclid…) from
    // top-level navigations. Shared links arrive clean and sites can't tie
    // your visit back to the campaign link you clicked.

    private static readonly HashSet<string> TrackParams =
    new(StringComparer.Ordinal)
    {
        "fbclid", "gclid", "gclsrc", "msclkid", "dclid", "mc_eid", "igshid",
        "_hsenc", "_hsmi", "yclid", "twclid", "wbraid", "gbraid", "vero_id", "wickedid"
    };

    private static readonly HashSet<string> SignedUrlParams = new(StringComparer.Ordinal)
    {
        "signature", "sig", "x-amz-signature", "x-goog-signature", "x-oss-signature", "x-cos-signature"
    };

    public static string StripTrackingParams(string url)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(url) || !url.Contains('?')) return url;
            if (!Uri.TryCreate(url, UriKind.Absolute, out var u)) return url;
            if (u.Scheme is not ("http" or "https")) return url;

            var query = u.Query.TrimStart('?');
            if (query.Length == 0) return url;

            List<string> kept = new();
            bool changed = false;
            foreach (var pair in query.Split('&'))
            {
                var key = pair;
                int eq = pair.IndexOf('=');
                if (eq >= 0) key = pair[..eq];
                key = Uri.UnescapeDataString(key).Trim().ToLowerInvariant();
                if (SignedUrlParams.Contains(key)) return url;
                if (key.StartsWith("utm_", StringComparison.Ordinal) || TrackParams.Contains(key)) changed = true;
                else kept.Add(pair);
            }
            if (!changed) return url;

            var baseUrl = u.GetLeftPart(UriPartial.Path);
            return kept.Count > 0
                ? baseUrl + "?" + string.Join("&", kept) + u.Fragment
                : baseUrl + u.Fragment;
        }
        catch { return url; }
    }

    public void Record(BlockCategory category, string host, string reason, string? url = null)
    {
        switch (category)
        {
            case BlockCategory.Ads: Interlocked.Increment(ref _adsCount); break;
            case BlockCategory.Trackers: Interlocked.Increment(ref _trackersCount); break;
            case BlockCategory.Threats: Interlocked.Increment(ref _threatsCount); break;
        }

        lock (_recentLock)
        {
            _recent.Add(new BlockedEntry(DateTime.Now, host, category, reason, url ?? host));
            if (_recent.Count > 250) _recent.RemoveRange(0, _recent.Count - 250);
        }

        QueueStatsChanged();
    }

    /// <summary>Counts one third-party cookie interaction that was stopped (stripped or deleted).</summary>
    public void RecordCookieBlock(string host)
    {
        Interlocked.Increment(ref _cookiesCount);
        QueueStatsChanged();
    }

    private async void QueueStatsChanged()
    {
        if (Interlocked.Exchange(ref _statsPending, 1) != 0) return;
        // Decisions and counters remain immediate. Batch the UI refresh
        // so a burst doesn't repeatedly rebuild the Security Center list.
        await Task.Delay(125).ConfigureAwait(false);
        Interlocked.Exchange(ref _statsPending, 0);
        try { StatsChanged?.Invoke(); } catch { /* UI listeners must not break blocking */ }
    }

    /// <summary>Manually nudges listeners (e.g. after a protection toggle changed elsewhere).</summary>
    public void RaiseChanged() => StatsChanged?.Invoke();

    public IReadOnlyList<BlockedEntry> RecentSnapshot
    {
        get { lock (_recentLock) return _recent.ToList(); }
    }

    public void Reset()
    {
        _adsCount = 0; _trackersCount = 0; _threatsCount = 0; _cookiesCount = 0;
        lock (_recentLock) _recent.Clear();
        StatsChanged?.Invoke();
    }

    // ---- Site banning --------------------------------------------------------
    // A site that served a VirusTotal-flagged download gets blocked for good.

    /// <summary>
    /// Blocks a host immediately (in-memory threat set) and appends it to
    /// %APPDATA%\Oak Browser\blocklists\threats-virustotal.txt, so the ban survives
    /// restarts — that filename loads into the threats category like any
    /// other user list.
    /// </summary>
    public void BanSite(string? host)
    {
        string h = NormalizeHost(host ?? "");
        if (h.Length < 4 || !h.Contains('.')) return;
        _downloadThreats[h] = 1;

        try
        {
            Directory.CreateDirectory(UserListDirectory);
            string file = Path.Combine(UserListDirectory, "threats-virustotal.txt");
            bool alreadyListed = File.Exists(file) && File.ReadLines(file)
                .Any(l => l.Trim().Equals(h, StringComparison.OrdinalIgnoreCase));
            if (!alreadyListed) File.AppendAllText(file, h + Environment.NewLine);
        }
        catch { /* persistence is best-effort — the in-memory block is already active */ }
    }

    // ---- Matching ---------------------------------------------------------

    private static string NormalizeHost(string host) => PublicSuffixRules.CanonicalHost(host);

    /// <summary>Exact match, or any parent-domain match ("a.evil.com" matches "evil.com").</summary>
    private static bool Matches(ConcurrentDictionary<string, byte> set, string host)
    {
        if (host.Length == 0) return false;
        var lookup = set.GetAlternateLookup<ReadOnlySpan<char>>();
        if (lookup.ContainsKey(host.AsSpan())) return true;
        int i = host.IndexOf('.');
        while (i > 0 && i < host.Length - 1)
        {
            var parent = host.AsSpan(i + 1);
            if (parent.Contains('.') && lookup.ContainsKey(parent)) return true;
            i = host.IndexOf('.', i + 1);
        }
        return false;
    }

    /// <summary>Gets the site boundary using the bundled Public Suffix List.</summary>
    public static string RegistrableDomain(string host) => PublicSuffixRules.BuiltIn.Value.SiteForHost(host);

    /// <summary>True when two hosts belong to the same site (same registrable domain).</summary>
    public static bool SameParty(string hostA, string hostB)
    {
        // Unknown/empty → assume first-party; never punish a request we can't judge.
        if (string.IsNullOrEmpty(hostA) || string.IsNullOrEmpty(hostB)) return true;
        if (hostA.Equals(hostB, StringComparison.OrdinalIgnoreCase)) return true;
        return RegistrableDomain(hostA) == RegistrableDomain(hostB);
    }

    // ---- List loading -----------------------------------------------------

    private void LoadBuiltInLists()
    {
        var asm = typeof(SecurityEngine).Assembly;
        AddFromStream(_ads, GetResource(asm, "OakBB.assets.blocklists.ads.txt"));
        AddFromStream(_trackers, GetResource(asm, "OakBB.assets.blocklists.trackers.txt"));
        AddFromStream(_threats, GetResource(asm, "OakBB.assets.blocklists.threats.txt"));
    }

    private static Stream? GetResource(Assembly asm, string name) =>
        asm.GetManifestResourceStream(name);

    /// <summary>
    /// Loads user lists from %APPDATA%\Oak Browser\blocklists\*.txt.
    /// Filename decides the category: contains "track" => trackers,
    /// "threat"/"malware"/"phish" (or a legacy "vpn"/"proxy" list) => threats, otherwise ads.
    /// </summary>
    public void LoadUserLists() => LoadUserLists(UserListDirectory);

    private void LoadUserLists(string directory)
    {
        var lists = new UserLists();
        if (Directory.Exists(directory))
        {
            foreach (var file in Directory.EnumerateFiles(directory, "*.txt"))
            {
                var name = Path.GetFileName(file).ToLowerInvariant();
                var set = name.Contains("track") ? lists.Trackers :
                    name.Contains("threat") || name.Contains("malware") || name.Contains("phish") ||
                    name.Contains("vpn") || name.Contains("proxy") ? lists.Threats : lists.Ads;
                try { AddFromFile(set, file); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            }
        }
        _userLists = lists;
    }

    private static void AddFromFile(ConcurrentDictionary<string, byte> set, string path)
    {
        foreach (var line in File.ReadLines(path))
            AddDomain(set, line);
    }

    private static void AddFromStream(ConcurrentDictionary<string, byte> set, Stream? stream)
    {
        if (stream is null) return;
        using var reader = new StreamReader(stream);
        string? line;
        while ((line = reader.ReadLine()) is not null)
            AddDomain(set, line);
    }

    private static void AddDomain(ConcurrentDictionary<string, byte> set, string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return;
        var line = raw.Trim();
        if (line.StartsWith("#") || line.StartsWith(";")) return;
        int comment = line.IndexOf('#');
        if (comment >= 0) line = line[..comment].TrimEnd();
        int whitespace = line.IndexOfAny([' ', '\t']);
        if (whitespace >= 0)
        {
            if (System.Net.IPAddress.TryParse(line[..whitespace], out _))
                foreach (string alias in line[whitespace..].Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries))
                    AddDomain(set, alias);
            return;
        }

        // Accept plain domains, or full URLs (we keep just the host).
        if (line.Contains("://") && Uri.TryCreate(line, UriKind.Absolute, out var u))
            line = u.Host;
        else
        {
            int slash = line.IndexOfAny(['/', '?']);
            if (slash > 0) line = line[..slash];
        }

        var host = NormalizeHost(line);
        if (host.Length < 4 || !host.Contains('.') || Uri.CheckHostName(host) == UriHostNameType.Unknown) return;
        set[host] = 1;
    }
}
