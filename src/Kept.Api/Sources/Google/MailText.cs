using System.Net;
using System.Text.RegularExpressions;

namespace Kept.Api.Sources.Google;

/// <summary>An email's text as the task panel shows it: plain, without the quoted thread below it, clipped.</summary>
public static partial class MailText
{
    [GeneratedRegex(@"<(script|style)[^>]*>.*?</\1>", RegexOptions.Singleline | RegexOptions.IgnoreCase, 1000)]
    private static partial Regex Hidden();

    [GeneratedRegex(@"<br\s*/?>|</p>|</div>|</li>|</tr>", RegexOptions.IgnoreCase, 1000)]
    private static partial Regex Breaks();

    [GeneratedRegex(@"<[^>]+>", RegexOptions.None, 1000)]
    private static partial Regex Tags();

    [GeneratedRegex(@"^(On .+ wrote:|-{2,} ?Original Message ?-{2,}|From: .+)$", RegexOptions.Multiline, 1000)]
    private static partial Regex QuoteStart();

    [GeneratedRegex(@"[ \t]+", RegexOptions.None, 1000)]
    private static partial Regex Spaces();

    [GeneratedRegex(@"\n{3,}", RegexOptions.None, 1000)]
    private static partial Regex BlankLines();

    public static string FromHtml(string html)
    {
        var t = html.Length > 200_000 ? html[..200_000] : html;
        t = Hidden().Replace(t, " ");
        t = Breaks().Replace(t, "\n");
        t = Tags().Replace(t, " ");
        return FromPlain(WebUtility.HtmlDecode(t));
    }

    /// <summary>Lines quoted with "&gt;" and everything from "On … wrote:" go: the panel shows what this message says.</summary>
    public static string FromPlain(string text)
    {
        var t = text.Replace("\r\n", "\n").Replace('\r', '\n');
        if (QuoteStart().Match(t) is { Success: true, Index: > 0 } quote)
        {
            t = t[..quote.Index];
        }

        var lines = t.Split('\n').Where(l => !l.TrimStart().StartsWith('>')).Select(l => Spaces().Replace(l, " ").Trim());
        return BlankLines().Replace(string.Join('\n', lines), "\n\n").Trim();
    }

    public static string Clip(string text, int max) => text.Length <= max ? text : text[..(max - 1)].TrimEnd() + "…";
}
