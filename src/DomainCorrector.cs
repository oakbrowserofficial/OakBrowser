namespace OakBB;

/// <summary>
/// Omnibox auto-correct: fixes misspelled web addresses and navigates straight
/// to the intended site — "gogle.com" → google.com, "google.con" → google.com,
/// "amazin" → amazon.com. Hosts are fuzzy-matched against a curated list of
/// popular destinations using the Damerau–Levenshtein distance, so one or two
/// typos land on the right site instead of a dead "server not found" page.
/// Correctly spelled inputs are never rewritten (words stay searches).
/// </summary>
public static class DomainCorrector
{
    // Popular destinations, roughly most-used first (rank breaks distance ties).
    private static readonly string[] Popular =
    {
        "google.com","youtube.com","facebook.com","amazon.com","wikipedia.org","twitter.com","x.com",
        "instagram.com","reddit.com","netflix.com","tiktok.com","linkedin.com","pinterest.com",
        "yahoo.com","bing.com","duckduckgo.com","chatgpt.com","openai.com","claude.ai","anthropic.com",
        "gemini.google.com","gmail.com","outlook.com","live.com","office.com","microsoft.com","apple.com",
        "icloud.com","spotify.com","twitch.tv","discord.com","whatsapp.com","telegram.org","snapchat.com",
        "threads.net","bsky.app","ebay.com","paypal.com","venmo.com","cash.app","chase.com",
        "bankofamerica.com","wellsfargo.com","capitalone.com","citi.com","amex.com","robinhood.com",
        "coinbase.com","turbotax.intuit.com","intuit.com","hrblock.com",
        "github.com","gitlab.com","stackoverflow.com","bitbucket.org",
        "hulu.com","max.com","disneyplus.com","primevideo.com","paramountplus.com","peacocktv.com",
        "crunchyroll.com","soundcloud.com","pandora.com","audible.com","music.youtube.com",
        "zoom.us","slack.com","teams.microsoft.com","dropbox.com","box.com","drive.google.com",
        "docs.google.com","maps.google.com","translate.google.com","photos.google.com",
        "roblox.com","steampowered.com","epicgames.com","minecraft.net","battle.net","ea.com","chess.com",
        "lichess.org","imdb.com","rottentomatoes.com","goodreads.com","letterboxd.com",
        "cnn.com","bbc.com","bbc.co.uk","nytimes.com","washingtonpost.com","theguardian.com","wsj.com",
        "reuters.com","apnews.com","bloomberg.com","espn.com","nfl.com","nba.com","mlb.com","formula1.com",
        "weather.com","accuweather.com",
        "walmart.com","target.com","costco.com","bestbuy.com","homedepot.com","lowes.com","ikea.com",
        "etsy.com","aliexpress.com","temu.com","shein.com","wayfair.com",
        "booking.com","expedia.com","airbnb.com","hotels.com","tripadvisor.com","kayak.com","priceline.com",
        "doordash.com","ubereats.com","grubhub.com","instacart.com","starbucks.com","mcdonalds.com",
        "chipotle.com","dominos.com","pizzahut.com",
        "zillow.com","realtor.com","redfin.com","apartments.com","craigslist.org",
        "indeed.com","glassdoor.com","ziprecruiter.com","upwork.com","fiverr.com",
        "quora.com","medium.com","substack.com","wordpress.com","wix.com","squarespace.com","tumblr.com",
        "duolingo.com","khanacademy.org","coursera.org","udemy.com","quizlet.com","w3schools.com",
        "irs.gov","ssa.gov","usa.gov","usps.com","ups.com","fedex.com","dhl.com",
        "proton.me","protonmail.com","aol.com","yandex.com","baidu.com","naver.com","vk.com",
        "xfinity.com","verizon.com","att.com","tmobile.com",
        "canva.com","figma.com","notion.so","adobe.com","salesforce.com","hubspot.com","mailchimp.com",
        "calendly.com","docusign.com","speedtest.net","fast.com","webmd.com","mayoclinic.org",
        "imgur.com","archive.org","vimeo.com","dailymotion.com","rumble.com","archiveofourown.org"
    };

    // TLD typos that are never real top-level domains ("google.con" → ".com").
    private static readonly Dictionary<string, string> TldFix = new(StringComparer.Ordinal)
    {
        ["con"] = "com", ["cmo"] = "com", ["cpm"] = "com", ["xom"] = "com", ["coom"] = "com", ["comm"] = "com",
        ["prg"] = "org", ["orgs"] = "org", ["ogr"] = "org",
        ["nte"] = "net", ["ner"] = "net",
        ["govt"] = "gov", ["gob"] = "gov",
        ["edus"] = "edu", ["edi"] = "edu"
    };

    // "google" → google.com, "drive" → drive.google.com … for single-word typos.
    private static readonly Dictionary<string, string> LabelMap = BuildLabelMap();

    private static readonly HashSet<string> PopularSet = new(Popular, StringComparer.OrdinalIgnoreCase);

    // Scheme typos: "htps://site.com", "http//site.com", "htp:/site.com" …
    // (Requires a colon and/or slashes, so plain words like "hotmail.com" never match.)
    private static readonly System.Text.RegularExpressions.Regex SchemeTypos =
        new(@"^h?t?t?p?s?:?/{1,3}", System.Text.RegularExpressions.RegexOptions.IgnoreCase);

    private static Dictionary<string, string> BuildLabelMap()
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var site in Popular)
        {
            string label = site.Split('.')[0];
            if (!map.ContainsKey(label)) map[label] = site;
        }
        return map;
    }

    /// <summary>
    /// Corrects an omnibox entry. Returns the full https:// target to navigate to,
    /// or null when the input is fine as-is (search or already-correct address).
    /// </summary>
    public static string? TryCorrect(string input)
    {
        string t = input.Trim();
        if (t.Length == 0 || t.Contains(' ')) return null;

        // Proper schemes are handled by the normal URL path — only repair typo'd ones.
        if (t.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
            t.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) return null;

        string stripped = SchemeTypos.Replace(t, "").Trim();
        bool schemeFixed = stripped.Length > 0 && !stripped.Equals(t, StringComparison.Ordinal);
        t = stripped;
        if (t.Length == 0) return null;

        int cut = t.IndexOfAny(['/', '?']);
        string host = cut >= 0 ? t[..cut] : t;
        string rest = cut >= 0 ? t[cut..] : "";

        if (host.Equals("oakbb.home", StringComparison.OrdinalIgnoreCase)) return null;
        if (Uri.CheckHostName(host) is UriHostNameType.Unknown or UriHostNameType.IPv4 or UriHostNameType.IPv6)
            return null;

        string? corrected;
        if (host.Contains('.'))
        {
            corrected = CorrectHost(host) ?? host;   // null = host already fine
        }
        else
        {
            corrected = CorrectWord(host);
            if (corrected is null) return null;      // word searches stay searches
            rest = "";                               // single word — nothing to carry over
        }

        string result = "https://" + corrected + rest;
        if (schemeFixed) return result;              // the scheme repair alone is a fix
        return result.Equals("https://" + t, StringComparison.OrdinalIgnoreCase) ? null : result;
    }

    /// <summary>Corrects a dotted host ("gogle.com" → "google.com"); null when no confident fix.</summary>
    public static string? CorrectHost(string host)
    {
        string bare = host.Trim().TrimEnd('.').ToLowerInvariant();
        if (bare.StartsWith("www.")) bare = bare[4..];
        if (bare.Length < 4) return null;                 // too short to guess safely
        if (PopularSet.Contains(bare)) return null;       // already correct

        string candidate = FixTld(bare);
        if (candidate != bare) return candidate;          // .con/.cmo/… are never real TLDs — always fix

        string? best = null;
        int bestDist = int.MaxValue;
        foreach (var site in Popular)                     // array order = popularity, breaks ties
        {
            int d = Distance(candidate, site);
            if (d < bestDist) { bestDist = d; best = site; }
        }

        int limit = candidate.Length >= 9 ? 2 : 1;
        return best is not null && bestDist >= 1 && bestDist <= limit ? best : null;
    }

    /// <summary>
    /// Corrects a single word ("gogle" → google.com). Only clear typos of
    /// popular sites are rewritten — correctly spelled words remain searches.
    /// </summary>
    public static string? CorrectWord(string word)
    {
        word = word.Trim().ToLowerInvariant();
        if (word.Length < 4) return null;
        if (LabelMap.ContainsKey(word)) return null;      // spelled right → let it be a search

        string? best = null;
        int bestDist = int.MaxValue;
        foreach (var (label, site) in LabelMap)
        {
            int d = Distance(word, label.ToLowerInvariant());
            if (d < bestDist) { bestDist = d; best = site; }
        }

        int limit = word.Length >= 9 ? 2 : 1;
        return best is not null && bestDist >= 1 && bestDist <= limit ? best : null;
    }

    private static string FixTld(string bare)
    {
        int dot = bare.LastIndexOf('.');
        if (dot <= 0 || dot == bare.Length - 1) return bare;
        return TldFix.TryGetValue(bare[(dot + 1)..], out var fix) ? bare[..dot] + "." + fix : bare;
    }

    /// <summary>Damerau–Levenshtein distance (edit distance incl. adjacent transpositions).</summary>
    private static int Distance(string a, string b)
    {
        int n = a.Length, m = b.Length;
        var d = new int[n + 1, m + 1];
        for (int i = 0; i <= n; i++) d[i, 0] = i;
        for (int j = 0; j <= m; j++) d[0, j] = j;

        for (int i = 1; i <= n; i++)
        {
            for (int j = 1; j <= m; j++)
            {
                int cost = a[i - 1] == b[j - 1] ? 0 : 1;
                int v = Math.Min(Math.Min(d[i - 1, j] + 1, d[i, j - 1] + 1), d[i - 1, j - 1] + cost);
                if (i > 1 && j > 1 && a[i - 1] == b[j - 2] && a[i - 2] == b[j - 1])
                    v = Math.Min(v, d[i - 2, j - 2] + 1);
                d[i, j] = v;
            }
        }
        return d[n, m];
    }
}
