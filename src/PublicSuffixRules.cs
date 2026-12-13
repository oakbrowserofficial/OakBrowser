using System.Collections.Concurrent;
using System.Globalization;
using System.Net;

namespace OakBB;

internal sealed class PublicSuffixRules
{
    internal static readonly Lazy<PublicSuffixRules> BuiltIn = new(() => new PublicSuffixRules());
    private readonly HashSet<string> _exact = new(StringComparer.Ordinal);
    private readonly HashSet<string> _wildcards = new(StringComparer.Ordinal);
    private readonly HashSet<string> _exceptions = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, string> _sites = new(StringComparer.OrdinalIgnoreCase);

    private PublicSuffixRules()
    {
        using var stream = typeof(PublicSuffixRules).Assembly
            .GetManifestResourceStream("OakBB.assets.blocklists.public_suffix_list.dat")
            ?? throw new InvalidOperationException("The built-in Public Suffix List is missing.");
        using var reader = new StreamReader(stream);
        while (reader.ReadLine() is { } row)
        {
            string rule = row.Trim();
            if (rule.Length == 0 || rule.StartsWith("//", StringComparison.Ordinal)) continue;
            if (rule[0] == '!') _exceptions.Add(CanonicalHost(rule[1..]));
            else if (rule.StartsWith("*.", StringComparison.Ordinal)) _wildcards.Add(CanonicalHost(rule[2..]));
            else _exact.Add(CanonicalHost(rule));
        }
    }

    internal static string CanonicalHost(string host)
    {
        string name = host.Trim().TrimEnd('.').ToLowerInvariant();
        if (IPAddress.TryParse(name, out var ip)) return ip.ToString();
        if (name.Any(c => c > 127))
        {
            try { return new IdnMapping().GetAscii(name).ToLowerInvariant(); }
            catch (ArgumentException) { }
        }
        return name;
    }

    internal string SiteForHost(string host)
    {
        if (_sites.TryGetValue(host, out string? cached)) return cached;
        string site = RegistrableDomain(CanonicalHost(host));
        if (_sites.Count < 4096) _sites.TryAdd(host, site);
        return site;
    }

    private string RegistrableDomain(string host)
    {
        if (!host.Contains('.') || IPAddress.TryParse(host, out _)) return host;
        var labels = host.Split('.');
        int suffixStart = labels.Length - 1; // implicit wildcard when no explicit rule matches
        for (int i = 0; i < labels.Length; i++)
        {
            string suffix = string.Join('.', labels, i, labels.Length - i);
            if (_exceptions.Contains(suffix)) return suffix;
            if (_exact.Contains(suffix)) suffixStart = Math.Min(i, suffixStart);
            if (i > 0 && _wildcards.Contains(suffix)) suffixStart = Math.Min(i - 1, suffixStart);
        }

        int start = Math.Max(0, suffixStart - 1);
        return string.Join('.', labels, start, labels.Length - start);
    }
}
