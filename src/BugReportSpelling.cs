using System.Globalization;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;
using System.Text.RegularExpressions;

namespace OakBB;

internal sealed class BugReportSpelling
{
    private static readonly Guid FactoryId = new("7AB36653-1796-484B-BDFA-E74F1DB7C1DC");
    private static readonly Regex Chunks = new(@"[^\s]+", RegexOptions.Compiled);
    private static readonly Regex Word = new(@"\A\p{L}[\p{L}\p{M}]*(?:['’-]\p{L}[\p{L}\p{M}]*)*\z", RegexOptions.Compiled);
    private readonly ISpellChecker _checker;

    public BugReportSpelling()
    {
        var type = Type.GetTypeFromCLSID(FactoryId, throwOnError: true)!;
        var factory = (ISpellCheckerFactory)Activator.CreateInstance(type)!;
        try
        {
            string language = CultureInfo.CurrentUICulture.Name;
            if (!language.StartsWith("en-", StringComparison.OrdinalIgnoreCase) || !factory.IsSupported(language))
                language = "en-US";
            _checker = factory.CreateSpellChecker(language);
        }
        finally
        {
            Marshal.ReleaseComObject(factory);
        }
    }

    public (string Text, int Words, int Corrections) Analyze(string text)
    {
        int words = 0;
        int corrections = 0;
        var checkedWords = new Dictionary<string, string?>(StringComparer.Ordinal);
        string corrected = Chunks.Replace(text, chunk =>
        {
            int start = 0;
            int end = chunk.Length;
            while (start < end && char.IsPunctuation(chunk.Value[start])) start++;
            while (end > start && char.IsPunctuation(chunk.Value[end - 1])) end--;
            string token = chunk.Value[start..end];
            if (token.Length is 0 or > 64 || !Word.IsMatch(token)) return chunk.Value;

            if (!checkedWords.TryGetValue(token, out string? replacement))
            {
                replacement = CheckWord(token);
                checkedWords.Add(token, replacement);
            }
            if (replacement is null) return chunk.Value;
            words++;
            if (replacement == token) return chunk.Value;
            corrections++;
            return chunk.Value[..start] + replacement + chunk.Value[end..];
        });
        return (corrected, words, corrections);
    }

    private string? CheckWord(string token)
    {
        string normalized = token.Normalize(NormalizationForm.FormC).Replace('’', '\'');
        string lower = normalized.ToLowerInvariant();
        if (lower.Length == 1)
            return lower switch { "a" => token, "i" => "I", _ => null };

        bool uppercase = normalized.All(c => !char.IsLetter(c) || char.IsUpper(c));
        string word = uppercase ? lower : normalized;
        var (action, replacement) = Check(word);
        if (action == CorrectiveAction.None) return token;
        if (uppercase) return null;

        if (action == CorrectiveAction.Suggestions)
        {
            var suggestions = _checker.Suggest(word);
            try
            {
                var first = new string[1];
                if (suggestions.Next(1, first, IntPtr.Zero) == 0) replacement = first[0];
            }
            finally
            {
                Marshal.ReleaseComObject(suggestions);
            }

            if (replacement is null || !IsLikelyTypo(lower, replacement.ToLowerInvariant())) return null;
        }

        if (replacement is null || !Word.IsMatch(replacement) ||
            Check(replacement).Action != CorrectiveAction.None) return null;
        if (char.IsUpper(token[0])) replacement = char.ToUpperInvariant(replacement[0]) + replacement[1..];
        return token.Contains('’') ? replacement.Replace('\'', '’') : replacement;
    }

    private (CorrectiveAction Action, string? Replacement) Check(string word)
    {
        var errors = _checker.Check(word);
        try
        {
            int result = errors.Next(out var error);
            Marshal.ThrowExceptionForHR(result);
            if (result == 1 || error is null) return (CorrectiveAction.None, null);
            try
            {
                var action = error.GetCorrectiveAction();
                return (action, action == CorrectiveAction.Replace ? error.GetReplacement() : null);
            }
            finally
            {
                Marshal.ReleaseComObject(error);
            }
        }
        finally
        {
            Marshal.ReleaseComObject(errors);
        }
    }

    private static bool IsLikelyTypo(string word, string suggestion)
    {
        if (word == suggestion || Math.Abs(word.Length - suggestion.Length) > 1) return false;

        int difference = 0;
        while (difference < Math.Min(word.Length, suggestion.Length) &&
            word[difference] == suggestion[difference]) difference++;

        if (word.Length == suggestion.Length)
        {
            if (difference + 1 < word.Length &&
                word[difference] == suggestion[difference + 1] &&
                word[difference + 1] == suggestion[difference])
                return word.AsSpan(difference + 2).SequenceEqual(suggestion.AsSpan(difference + 2));

            return word.Length >= 4 &&
                word.AsSpan(difference + 1).SequenceEqual(suggestion.AsSpan(difference + 1));
        }

        string shorter = word.Length < suggestion.Length ? word : suggestion;
        string longer = word.Length > suggestion.Length ? word : suggestion;
        return shorter.Length >= 4 &&
            shorter.AsSpan(difference).SequenceEqual(longer.AsSpan(difference + 1));
    }

    private enum CorrectiveAction { None, Suggestions, Replace, Delete }

    [ComImport, Guid("8E018A9D-2415-4677-BF08-794EA61F94BB"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ISpellCheckerFactory
    {
        IEnumString GetSupportedLanguages();
        [return: MarshalAs(UnmanagedType.Bool)]
        bool IsSupported([MarshalAs(UnmanagedType.LPWStr)] string language);
        ISpellChecker CreateSpellChecker([MarshalAs(UnmanagedType.LPWStr)] string language);
    }

    [ComImport, Guid("B6FD0B71-E2BC-4653-8D05-F197E412770B"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ISpellChecker
    {
        [return: MarshalAs(UnmanagedType.LPWStr)]
        string GetLanguage();
        IEnumSpellingError Check([MarshalAs(UnmanagedType.LPWStr)] string text);
        IEnumString Suggest([MarshalAs(UnmanagedType.LPWStr)] string word);
    }

    [ComImport, Guid("803E3BD4-2828-4410-8290-418D1D73C762"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IEnumSpellingError
    {
        [PreserveSig]
        int Next(out ISpellingError? error);
    }

    [ComImport, Guid("B7C82D61-FBE8-4B47-9B27-6C0D2E0DE0A3"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ISpellingError
    {
        uint GetStartIndex();
        uint GetLength();
        CorrectiveAction GetCorrectiveAction();
        [return: MarshalAs(UnmanagedType.LPWStr)]
        string GetReplacement();
    }
}
