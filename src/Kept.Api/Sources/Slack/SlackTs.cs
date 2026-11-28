using System.Globalization;

namespace Kept.Api.Sources.Slack;

/// <summary>Slack message timestamps ("1732800000.123456"): ids within a channel, and times.</summary>
public static class SlackTs
{
    public static decimal Value(string ts) => decimal.TryParse(ts, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var v) ? v : 0m;

    public static int Compare(string a, string b) => Value(a).CompareTo(Value(b));

    public static bool After(string a, string b) => Compare(a, b) > 0;

    public static DateTimeOffset Time(string ts) => DateTimeOffset.FromUnixTimeMilliseconds((long)(Value(ts) * 1000m));

    public static string From(DateTimeOffset at) => (at.ToUnixTimeMilliseconds() / 1000m).ToString("0.000000", CultureInfo.InvariantCulture);

    /// <summary>"https://halden.slack.com/archives/C0123/p1732800000123456", plus the thread for a reply.</summary>
    public static string Permalink(string teamUrl, string channel, string ts, string? threadTs = null)
    {
        var link = $"{teamUrl.TrimEnd('/')}/archives/{channel}/p{ts.Replace(".", "", StringComparison.Ordinal)}";
        return threadTs is not null && threadTs != ts ? $"{link}?thread_ts={threadTs}&cid={channel}" : link;
    }

    /// <summary>The thread a search match is in: Slack puts it in the permalink's thread_ts.</summary>
    public static string? ThreadOf(string? permalink)
    {
        if (permalink is null || !Uri.TryCreate(permalink, UriKind.Absolute, out var uri))
        {
            return null;
        }

        foreach (var part in uri.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var kv = part.Split('=', 2);
            if (kv.Length == 2 && kv[0] == "thread_ts")
            {
                return Uri.UnescapeDataString(kv[1]);
            }
        }

        return null;
    }
}
