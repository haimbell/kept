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

    /// <summary>The user ids a message mentions, for the Events API nudge.</summary>
    public static IEnumerable<string> MentionedUsers(string? text) =>
        text is null ? [] : Token().Matches(text).Select(m => m.Groups[1].Value).Where(v => v.StartsWith('@')).Select(v => v[1..].Split('|')[0]);
}
