using System.Globalization;
using Kept.Core.Alerts;
using Kept.Core.Notifications;

namespace Kept.Api.Notifications;

/// <summary>A push as the browser shows it: title, one line, where a click goes, and the tag that replaces an older one.</summary>
public sealed record PushPayload(string Title, string Body, string Url, string Tag, NotificationType? Type);

/// <summary>
/// What a push says, in the person's language and time zone: short, in Kept's own words, with the task title as data.
/// A burst becomes one push: the first item leads and the rest are counted.
/// </summary>
public sealed class NotificationText(string language, TimeZoneInfo zone)
{
    private bool He { get; } = language == "he";

    private static readonly Dictionary<string, (string En, string He)> Strings = new()
    {
        ["actNow"] = ("Act now", "לפעול עכשיו"),
        ["needsYou"] = ("Needs you", "צריך אותך"),
        ["needCount"] = ("{0} things need you", "{0} דברים מחכים לך"),
        ["andMore"] = ("and {0} more", "ועוד {0}"),
        ["due"] = ("Due {0}", "עד {0}"),
        ["newTask"] = ("New for you, due {0}", "חדש בשבילך, עד {0}"),
        ["newTaskNoDue"] = ("New for you", "חדש בשבילך"),
        ["targetPassed"] = ("Its target passed: reply now", "יעד התגובה עבר: לענות עכשיו"),
        ["escalated"] = ("Deadline at risk, due {0}", "הדדליין בסכנה, עד {0}"),
        ["atRisk"] = ("No room before {0}: someone should take it", "אין מקום לפני {0}: מישהו צריך לקחת את זה"),
        ["unclaimed"] = ("Nobody has claimed it yet", "אף אחד עוד לא לקח את זה"),
        ["mission"] = ("A mission to claim", "משימה פתוחה לקחת"),
        ["missionDue"] = ("A mission to claim, due {0}", "משימה פתוחה לקחת, עד {0}"),
        ["accept"] = ("From {0}: accept or decline", "מאת {0}: לקבל או לדחות"),
        ["acceptNoFrom"] = ("Given to you: accept or decline", "הועבר אליך: לקבל או לדחות"),
        ["missed"] = ("Was due {0}: when instead?", "היה אמור להסתיים ב-{0}: מתי במקום?"),
        ["testTitle"] = ("Kept notifications are on", "ההתראות של Kept פעילות"),
        ["testBody"] = ("This is what an Act now looks like on this device.", "כך תיראה התראת \"לפעול עכשיו\" במכשיר הזה."),
    };

    public string S(string key, params object[] args)
    {
        var (en, he) = Strings[key];
        return args.Length == 0 ? (He ? he : en) : string.Format(CultureInfo.InvariantCulture, He ? he : en, args);
    }

    /// <summary>"14:00" today, "Thu 14:00" another day, in the person's zone.</summary>
    public string When(DateTimeOffset at, DateTimeOffset now)
    {
        var local = TimeZoneInfo.ConvertTime(at, zone);
        var today = TimeZoneInfo.ConvertTime(now, zone).Date;
        var culture = CultureInfo.GetCultureInfo(He ? "he-IL" : "en-GB");
        return local.Date == today ? local.ToString("HH:mm", culture) : local.ToString("ddd HH:mm", culture);
    }

    /// <summary>The line under an Act now alert's title.</summary>
    public string AlertLine(AlertKind kind, DateTimeOffset? due, DateTimeOffset now) => kind switch
    {
        AlertKind.PolicyTask => due is { } d ? S("newTask", When(d, now)) : S("newTaskNoDue"),
        AlertKind.TargetPassed => S("targetPassed"),
        AlertKind.Escalated => due is { } d ? S("escalated", When(d, now)) : S("targetPassed"),
        AlertKind.DeadlineAtRisk => due is { } d ? S("atRisk", When(d, now)) : S("unclaimed"),
        AlertKind.MissionUnclaimed => S("unclaimed"),
        _ => due is { } d ? S("due", When(d, now)) : S("newTaskNoDue"),
    };

    /// <summary>
    /// One push for a person's pending notifications. Act now leads; one item reads "Act now · {title}" with its line,
    /// several add "and N more". Only Needs you: one reads "Needs you · {title}", several "3 things need you" with their titles.
    /// </summary>
    public PushPayload Compose(IReadOnlyList<Notification> items)
    {
        ArgumentOutOfRangeException.ThrowIfZero(items.Count);
        var ordered = items.OrderBy(n => n.Type).ThenBy(n => n.At).ToList();
        var first = ordered[0];
        var rest = ordered.Count - 1;
        if (first.Type == NotificationType.Morning && rest == 0)
        {
            return new PushPayload(first.Title, first.Body, first.Url, "kept-morning", first.Type);
        }

        if (first.Type == NotificationType.ActNow || rest == 0)
        {
            var head = first.Type == NotificationType.ActNow ? S("actNow") : S("needsYou");
            var body = rest == 0 ? first.Body : $"{first.Body} · {S("andMore", rest)}";
            // A lone Needs you replaces the previous one; each Act now stays on screen until handled.
            var tag = first.Type == NotificationType.ActNow ? $"kept-act-{first.Key}" : "kept-needs";
            return new PushPayload(Clip($"{head} · {first.Title}", 120), Clip(body, 240), first.Url, tag, first.Type);
        }

        var titles = string.Join(" · ", ordered.Select(n => n.Title));
        return new PushPayload(S("needCount", ordered.Count), Clip(titles, 240), "/today?attention=all", "kept-needs", NotificationType.NeedsYou);
    }

    public static string Clip(string text, int max) => text.Length <= max ? text : $"{text[..(max - 1)].TrimEnd()}…";
}
