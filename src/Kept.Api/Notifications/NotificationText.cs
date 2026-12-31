using System.Globalization;
using Kept.Core.Alerts;
using Kept.Core.Notifications;
using Kept.Core.Planning;

namespace Kept.Api.Notifications;

/// <summary>A push as the browser shows it: title, one line, where a click goes, and the tag that replaces an older one.</summary>
public sealed record PushPayload(string Title, string Body, string Url, string Tag, NotificationType? Type)
{
    /// <summary>Check-ins: the answer buttons, in order (browsers show two or three; iOS none, a tap opens <see cref="Url"/>).</summary>
    public IReadOnlyList<PushAction>? Actions { get; init; }

    /// <summary>Check-ins: the single-use token the service worker posts back with the chosen action.</summary>
    public string? Token { get; init; }

    /// <summary>Where the service worker posts the answer; the check-ins endpoint when not set.</summary>
    public string? AnswerPath { get; init; }
}

/// <param name="Action">The action id posted back ("start", "later15"…).</param>
/// <param name="Open">A path to open instead of posting the answer ("Pick another time").</param>
public sealed record PushAction(string Action, string Title, string? Open = null);

/// <summary>
/// What a push says, in the person's language and time zone: short, in Kept's own words, with the task title as data.
/// A burst becomes one push: the first item leads and the rest are counted.
/// </summary>
public sealed class NotificationText(string language, TimeZoneInfo zone)
{
    /// <summary>Pushes about tasks waiting for a reply share this tag, so each replaces the last instead of stacking.</summary>
    public const string WaitingTag = "kept-waiting";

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
        ["accept"] = ("From {0}: accept it, pick a time, or say if you can't by then", "מאת {0}: לקבל, לבחור זמן, או לומר אם לא מספיקים עד אז"),
        ["acceptSource"] = ("{0}: accept it, pick a time, or say it's not relevant", "{0}: לקבל, לבחור זמן, או לסמן שלא רלוונטי"),
        ["acceptNoFrom"] = ("Given to you: accept it, pick a time, or say if you can't by then", "הועבר אליך: לקבל, לבחור זמן, או לומר אם לא מספיקים עד אז"),
        ["routine"] = ("{0} gave you a routine: {1} · {2}", "שגרה מאת {0}: {1} · {2}"),
        ["routineNoFrom"] = ("A routine for you: {0} · {1}", "שגרה בשבילך: {0} · {1}"),
        ["monthlyBy"] = ("monthly by the {0}", "כל חודש עד ה-{0}"),
        ["weeklyBy"] = ("weekly by {0}", "כל שבוע עד {0}"),
        ["hours"] = ("{0} h", "{0} ש׳"),
        ["minutes"] = ("{0} min", "{0} דק׳"),
        ["hoursMinutes"] = ("{0} h {1} min", "{0} ש׳ {1} דק׳"),
        ["cleanup"] = ("Cleanup: {0} past their deadline", "ניקוי: {0} עברו את הדדליין"),
        ["waitingMany"] = ("A few things are waiting for you", "כמה דברים מחכים לך"),
        ["waitingOne"] = ("Still waiting for you · {0}", "עדיין מחכה לך · {0}"),
        ["waitingFrom"] = ("From {0}, whenever you have a moment: accept, pick a time, or say if you can't by then", "מאת {0}, כשיש לך רגע: לקבל, לבחור זמן, או לומר אם לא מספיקים עד אז"),
        ["waitingNoFrom"] = ("Whenever you have a moment: accept, pick a time, or say if you can't by then", "כשיש לך רגע: לקבל, לבחור זמן, או לומר אם לא מספיקים עד אז"),
        ["reprioritised"] = ("{0} changed its priority: {1}. Kept replanned your week", "{0} שינה/תה את העדיפות: {1}. Kept תכנן מחדש את השבוע שלך"),
        ["reprioritisedNoFrom"] = ("Its priority changed: {0}. Kept replanned your week", "העדיפות השתנתה: {0}. Kept תכנן מחדש את השבוע שלך"),
        ["h:today"] = ("today", "היום"),
        ["h:thisWeek"] = ("this week", "השבוע"),
        ["h:whenThereIsRoom"] = ("when there's room", "כשיש מקום"),
        ["missed"] = ("Was due {0}: when instead?", "היה אמור להסתיים ב-{0}: מתי במקום?"),
        ["fit:away"] = ("{0} is off until {1}, so it can't be done {2}", "אין זמינות אצל {0} עד {1}, אז זה לא ייעשה {2}"),
        ["fit:room"] = ("{0} has no room for it {1}", "אין לזה מקום אצל {0} {1}"),
        ["fit:by"] = ("by {0}", "עד {0}"),
        ["fit:plan"] = (". Plan it for {0}?", ". לתכנן ל{0}?"),
        ["fit:choose"] = (". Pick a date or give it to someone else", ". אפשר לבחור תאריך או להעביר למישהו אחר"),
        ["morning"] = ("Good morning", "בוקר טוב"),
        ["firstBlock"] = ("Good morning — your first block is at {0} ({1}).", "בוקר טוב — הבלוק הראשון שלך ב-{0} ({1})."),
        ["firstBlockPush"] = ("Your first block is at {0} ({1}).", "הבלוק הראשון שלך ב-{0} ({1})."),
        ["nothingPlanned"] = ("Good morning — nothing planned yet today.", "בוקר טוב — עוד אין כלום בתוכנית להיום."),
        ["nothingPlannedPush"] = ("Nothing planned yet today.", "עוד אין כלום בתוכנית להיום."),
        ["sinceYesterday"] = ("Since yesterday", "מאז אתמול"),
        ["sinceDay"] = ("Since {0}", "מאז {0}"),
        ["sinceLast"] = ("Since you last looked", "מאז הפעם הקודמת"),
        ["moved"] = ("{0} moved to {1}", "{0} עבר ל-{1}"),
        ["offToday"] = ("{0} is off today's plan", "{0} ירד מהתוכנית של היום"),
        ["newOne"] = ("New: {0}", "חדש: {0}"),
        ["newOneFrom"] = ("New from {1}: {0}", "חדש מ-{1}: {0}"),
        ["newMany"] = ("{0} new tasks", "{0} משימות חדשות"),
        ["newManyFrom"] = ("{0} new from {1}", "{0} חדשות מ-{1}"),
        ["dueAt"] = ("{0} due {1}", "{0} עד {1}"),
        ["meetingAt"] = ("{0} at {1}", "{0} ב-{1}"),
        ["cancelled"] = ("{0} cancelled", "{0} בוטלה"),
        ["src:email"] = ("email", "מייל"),
        ["src:webhook"] = ("webhooks", "webhook"),
        ["src:recurring"] = ("routines", "שגרות"),
        ["ciStart"] = ("{0} — starting now?", "{0} — מתחילים עכשיו?"),
        ["ciStartBody"] = ("Planned {0}–{1}", "מתוכנן {0}–{1}"),
        ["ciEnd"] = ("Done with {0}?", "סיימת עם {0}?"),
        ["ciEndBody"] = ("Planned until {0}", "היה מתוכנן עד {0}"),
        ["ciRunBody"] = ("Started {0} · estimated {1} min", "התחיל ב־{0} · הערכה {1} דק׳"),
        ["ciLate"] = ("Running over — push {0} to {1}?", "חורגים מהזמן — לדחות את {0} ל-{1}?"),
        ["ciLateBody"] = ("{0} was planned until {1}", "{0} היה מתוכנן עד {1}"),
        ["a:start"] = ("Start", "להתחיל"),
        ["a:later15"] = ("In 15 min", "בעוד 15 דק׳"),
        ["a:skip"] = ("Skip today", "לדלג היום"),
        ["a:done"] = ("Done", "סיימתי"),
        ["a:more30"] = ("Need 30 more", "צריך עוד 30"),
        ["a:later"] = ("Move to later", "להזיז למאוחר יותר"),
        ["a:push"] = ("Yes", "כן"),
        ["a:pick"] = ("Pick another time", "לבחור זמן אחר"),
        ["a:accept"] = ("Accept", "לקבל"),
        ["a:pickTime"] = ("Pick a time", "לבחור זמן"),
        ["openKept"] = ("Open in Kept", "לפתוח ב-Kept"),
        ["answerInKept"] = ("Answer in Kept", "לענות ב-Kept"),
        ["r:start"] = ("✓ Started {0}", "✓ התחלת ב-{0}"),
        ["r:later15"] = ("✓ Moved to {0}", "✓ הוזז ל-{0}"),
        ["r:after"] = ("✓ Back in the plan after {0}", "✓ חוזר לתוכנית אחרי {0}"),
        ["r:skip"] = ("✓ Skipped today", "✓ דילגת היום"),
        ["r:done"] = ("✓ Done {0}", "✓ הסתיים ב-{0}"),
        ["r:more30"] = ("✓ 30 more minutes, until {0}", "✓ עוד 30 דקות, עד {0}"),
        ["r:later"] = ("✓ Moved to later", "✓ הוזז למאוחר יותר"),
        ["r:push"] = ("✓ {0} pushed to {1}", "✓ {0} נדחה ל-{1}"),
        ["r:accepted"] = ("✓ Accepted, by {0}", "✓ התקבל, עד {0}"),
        ["r:routineAccepted"] = ("✓ Routine accepted", "✓ השגרה התקבלה"),
        ["r:couldNot"] = ("Couldn't do that from here — open Kept to choose.", "לא הצלחנו לעשות את זה מכאן — פתחו את Kept כדי לבחור."),
        ["r:used"] = ("Already answered.", "כבר נענה."),
        ["r:closed"] = ("No longer needed.", "כבר לא רלוונטי."),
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

    /// <summary>A routine someone gave the person, under its title: "Haim gave you a routine: monthly by the 3rd · 3 h".</summary>
    public string RoutineLine(string? from, Cadence cadence, int? dayOfMonth, DayOfWeek? weekday, int effortMinutes)
    {
        var when = cadence == Cadence.Monthly
            ? S("monthlyBy", He ? $"{dayOfMonth}" : Ordinal(dayOfMonth ?? 1))
            : S("weeklyBy", CultureInfo.GetCultureInfo(He ? "he-IL" : "en-GB").DateTimeFormat.GetDayName(weekday ?? DayOfWeek.Monday));
        var effort = effortMinutes < 60 ? S("minutes", effortMinutes)
            : effortMinutes % 60 == 0 ? S("hours", effortMinutes / 60)
            : S("hoursMinutes", effortMinutes / 60, effortMinutes % 60);
        return from is { Length: > 0 } who ? S("routine", who, when, effort) : S("routineNoFrom", when, effort);
    }

    /// <summary>Under a task someone re-prioritised: "Dana Levi changed its priority: today. Kept replanned your week".</summary>
    public string Reprioritised(string? from, Horizon horizon)
    {
        var when = S(horizon switch { Horizon.Today => "h:today", Horizon.ThisWeek => "h:thisWeek", _ => "h:whenThereIsRoom" });
        return from is { Length: > 0 } who ? S("reprioritised", who, when) : S("reprioritisedNoFrom", when);
    }

    /// <summary>1st, 2nd, 3rd, 4th … 11th, 12th, 13th … 21st, 22nd, 23rd … 31st.</summary>
    private static string Ordinal(int n) => n % 100 is 11 or 12 or 13 ? $"{n}th" : (n % 10) switch
    {
        1 => $"{n}st",
        2 => $"{n}nd",
        3 => $"{n}rd",
        _ => $"{n}th",
    };

    /// <summary>The line under an Act now alert's title.</summary>
    /// <summary>"Dana is off until Mon 4 Jan, so it can't be done this week. Plan it for Mon 4 Jan 09:00?"</summary>
    public string DoesntFit(Attention.DoesntFitDto m)
    {
        var culture = CultureInfo.GetCultureInfo(He ? "he-IL" : "en-GB");
        // With its date: the suggestion is often more than a week away.
        string Dated(DateTimeOffset at) => TimeZoneInfo.ConvertTime(at, zone).ToString("ddd d MMM HH:mm", culture);
        var frame = m.Frame switch
        {
            Attention.FrameKind.Today => S("h:today"),
            Attention.FrameKind.ThisWeek => S("h:thisWeek"),
            _ => S("fit:by", Dated(m.FrameEnd)),
        };
        return (m.AwayUntil is { } back ? S("fit:away", m.Person, back.ToString("ddd d MMM", culture), frame) : S("fit:room", m.Person, frame))
            + (m.Suggested is { } s ? S("fit:plan", Dated(s.Start)) : S("fit:choose"));
    }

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
            // A lone Needs you replaces the previous one (a task to accept, the last reminder); each Act now stays on screen until handled.
            var tag = first.Type == NotificationType.ActNow ? $"kept-act-{first.Key}"
                : first.Key.StartsWith("accept:", StringComparison.Ordinal) ? WaitingTag
                : first.Key.StartsWith("routine:", StringComparison.Ordinal) ? $"kept-{first.Key}" : "kept-needs";
            return new PushPayload(Clip($"{head} · {first.Title}", 120), Clip(body, 240), first.Url, tag, first.Type);
        }

        var titles = string.Join(" · ", ordered.Select(n => n.Title));
        return new PushPayload(S("needCount", ordered.Count), Clip(titles, 240), "/today?attention=all", "kept-needs", NotificationType.NeedsYou);
    }

    /// <summary>
    /// The morning message as Today shows it and as a push. Changes: "Since yesterday: Acme renewal moved to 14:00 · 2 new
    /// from Gmail · Globex reply due 16:00", three at most and "and N more". Nothing changed: the first block, or that
    /// nothing is planned yet.
    /// </summary>
    public (string Line, string PushTitle, string PushBody) Morning(IReadOnlyList<PlanChange> changes, DateTimeOffset? lastSeen, PlanEntry? first, DateTimeOffset now)
    {
        if (changes.Count == 0)
        {
            return first is { Start: { } at }
                ? (S("firstBlock", When(at, now), Clip(first.Title, 60)), S("morning"), S("firstBlockPush", When(at, now), Clip(first.Title, 60)))
                : (S("nothingPlanned"), S("morning"), S("nothingPlannedPush"));
        }

        const int shown = 3;
        var items = changes.Take(shown).Select(c => Change(c, now)).ToList();
        var more = changes.Skip(shown).Sum(c => c.Count);
        if (more > 0)
        {
            items.Add(S("andMore", more));
        }

        var line = Clip($"{Since(lastSeen, now)}: {string.Join(" · ", items)}", MorningMessage.MaxTextLength);
        return (line, S("morning"), line);
    }

    /// <summary>The morning push with the cleanup on it: "… · Cleanup: 9 past their deadline". Today shows it as its own button.</summary>
    public string WithCleanup(string body, int pastDeadline) =>
        pastDeadline <= 0 ? body : Clip($"{body} · {S("cleanup", pastDeadline)}", Notification.MaxBodyLength);

    private string Change(PlanChange c, DateTimeOffset now)
    {
        var title = Clip(c.Title, 48);
        string At() => c.At is { } at ? When(at, now) : "";
        return c.Kind switch
        {
            PlanChangeKind.Moved => S("moved", title, At()),
            PlanChangeKind.MovedAway => c.At is null ? S("offToday", title) : S("moved", title, At()),
            PlanChangeKind.New when c.Count == 1 => c.Source is null ? S("newOne", title) : S("newOneFrom", title, SourceName(c.Source)),
            PlanChangeKind.New => c.Source is null ? S("newMany", c.Count) : S("newManyFrom", c.Count, SourceName(c.Source)),
            PlanChangeKind.Due => S("dueAt", title, At()),
            PlanChangeKind.NewMeeting => S("meetingAt", title, At()),
            _ => S("cancelled", title),
        };
    }

    /// <summary>"Since yesterday", "Since Thursday" within the week, else "Since you last looked".</summary>
    private string Since(DateTimeOffset? lastSeen, DateTimeOffset now)
    {
        if (lastSeen is not { } seen)
        {
            return S("sinceLast");
        }

        var today = TimeZoneInfo.ConvertTime(now, zone).Date;
        var then = TimeZoneInfo.ConvertTime(seen, zone);
        var days = (today - then.Date).Days;
        return days == 1 ? S("sinceYesterday")
            : days is > 1 and < 7 ? S("sinceDay", then.ToString("dddd", CultureInfo.GetCultureInfo(He ? "he-IL" : "en-GB")))
            : S("sinceLast");
    }

    /// <summary>A task's source as a word: the provider's name, the person who gave it, or email/Slack/webhooks for a policy.</summary>
    private string SourceName(string source) => source switch
    {
        _ when source.StartsWith("person:", StringComparison.Ordinal) => source["person:".Length..],
        "gmail" or "gmail-shared" => "Gmail",
        "slack" => "Slack",
        "confluence" => "Confluence",
        "github" => "GitHub",
        "jira" => "Jira",
        "google-calendar" => "Google Calendar",
        "twenty" => "Twenty",
        "email" or "webhook" or "recurring" => S($"src:{source}"),
        _ => source.Length > 0 ? char.ToUpperInvariant(source[0]) + source[1..] : source,
    };

    public static string Clip(string text, int max) => text.Length <= max ? text : $"{text[..(max - 1)].TrimEnd()}…";
}
