using System.Net;
using System.Text.RegularExpressions;

namespace Kept.Api.Sources.Confluence;

/// <summary>
/// Confluence storage XML to the few words Kept keeps: plain text, who is mentioned, and a short snippet around the
/// person's mention. The body itself is read in memory for this and never stored. Pure.
/// </summary>
public static partial class ConfluenceText
{
    public const int SnippetLength = 240;

    [GeneratedRegex("""<ri:user\b[^>]*\bri:account-id\s*=\s*"([^"]+)"[^>]*/?>""", RegexOptions.IgnoreCase)]
    private static partial Regex UserTag();

    [GeneratedRegex("<ac:link\\b[^>]*>(.*?)</ac:link>", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex AcLink();

    [GeneratedRegex("<(br|/p|/li|/h[1-6]|/tr|/div|/ac:task)\\b[^>]*>", RegexOptions.IgnoreCase)]
    private static partial Regex Breaks();

    [GeneratedRegex("<ac:(task-id|task-status|task-uuid)\\b[^>]*>.*?</ac:\\1>", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex TaskMeta();

    [GeneratedRegex("<time\\b[^>]*datetime\\s*=\\s*\"([^\"]+)\"[^>]*/?>", RegexOptions.IgnoreCase)]
    private static partial Regex TimeTag();

    [GeneratedRegex("<[^>]+>")]
    private static partial Regex AnyTag();

    [GeneratedRegex("\\s+")]
    private static partial Regex Spaces();

    /// <summary>Account ids mentioned in the body (<c>&lt;ri:user ri:account-id="…"/&gt;</c>).</summary>
    public static IReadOnlySet<string> Mentions(string? storage) =>
        storage is null ? new HashSet<string>() : UserTag().Matches(storage).Select(m => m.Groups[1].Value).ToHashSet(StringComparer.Ordinal);

    public static bool Mentions(string? storage, string accountId) => Mentions(storage).Contains(accountId);

    /// <summary>Plain text; a mention becomes "@Name" (from <paramref name="nameOf"/>, else "@someone").</summary>
    public static string ToText(string? storage, Func<string, string?>? nameOf = null)
    {
        if (string.IsNullOrEmpty(storage)) return "";
        var s = TaskMeta().Replace(storage, " ");
        s = AcLink().Replace(s, m =>
        {
            var user = UserTag().Match(m.Value);
            if (!user.Success) return m.Groups[1].Value;
            var name = nameOf?.Invoke(user.Groups[1].Value);
            return " @" + (string.IsNullOrWhiteSpace(name) ? "someone" : name) + " ";
        });
        s = UserTag().Replace(s, m => " @" + (nameOf?.Invoke(m.Groups[1].Value) is { Length: > 0 } n ? n : "someone") + " ");
        s = TimeTag().Replace(s, m => " " + m.Groups[1].Value + " ");
        s = Breaks().Replace(s, " ");
        s = AnyTag().Replace(s, "");
        s = WebUtility.HtmlDecode(s);
        return Spaces().Replace(s, " ").Trim();
    }

    /// <summary>At most <see cref="SnippetLength"/> characters, centred on <paramref name="focus"/> when it appears.</summary>
    public static string? Snippet(string text, string? focus = null)
    {
        if (text.Length == 0) return null;
        if (text.Length <= SnippetLength) return text;
        var at = focus is { Length: > 0 } ? text.IndexOf(focus, StringComparison.OrdinalIgnoreCase) : -1;
        var start = at < 0 ? 0 : Math.Max(0, at - SnippetLength / 3);
        var end = Math.Min(text.Length, start + SnippetLength);
        start = Math.Max(0, end - SnippetLength);
        var cut = text[start..end].Trim();
        return (start > 0 ? "…" : "") + cut + (end < text.Length ? "…" : "");
    }

    public static string Clip(string text, int max) => text.Length <= max ? text : text[..(max - 1)].TrimEnd() + "…";
}
