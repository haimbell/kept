using Kept.Api.Sources;
using Kept.Core.People;
using Kept.Core.Policies;

namespace Kept.Api.Templates;

/// <summary>A ready-made response policy. <see cref="Fields"/> are the policy's fields without its name.</summary>
public sealed record PolicyTemplate(string Key, Localized Name, Localized Description, PolicyInput Fields)
{
    /// <summary>The fields as a policy input, named in <paramref name="language"/>.</summary>
    public PolicyInput For(string language) => Fields with
    {
        Name = Name.In(language),
        SenderFilters = [.. Fields.SenderFilters ?? []],
        EligibleUserIds = [.. Fields.EligibleUserIds ?? []],
        Escalation = [.. (Fields.Escalation ?? []).Select(s => new EscalationStep { AtPercent = s.AtPercent, Notify = s.Notify })],
    };
}

/// <summary>
/// Recurring work a role in the team usually has, with a rough weekly range and a one-line note on what it is, so the
/// block on the plan says something. Offered, never added by itself: the person ticks what they really do.
/// </summary>
/// <param name="NeedsCrm">Only makes sense with the CRM connected (whose clients, and when they last heard from you):
/// not offered, and not added, without one.</param>
public sealed record RecurringTemplate(Localized Title, decimal MinHours, decimal MaxHours, Localized Note, bool NeedsCrm = false);

/// <summary>
/// Which of a person's working days a suggestion falls on, counted in their own week so Sunday-to-Thursday and
/// Monday-to-Friday people both get the days they work. <see cref="Picks"/> are positions in the week (0 is its
/// first day, -1 its last); null means every working day. <see cref="ExceptLast"/>: every working day but the last.
/// </summary>
public sealed record DayPattern(int[]? Picks, bool ExceptLast = false)
{
    public static readonly DayPattern EveryDay = new(Picks: null);
    public static readonly DayPattern AllButLast = new(Picks: null, ExceptLast: true);

    public static DayPattern Nth(params int[] picks) => new(picks);

    /// <summary>The days in <paramref name="week"/>, ordered as the week runs (<see cref="WorkingPeriod.OrderedDays(IEnumerable{DayOfWeek})"/>).</summary>
    public DayOfWeek[] In(IReadOnlyList<DayOfWeek> week)
    {
        if (week.Count == 0)
        {
            week = WorkingPeriod.OrderedDays(WorkingPeriod.DefaultWeek());
        }

        if (Picks is null)
        {
            return ExceptLast && week.Count > 1 ? [.. week.Take(week.Count - 1)] : [.. week];
        }

        var days = Picks.Select(i => i < 0 ? week.Count + i : i).Where(i => i >= 0 && i < week.Count).Distinct().Order().Select(i => week[i]).ToArray();
        return days.Length > 0 ? days : [week[0]];
    }
}

/// <summary>
/// A personal constant to offer as a one-tap suggestion. Kept never sets these for anyone: the person adds it, and
/// it is theirs like any constant they make, with the same choice of what their manager sees. Its days follow the
/// person's own working days (<see cref="DayPattern"/>), never a fixed Monday-to-Friday.
/// </summary>
public sealed record ConstantTemplate(string Key, Localized Name, int DurationMinutes, DayPattern Days, TimeOnly? WindowStart, TimeOnly? WindowEnd);

/// <summary>
/// A department's starting point: its healthy load range and why, its usual recurring work, the personal constants
/// people in it often keep, and the policies that fit it. Ranges are planning guides for a team, never a score.
/// </summary>
public sealed record TeamTemplate(
    string Key,
    Localized Name,
    Localized Description,
    int TargetMin,
    int TargetMax,
    Localized TargetNote,
    IReadOnlyList<RecurringTemplate> Recurring,
    IReadOnlyList<string> Constants,
    IReadOnlyList<string> Policies);

/// <summary>
/// The templates Kept ships with: policies, team (department) starting points and personal constant suggestions.
/// A fresh install gets <see cref="DefaultPolicies"/> and the org-wide <see cref="OrgTargetMin"/>–<see cref="OrgTargetMax"/>
/// range; everything else is one tap away. Load ranges follow common planning guidance: below 60% there is likely
/// spare room, 60–75% room to grow, 75–85% healthy, 85–100% little flexibility, above 100% more work than time.
/// Teams with unpredictable interrupt work keep a lower floor so there is room for it.
/// </summary>
public static class TemplateCatalog
{
    public const int OrgTargetMin = 75;
    public const int OrgTargetMax = 85;

    public static readonly Localized OrgTargetNote = new(
        "Kept's default: 75–85% planned keeps room for the unexpected, for learning and for a breather. Nobody is meant to be 100% full.",
        "ברירת המחדל של Kept: 75–85% מתוכנן משאיר מקום לבלתי צפוי, ללמידה ולנשימה. אף אחד לא אמור להיות מלא ב-100%.");

    /// <summary>The tier name the key-client template keys on. Name your CRM tier or tier rules the same, or edit the policy.</summary>
    public const string KeyTier = "Key";

    /// <summary>Added on setup. Harmless until their source is connected: no mailbox or Slack, no triggers.</summary>
    public static readonly string[] DefaultPolicies = ["key-client-email", "any-client-email", "slack-waiting"];

    private const int BusinessDay = 8 * 60;

    private static PolicyInput Fields(
        TriggerSource source, AssignmentStrategy assignment, int target, int deadline, PolicyClock clock,
        string? tier = null, int effortMinutes = 20, params EscalationStep[] escalation) => new(
        Name: null,
        Status: PolicyStatus.On,
        Source: source,
        ClientTier: tier,
        CheckWording: false,
        SenderFilters: [],
        SharedInboxConnectionId: null,
        Assignment: assignment,
        NamedUserId: null,
        EligibleRole: null,
        EligibleUserIds: [],
        BackupUserId: null,
        TargetMinutes: target,
        DeadlineMinutes: deadline,
        Clock: clock,
        TaskEffortSeconds: effortMinutes * 60,
        TaskMinBlockMinutes: 15,
        TaskContextId: null,
        Escalation: escalation.Length > 0 ? [.. escalation] : [new EscalationStep { AtPercent = 75, Notify = EscalationAudience.OwnerAndManager }]);

    private static EscalationStep Step(int at, EscalationAudience who) => new() { AtPercent = at, Notify = who };

    public static readonly PolicyTemplate[] Policies =
    [
        new("key-client-email",
            new("Key client email", "אימייל מלקוח מפתח"),
            new("A key client waiting on a reply: within 2 business hours, 4 at the latest. Their account owner takes it.",
                "לקוח מפתח שמחכה לתשובה: תוך שעתיים של שעות עבודה, לכל המאוחר 4. מנהל/ת הלקוח מטפל/ת."),
            Fields(TriggerSource.Mailbox, AssignmentStrategy.CrmOwner, 120, 240, PolicyClock.BusinessDays, KeyTier, 20,
                Step(50, EscalationAudience.Owner), Step(75, EscalationAudience.OwnerAndManager))),
        new("any-client-email",
            new("Client email", "אימייל מלקוח"),
            new("Any client waiting on a reply: within 4 business hours, one business day at the latest.",
                "כל לקוח שמחכה לתשובה: תוך 4 שעות עבודה, לכל המאוחר תוך יום עבודה אחד."),
            Fields(TriggerSource.Mailbox, AssignmentStrategy.CrmOwner, 240, BusinessDay, PolicyClock.BusinessDays)),
        new("support-inbox",
            new("Support inbox", "תיבת התמיכה"),
            new("Mail to the shared support inbox goes to whoever has the most room: reply within 1 hour, 4 at the latest.",
                "אימייל לתיבת התמיכה המשותפת עובר למי שיש לו הכי הרבה מקום: תשובה תוך שעה, לכל המאוחר תוך 4."),
            Fields(TriggerSource.SharedInbox, AssignmentStrategy.LeastLoaded, 60, 240, PolicyClock.BusinessDays, null, 15,
                Step(50, EscalationAudience.Owner), Step(75, EscalationAudience.OwnerAndManager))),
        new("signup-outreach",
            new("New signup outreach", "פנייה לנרשמים חדשים"),
            new("Your site posts each signup to a webhook; someone reaches out within one business day, taking turns.",
                "האתר שולח כל הרשמה ל-webhook; מישהו יוצר קשר תוך יום עבודה אחד, לפי תורות."),
            Fields(TriggerSource.Webhook, AssignmentStrategy.RoundRobin, 240, BusinessDay, PolicyClock.BusinessDays, null, 30)),
        new("slack-waiting",
            new("Slack message waiting", "הודעת Slack שמחכה"),
            new("A direct message or mention waiting on you gets an answer the same working day.",
                "הודעה ישירה או אזכור שמחכים לך נענים באותו יום עבודה."),
            Fields(TriggerSource.Slack, AssignmentStrategy.Recipient, 120, 360, PolicyClock.OwnerWorkingHours, null, 10)),
    ];

    private static readonly TimeOnly Noon = new(12, 0);

    /// <summary>Every constant suggestion, the generic ones and those only a team template offers.</summary>
    public static readonly ConstantTemplate[] AllConstants =
    [
        new("lunch", new("Lunch", "ארוחת צהריים"), 45, DayPattern.EveryDay, Noon, new TimeOnly(14, 0)),
        new("school-pickup", new("School pickup", "איסוף מבית הספר"), 30, DayPattern.EveryDay, new TimeOnly(15, 30), new TimeOnly(16, 30)),
        new("focus-block", new("Focus block", "זמן ריכוז"), 90, DayPattern.EveryDay, new TimeOnly(9, 0), Noon),
        // The week's first and third days: Monday and Wednesday for Monday to Friday, Sunday and Tuesday for Sunday to Thursday.
        new("gym", new("Gym", "חדר כושר"), 60, DayPattern.Nth(0, 2), null, null),
        // The second-to-last day: Thursday for Monday to Friday, Wednesday for Sunday to Thursday.
        new("learning-time", new("Learning time", "זמן למידה"), 60, DayPattern.Nth(-2), null, null),
        new("deep-work", new("Deep work", "עבודה עמוקה"), 120, DayPattern.AllButLast, new TimeOnly(9, 0), new TimeOnly(13, 0)),
        new("shift-break", new("Break between shifts", "הפסקה בין משמרות"), 15, DayPattern.EveryDay, new TimeOnly(10, 0), new TimeOnly(16, 0)),
        new("short-break", new("Short break", "הפסקה קצרה"), 15, DayPattern.EveryDay, new TimeOnly(14, 0), new TimeOnly(17, 0)),
    ];

    /// <summary>The suggestions the Constants screen offers everyone.</summary>
    public static readonly string[] GenericConstants = ["lunch", "school-pickup", "focus-block", "gym", "learning-time"];

    public static readonly TeamTemplate[] Teams =
    [
        new("engineering",
            new("Engineering", "פיתוח"),
            new("Overhead is often 20–25%: stand-ups, planning, reviews. Read capacity from team throughput, not per person.",
                "התקורה היא לרוב 20–25%: סטנדאפים, תכנון, סקירות. את הקיבולת קוראים מהתפוקה של הצוות, לא לפי אדם."),
            70, 85,
            new("Incidents, reviews and questions arrive unplanned; a lower floor leaves room for them without anyone running over.",
                "תקלות, סקירות ושאלות מגיעות בלי תכנון; רצפה נמוכה יותר משאירה להן מקום בלי שמישהו יחרוג."),
            [
                new(new("Code review", "סקירת קוד"), 3, 5,
                    new("Reviewing teammates' pull requests.", "סקירת בקשות המיזוג של חברי הצוות.")),
                new(new("On-call and interrupts", "כוננות והפרעות"), 2, 4,
                    new("Room for incidents, alerts and questions that can't wait.", "מקום לתקלות, התראות ושאלות שלא יכולות לחכות.")),
                new(new("Planning and stand-ups", "תכנון וסטנדאפים"), 2, 3,
                    new("Sprint planning, stand-ups and refinement.", "תכנון ספרינט, סטנדאפים וחידוד משימות.")),
            ],
            ["deep-work", "lunch", "learning-time"],
            ["slack-waiting"]),
        new("support",
            new("Support", "תמיכה"),
            new("Overhead is often 15–20%: handovers, knowledge base, team syncs. Read capacity from tickets resolved per week, adjusted for complexity.",
                "התקורה היא לרוב 15–20%: העברות משמרת, מאגר ידע, סנכרון צוות. את הקיבולת קוראים מכמות הפניות שנסגרו בשבוע, בהתאם למורכבות."),
            75, 90,
            new("Queue work is steady and well understood, so planning can run higher; keep the top below 100% for spikes.",
                "עבודת התור קבועה ומוכרת, כך שאפשר לתכנן גבוה יותר; שומרים את התקרה מתחת ל-100% בשביל עומסי שיא."),
            [
                new(new("Ticket queue", "תור הפניות"), 15, 25,
                    new("Working the support queue in your help desk.", "טיפול בתור הפניות במערכת התמיכה.")),
                new(new("Escalation follow-ups", "מעקב אחר הסלמות"), 2, 4,
                    new("Following up on tickets escalated to another team.", "מעקב אחרי פניות שהוסלמו לצוות אחר.")),
                new(new("Knowledge base upkeep", "עדכון מאגר הידע"), 1, 2,
                    new("Updating help articles from this week's tickets.", "עדכון מאמרי עזרה לפי הפניות של השבוע.")),
            ],
            ["shift-break", "lunch", "learning-time"],
            ["support-inbox", "slack-waiting"]),
        new("customer-success",
            new("Customer Success", "הצלחת לקוח"),
            new("Overhead is often 20%: internal syncs, account notes. Read capacity from accounts managed and onboardings running at once.",
                "התקורה היא לרוב 20%: סנכרונים פנימיים, תיעוד לקוחות. את הקיבולת קוראים ממספר הלקוחות והקליטות שרצות במקביל."),
            70, 85,
            new("Escalations and onboarding surprises come without notice; the lower floor keeps room to answer them quickly.",
                "הסלמות והפתעות בקליטת לקוחות מגיעות בלי התראה; הרצפה הנמוכה שומרת מקום לענות להן מהר."),
            [
                new(new("Client check-ins", "שיחות מעקב עם לקוחות"), 3, 5,
                    new("Calls or notes to the clients you own that haven't heard from you lately. Open Clients to see who.", "שיחות או הודעות ללקוחות שלך שלא שמעו ממך לאחרונה. פתחו את 'לקוחות' כדי לראות מי."), NeedsCrm: true),
                new(new("Onboarding sessions", "מפגשי קליטה"), 2, 6,
                    new("Sessions with new clients getting started.", "מפגשים עם לקוחות חדשים בתחילת הדרך.")),
                new(new("Account health review", "סקירת מצב לקוחות"), 1, 2,
                    new("Going over usage and open issues for your accounts.", "מעבר על שימוש ונושאים פתוחים אצל הלקוחות שלך.")),
            ],
            ["lunch", "short-break", "learning-time"],
            ["key-client-email", "any-client-email", "slack-waiting"]),
        new("sales",
            new("Sales", "מכירות"),
            new("Overhead is often 20–25%: CRM upkeep, forecasting, team meetings. Read capacity from active opportunities and qualified meetings.",
                "התקורה היא לרוב 20–25%: עדכון CRM, תחזיות, ישיבות צוות. את הקיבולת קוראים מההזדמנויות הפעילות והפגישות המוסמכות."),
            75, 85,
            new("Kept's default range: planned work fits, with room for a hot lead or a late deal.",
                "טווח ברירת המחדל של Kept: העבודה המתוכננת נכנסת, ונשאר מקום לליד חם או לעסקה של הרגע האחרון."),
            [
                new(new("CRM upkeep", "עדכון ה-CRM"), 1, 2,
                    new("Updating deals, contacts and notes in the CRM.", "עדכון עסקאות, אנשי קשר והערות ב-CRM.")),
                new(new("Client check-ins", "שיחות מעקב עם לקוחות"), 2, 4,
                    new("Calls or notes to the clients you own that haven't heard from you lately. Open Clients to see who.", "שיחות או הודעות ללקוחות שלך שלא שמעו ממך לאחרונה. פתחו את 'לקוחות' כדי לראות מי."), NeedsCrm: true),
                new(new("Pipeline review", "סקירת צנרת מכירות"), 1, 1,
                    new("Going over open opportunities and next steps.", "מעבר על הזדמנויות פתוחות והצעדים הבאים.")),
            ],
            ["lunch", "short-break", "learning-time"],
            ["signup-outreach", "key-client-email", "any-client-email"]),
        new("marketing",
            new("Marketing", "שיווק"),
            new("Overhead is often 20%: reviews, approvals, reporting. Read capacity from campaigns and content running at once.",
                "התקורה היא לרוב 20%: סקירות, אישורים, דוחות. את הקיבולת קוראים מהקמפיינים והתוכן שרצים במקביל."),
            70, 85,
            new("Launches bunch work into a few weeks; the lower floor leaves room for them without stretching anyone.",
                "השקות מרכזות עבודה בכמה שבועות; הרצפה הנמוכה משאירה להן מקום בלי למתוח אף אחד."),
            [
                new(new("Content production", "הפקת תוכן"), 6, 10,
                    new("Writing and producing this week's content.", "כתיבה והפקה של התוכן של השבוע.")),
                new(new("Social and community", "רשתות חברתיות וקהילה"), 2, 4,
                    new("Posting and answering on social channels and the community.", "פרסום ומענה ברשתות החברתיות ובקהילה.")),
                new(new("Campaign reporting", "דוחות קמפיינים"), 1, 2,
                    new("Pulling the numbers for running campaigns.", "איסוף הנתונים של הקמפיינים הפעילים.")),
            ],
            ["focus-block", "lunch", "learning-time"],
            ["slack-waiting"]),
        new("operations",
            new("Operations", "תפעול"),
            new("Overhead is often 20%: coordination, tooling, vendor calls. Read capacity from processes and requests handled.",
                "התקורה היא לרוב 20%: תיאום, כלים, שיחות עם ספקים. את הקיבולת קוראים מהתהליכים והבקשות שטופלו."),
            70, 85,
            new("Requests from every team arrive unplanned; the lower floor keeps room for the urgent ones.",
                "בקשות מכל הצוותים מגיעות בלי תכנון; הרצפה הנמוכה שומרת מקום לדחופות."),
            [
                new(new("Operational requests", "בקשות תפעוליות"), 6, 10,
                    new("Requests from other teams that land with operations.", "בקשות מצוותים אחרים שמגיעות לתפעול.")),
                new(new("Vendor and tooling admin", "ניהול ספקים וכלים"), 1, 3,
                    new("Vendor calls, renewals and tool settings.", "שיחות עם ספקים, חידושים והגדרות כלים.")),
                new(new("Process review", "סקירת תהליכים"), 1, 2,
                    new("Looking at one process and what to improve.", "בחינה של תהליך אחד ומה לשפר בו.")),
            ],
            ["lunch", "short-break", "learning-time"],
            ["slack-waiting"]),
        new("finance",
            new("Finance", "כספים"),
            new("Overhead is often 15–20%: approvals, audits, team syncs. Read capacity from transactions, invoices and reporting load.",
                "התקורה היא לרוב 15–20%: אישורים, ביקורות, סנכרון צוות. את הקיבולת קוראים מהעסקאות, החשבוניות ועומס הדיווח."),
            70, 85,
            new("Month-end close and audits bunch work into a few days; plan lower the rest of the month to absorb them.",
                "סגירת חודש וביקורות מרכזות עבודה בכמה ימים; מתכננים נמוך יותר בשאר החודש כדי לספוג אותן."),
            [
                new(new("Invoicing and payments", "חשבוניות ותשלומים"), 4, 8,
                    new("Sending invoices and processing payments.", "שליחת חשבוניות וטיפול בתשלומים.")),
                new(new("Reconciliation", "התאמות"), 2, 4,
                    new("Matching bank lines to the books.", "התאמת תנועות הבנק לספרים.")),
                new(new("Reporting", "דיווח"), 2, 3,
                    new("The week's financial reports.", "הדוחות הכספיים של השבוע.")),
            ],
            ["focus-block", "lunch", "learning-time"],
            ["any-client-email", "slack-waiting"]),
    ];

    public static PolicyTemplate? Policy(string key) => Policies.FirstOrDefault(p => p.Key == key);

    public static TeamTemplate? Team(string key) => Teams.FirstOrDefault(t => t.Key == key);

    public static ConstantTemplate? Constant(string key) => AllConstants.FirstOrDefault(c => c.Key == key);
}
