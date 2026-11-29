using System.Text.RegularExpressions;

namespace Kept.Api.Sources.GitHub;

/// <summary>GitHub Markdown as Kept needs it: who is @mentioned, and one short plain line (never the whole body).</summary>
public static partial class GitHubText
{
    public const int MaxSnippet = 280;

    // A login: letters, digits and single hyphens, up to 39 characters, not inside an email address or a word.
    [GeneratedRegex(@"(?<![\w@./`-])@([A-Za-z0-9](?:[A-Za-z0-9]|-(?=[A-Za-z0-9])){0,38})(?![\w-]|/[\w])", RegexOptions.CultureInvariant, 1000)]
    private static partial Regex MentionPattern();

    [GeneratedRegex(@"```.*?```", RegexOptions.Singleline | RegexOptions.CultureInvariant, 1000)]
    private static partial Regex Fenced();

    [GeneratedRegex(@"`[^`\n]*`", RegexOptions.CultureInvariant, 1000)]
    private static partial Regex InlineCode();

    [GeneratedRegex(@"<!--.*?-->", RegexOptions.Singleline | RegexOptions.CultureInvariant, 1000)]
    private static partial Regex HtmlComment();

    [GeneratedRegex(@"^\s*>.*$", RegexOptions.Multiline | RegexOptions.CultureInvariant, 1000)]
    private static partial Regex Quote();

    [GeneratedRegex(@"!?\[([^\]]*)\]\([^)]*\)", RegexOptions.CultureInvariant, 1000)]
    private static partial Regex Link();

    [GeneratedRegex(@"[*_~#]+|<[^>]+>", RegexOptions.CultureInvariant, 1000)]
    private static partial Regex Markup();

    [GeneratedRegex(@"\s+", RegexOptions.CultureInvariant, 1000)]
    private static partial Regex Spaces();

    /// <summary>Text without code, quotes and comments: a login in a code block or a quoted reply is not a mention.</summary>
    private static string Prose(string? markdown)
    {
        if (string.IsNullOrEmpty(markdown)) return "";
        var t = markdown.Length > 20_000 ? markdown[..20_000] : markdown;
        t = Fenced().Replace(t, " ");
        t = HtmlComment().Replace(t, " ");
        t = Quote().Replace(t, " ");
        return InlineCode().Replace(t, " ");
    }

    /// <summary>The logins @mentioned, lower case, distinct, at most 50.</summary>
    public static IReadOnlyList<string> Mentions(string? markdown) =>
        [.. MentionPattern().Matches(Prose(markdown)).Select(m => m.Groups[1].Value.ToLowerInvariant()).Distinct().Take(50)];

    public static bool MentionsLogin(string? markdown, string login) => Mentions(markdown).Contains(login.ToLowerInvariant());

    /// <summary>One line of at most 280 characters: links become their text, markup goes, whitespace collapses.</summary>
    public static string? Snippet(string? markdown)
    {
        var t = Prose(markdown);
        t = Link().Replace(t, "$1");
        t = Markup().Replace(t, " ");
        t = Spaces().Replace(t, " ").Trim();
        return t.Length == 0 ? null : Clip(t, MaxSnippet);
    }

    /// <summary>
    /// The description as plain prose for the task panel: code, quotes and markup out, paragraphs kept, at most
    /// <paramref name="max"/> characters. Read live; never stored.
    /// </summary>
    public static string? Excerpt(string? markdown, int max)
    {
        if (string.IsNullOrEmpty(markdown)) return null;
        // Code blocks, comments and quoted replies go; inline code keeps its text ("adds `partner`" reads "adds partner").
        var t = markdown.Length > 20_000 ? markdown[..20_000] : markdown;
        t = Fenced().Replace(t, " ");
        t = HtmlComment().Replace(t, " ");
        t = Quote().Replace(t, " ");
        t = t.Replace("`", "", StringComparison.Ordinal);
        t = Link().Replace(t, "$1");
        t = Markup().Replace(t, " ");
        var paragraphs = t.Replace("\r\n", "\n").Split("\n\n").Select(p => Spaces().Replace(p, " ").Trim()).Where(p => p.Length > 0);
        var joined = string.Join("\n\n", paragraphs);
        return joined.Length == 0 ? null : Clip(joined, max);
    }

    public static string Clip(string text, int max)
    {
        var t = text.Trim();
        return t.Length <= max ? t : t[..(max - 1)].TrimEnd() + "…";
    }
}
