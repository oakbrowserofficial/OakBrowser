using System.Drawing;

namespace OakBB;

/// <summary>
/// The search engines Oak Browser can use for the omnibox and the Start page.
/// DuckDuckGo stays the default — it's the privacy-safe choice; switching to
/// another engine asks for confirmation first (Settings or the omnibox picker).
/// </summary>
public static class SearchEngines
{
    public sealed record Engine(
        string Id, string Name, string Host, string Action, string QueryUrl,
        string FallbackHex, string Warning)
    {
        /// <summary>Brand color for the letter-avatar fallback when no logo is available.</summary>
        public Color Fallback => ColorTranslator.FromHtml(FallbackHex);
    }

    public static readonly Engine[] All =
    {
        new("duckduckgo", "DuckDuckGo", "duckduckgo.com",
            "https://duckduckgo.com/", "https://duckduckgo.com/?q=",
            "#DE5833", ""),
        new("google", "Google", "google.com",
            "https://www.google.com/search", "https://www.google.com/search?q=",
            "#4285F4",
            "Google logs your searches and ties them to your profile."),
        new("brave", "Brave", "search.brave.com",
            "https://search.brave.com/search", "https://search.brave.com/search?q=",
            "#FB542B",
            "Brave Search is fairly private, but DuckDuckGo is still the safer default."),
        new("bing", "Bing (Microsoft Edge)", "bing.com",
            "https://www.bing.com/search", "https://www.bing.com/search?q=",
            "#008373",
            "Bing logs searches to your Microsoft account and shows ads."),
    };

    /// <summary>The active engine — the saved choice when valid, DuckDuckGo otherwise.</summary>
    public static Engine Current =>
        All.FirstOrDefault(e => e.Id == AppSettings.State.SearchEngine) ?? All[0];

    /// <summary>Search URL for a query with the active engine (omnibox fallback).</summary>
    public static string SearchUrl(string query) => Current.QueryUrl + Uri.EscapeDataString(query);
}
