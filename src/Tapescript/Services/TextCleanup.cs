using System.Text.RegularExpressions;

namespace Tapescript.Services;

public record Correction(string From, string To);

public static class TextCleanup
{
    private static readonly Regex Fillers = new(
        @",?\s*(?<![\w'-])(?:u+h+m*|u+m+|e+r+m+|e+r+|a+h+|h+m+|m+h*m+)(?![\w'-])\s*(?<p>[,.!?])?",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex Repeats = new(@"\b(\w+)(?:[,]?\s+\1\b)+", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex Spaces = new(@"\s{2,}", RegexOptions.Compiled);
    private static readonly Regex SpaceBeforePunct = new(@"\s+([,.!?;:])", RegexOptions.Compiled);

    /// <summary>Replaces each "heard as" phrase with the right spelling (whole words, any case).</summary>
    public static string ApplyCorrections(string text, IEnumerable<Correction> corrections)
    {
        foreach (var c in corrections)
        {
            if (string.IsNullOrWhiteSpace(c.From)) continue;
            var pattern = @"(?<![\w])" + Regex.Escape(c.From.Trim()) + @"(?![\w])";
            text = Regex.Replace(text, pattern, c.To.Replace("$", "$$"), RegexOptions.IgnoreCase);
        }
        return text;
    }

    /// <summary>Drops um/uh/er/ah/hmm and stutters like "the the".</summary>
    public static string RemoveFillers(string text)
    {
        // Keep sentence-ending punctuation that followed a filler ("right, um." -> "right.")
        var t = Fillers.Replace(text, m => m.Groups["p"].Value is "." or "!" or "?" ? m.Groups["p"].Value + " " : " ");
        t = Repeats.Replace(t, "$1");
        t = SpaceBeforePunct.Replace(Spaces.Replace(t, " "), "$1").Trim();
        t = t.TrimStart(',', '.', '!', '?', ' ');
        if (t.Length > 0 && char.IsLower(t[0]) && char.IsUpper(text.TrimStart()[0]))
            t = char.ToUpper(t[0]) + t[1..];
        return t;
    }

    public static string Apply(string text, IEnumerable<Correction> corrections, bool removeFillers)
    {
        if (removeFillers) text = RemoveFillers(text);
        return ApplyCorrections(text, corrections);
    }
}
