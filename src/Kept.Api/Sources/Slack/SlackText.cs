using System.Net;
using System.Text.RegularExpressions;

namespace Kept.Api.Sources.Slack;

/// <summary>
/// Slack's message markup to a short plain snippet: "&lt;@U1&gt;" → "@maya", "&lt;#C1|sales&gt;" → "#sales",
/// "&lt;https://x|label&gt;" → "label", with the links kept apart for same-link dedup. Only an excerpt is kept.
/// </summary>
public static partial class SlackText
{
    public const int SnippetLength = 200;

    [GeneratedRegex("<([^<>]+)>")]
    private static partial Regex Token();

    [GeneratedRegex("\\s+")]
    private static partial Regex Spaces();

    /// <summary>The plain text and the links, with user ids named by <paramref name="names"/> (unknown: "@someone").</summary>
    public static (string Text, IReadOnlyList<string> Links) Render(string? text, Func<string, string?> names)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return ("", []);
        }

        var links = new List<string>();
        var plain = Token().Replace(text, m =>
        {
            var inner = m.Groups[1].Value;
            var bar = inner.IndexOf('|');
            var target = bar < 0 ? inner : inner[..bar];
            var label = bar < 0 ? null : inner[(bar + 1)..];
            if (target.StartsWith('@'))
            {
                return "@" + (label ?? names(target[1..]) ?? "someone");
            }

            if (target.StartsWith('#'))
            {
                return "#" + (label ?? "channel");
            }

            if (target.StartsWith("!subteam^", StringComparison.Ordinal))
            {
                return label is { Length: > 0 } l ? (l.StartsWith('@') ? l : "@" + l) : "@group";
            }

            if (target.StartsWith('!'))
            {
                return "@" + (label ?? target[1..]);
            }

            if (Uri.TryCreate(target, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https")
            {
                links.Add(uri.ToString());
                return label ?? target;
            }

            return label ?? target;
        });
        plain = Spaces().Replace(WebUtility.HtmlDecode(plain), " ").Trim();
        return (plain, links.Distinct().Take(20).ToList());
    }

    public static string Clip(string text, int max = SnippetLength) =>
        text.Length <= max ? text : text[..(max - 1)].TrimEnd() + "…";

    /// <summary>Whether the raw text mentions the person or one of their groups (not @here/@channel).</summary>
    public static bool Mentions(string? text, string userId, IReadOnlyCollection<string> groupIds) =>
        text is not null
        && (text.Contains($"<@{userId}>", StringComparison.Ordinal) || text.Contains($"<@{userId}|", StringComparison.Ordinal)
            || groupIds.Any(g => text.Contains($"<!subteam^{g}>", StringComparison.Ordinal) || text.Contains($"<!subteam^{g}|", StringComparison.Ordinal)));

    /// <summary>
    /// Whether a message only acknowledges: "yes", "ok thanks!", "סבבה, תודה", ":+1:", 👍. A question mark, or any word
    /// beyond these, makes it a message to read. Kept judges it without the AI, so it costs nothing.
    /// </summary>
    public static bool IsAcknowledgement(string? text)
    {
        if (string.IsNullOrWhiteSpace(text) || text.Contains('?') || text.Length > 80)
        {
            return false;
        }

        var rest = Token().Replace(text, " ");
        rest = Shortcode().Replace(rest, " ");
        rest = Acks().Replace(WebUtility.HtmlDecode(rest).ToLowerInvariant(), " ");
        return rest.All(c => !char.IsLetterOrDigit(c));
    }

    [GeneratedRegex(":[a-z0-9_+'-]+:")]
    private static partial Regex Shortcode();

    // Longer phrases first, so "thank you" goes before "thank".
    [GeneratedRegex(@"(?<!\w)(thank you so much|thank you|thanks a lot|thanks|thx|tnx|ty|sounds good|sounds great|got it|will do|no problem|no worries|np|all good|" +
                    @"of course|okay|ok|k|kk|yes|yep|yeah|yup|ya|sure|great|cool|perfect|nice|awesome|noted|done|alright|right|" +
                    @"תודה רבה|תודה|תודות|כן|אוקיי|אוקי|אוק|בסדר|סבבה|מעולה|אחלה|יופי|מגניב|קיבלתי|הבנתי|סגור|אין בעיה|נהדר|מצוין|בטח|ברור)(?!\w)")]
    private static partial Regex Acks();

    /// <summary>The user ids a message mentions, for the Events API nudge.</summary>
    public static IEnumerable<string> MentionedUsers(string? text) =>
        text is null ? [] : Token().Matches(text).Select(m => m.Groups[1].Value).Where(v => v.StartsWith('@')).Select(v => v[1..].Split('|')[0]);
}
