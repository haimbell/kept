using System.Text;
using System.Text.RegularExpressions;

namespace Kept.Api.Search;

/// <summary>Language detection, Hebrew prefix variants and the prefix tsquery, for the <c>simple</c> full-text configuration.</summary>
public static partial class SearchText
{
    // ו and, ה the, ב in, ל to, מ from, ש that, כ as: one-letter prefixes glued to the word.
    private const string HebrewPrefixes = "והבלמשכ";

    public static bool IsHebrew(char c) => c is >= 'א' and <= 'ת';

    public static string Language(string text) =>
        text.Any(IsHebrew) ? "he" : text.Any(c => c is >= '؀' and <= 'ۿ') ? "ar" : "en";

    public static IEnumerable<string> Words(string text) => Word().Matches(text).Select(m => m.Value);

    /// <summary>"הדוח" also as "דוח", "והדוח" also as "הדוח" and "דוח".</summary>
    public static IEnumerable<string> HebrewStems(string word)
    {
        var w = word;
        for (var i = 0; i < 2 && w.Length > 3 && IsHebrew(w[0]) && HebrewPrefixes.Contains(w[0]); i++)
        {
            w = w[1..];
            yield return w;
        }
    }

    /// <summary>The extra index terms for a text: its Hebrew words without their prefixes.</summary>
    public static string Terms(string text) =>
        string.Join(' ', Words(text).SelectMany(HebrewStems).Distinct(StringComparer.Ordinal));

    /// <summary>
    /// "audit pack" becomes "audit:* &amp; pack:*" (every word, as a prefix); a Hebrew word also matches without its prefix.
    /// Only letters and digits reach the query, so user input can't inject tsquery syntax. Null when nothing is searchable.
    /// </summary>
    public static string? TsQuery(string query)
    {
        var parts = new List<string>();
        foreach (var word in Words(query).Take(12))
        {
            var forms = new[] { word }.Concat(HebrewStems(word)).Select(f => f.ToLowerInvariant() + ":*").Distinct().ToList();
            parts.Add(forms.Count == 1 ? forms[0] : "(" + string.Join(" | ", forms) + ")");
        }

        return parts.Count == 0 ? null : string.Join(" & ", parts);
    }

    public static string Clip(string? text, int max)
    {
        if (string.IsNullOrEmpty(text))
        {
            return "";
        }

        var t = text.Trim();
        return t.Length <= max ? t : t[..max];
    }

    public static string Join(params string?[] parts)
    {
        var sb = new StringBuilder();
        foreach (var p in parts)
        {
            if (!string.IsNullOrWhiteSpace(p))
            {
                if (sb.Length > 0)
                {
                    sb.Append(' ');
                }

                sb.Append(p.Trim());
            }
        }

        return sb.ToString();
    }

    [GeneratedRegex(@"[\p{L}\p{N}]+")]
    private static partial Regex Word();
}
