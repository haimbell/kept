using System.Globalization;
using System.Net;
using System.Text.Json;
using Kept.Core.Intake;
using Kept.Core.People;
using Kept.Core.Policies;

namespace Kept.Api.Sources.Twenty;

/// <summary>
/// Support tickets a workspace keeps in Twenty as a custom object (<c>zendeskTickets</c>, fed from Zendesk; Twenty is
/// the source of truth): each ticket that is on us is work for its owner in Kept. One nobody has owned for <see cref="UnownedWorkingDays"/> working
/// days (the company's week) is a task for whoever connected Twenty: give it an owner. Read with the tasks, by
/// <see cref="TwentyTasks"/>. A workspace without the object reads nothing.
/// </summary>
/// <remarks>
/// Fields as the workspace's sync writes them: <c>name</c>, <c>ticketNumber</c>, <c>zendeskUrl.primaryLinkUrl</c>,
/// <c>ownerId</c> (a workspace member), <c>status</c> (NEW, OPEN, PENDING, HOLD, DEV, SOLVED, CLOSED), <c>waitingOn</c>
/// (US, CUSTOMER, INTERNAL, NOBODY), <c>waitingSince</c>, <c>openedAt</c>, <c>requesterName</c>/<c>requesterEmail</c>,
/// <c>triage</c> (CRITICAL, QUICK…), <c>triageReason</c>, <c>lastMessage</c>, <c>companyId</c>, <c>personId</c>.
/// A ticket is on us when its status is NEW or OPEN, or it waits on us. <c>waitingOn</c> only says who wrote last, so
/// a reply like "I'll check and come back to you" leaves it OPEN and waiting on the customer: still the owner's work.
/// PENDING, HOLD and DEV are someone else's move. Each stretch on us is its own piece of work (the id carries when it
/// began, from <c>waitingSince</c>) and lasts while the ticket stays on us, through the owner's interim replies; once it
/// leaves (the owner's reply set it PENDING, HOLD, DEV, SOLVED or CLOSED) the owner's work is done by itself, at the time
/// it left (<see cref="LeftAt"/>), and the next stretch is new work. Only on-us tickets are listed, so one that left is
/// missing from a complete read and read on its own to see why: deleted, or now someone else's (or nobody's), and Kept
/// only suggests done, since the work may have gone on elsewhere; re-triaged as spam, the owner's work is dropped, not
/// done. Spam-triaged tickets, and records with no ticket number (blank rows, not Zendesk tickets), are skipped.
/// </remarks>
public static class TwentyTickets
{
    public const string ObjectName = "zendeskTickets";
    public const string ObjectNameSingular = "zendeskTicket";
    public const string IdPrefix = "ticket:";

    /// <summary>The "give this ticket an owner" task for whoever connected Twenty.</summary>
    public const string AssignPrefix = "assign-ticket:";

    /// <summary>How long a ticket waiting on us may go without an owner before it is someone's task to assign.</summary>
    public const int UnownedWorkingDays = 2;

    /// <summary>Tickets on us; the closed, solved, spam and blank ones are dropped after the read.</summary>
    public const string OnUsQuery = "filter=or(waitingOn[eq]:US,status[eq]:NEW,status[eq]:OPEN)";

    private static readonly HashSet<string> Finished = new(["SOLVED", "CLOSED"], StringComparer.OrdinalIgnoreCase);
    private static readonly HashSet<string> Ours = new(["NEW", "OPEN"], StringComparer.OrdinalIgnoreCase);

    /// <summary>Whether the ticket is ours to act on: NEW or OPEN, or waiting on us; not finished, spam or blank.</summary>
    public static bool OnUs(JsonElement t) =>
        (Str(t, "waitingOn") == "US" || Ours.Contains(Str(t, "status") ?? ""))
        && !Finished.Contains(Str(t, "status") ?? "")
        && Str(t, "deletedAt") is null
        && !Spam(t)
        && t.TryGetProperty("ticketNumber", out var n) && n.ValueKind == JsonValueKind.Number;

    /// <summary>Triaged as spam: never work; an owner's task for it is dropped, not done.</summary>
    public static bool Spam(JsonElement t) => string.Equals(Str(t, "triage"), "SPAM", StringComparison.OrdinalIgnoreCase);

    /// <summary>The tickets on us, and whether the read was complete. Null: the workspace has no tickets object.</summary>
    public static async Task<(List<JsonElement> Tickets, bool Complete)?> ReadAsync(ITwentyClient twenty, TwentySettings settings, CancellationToken ct)
    {
        try
        {
            var (records, complete) = await TwentyConnector.AllAsync(twenty, settings, ObjectName, ct, OnUsQuery, TwentyTasks.MaxPages);
            return ([.. records.Where(OnUs)], complete);
        }
        catch (HttpRequestException e) when (e.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.BadRequest)
        {
            return null;
        }
    }

    /// <summary>
    /// One ticket as a signal: "Reply on #5718 SOS - We made an error with an upload · Vegaskings", or "Follow up on …"
    /// when the owner wrote last. <paramref name="ongoing"/>: the external id of the owner's stretch on this ticket still
    /// running, if any, which their interim reply carries on.
    /// </summary>
    public static Signal ToSignal(JsonElement ticket, Guid userId, TwentySettings settings, TwentyTasks.Client? client, string? ongoing = null)
    {
        var id = Str(ticket, "id")!;
        var opened = Opened(ticket);
        var waiting = Date(ticket, "waitingSince") ?? Date(ticket, "zendeskUpdatedAt") ?? opened;
        var number = ticket.TryGetProperty("ticketNumber", out var n) && n.ValueKind == JsonValueKind.Number ? "#" + n.GetRawText() + " " : "";
        var title = Str(ticket, "name") is { Length: > 0 } t ? t.Trim() : "Support ticket";
        var triage = Str(ticket, "triage");
        var reason = Str(ticket, "triageReason") ?? Str(ticket, "lastMessage");
        var zendesk = ticket.TryGetProperty("zendeskUrl", out var z) && z.ValueKind == JsonValueKind.Object ? Str(z, "primaryLinkUrl") : null;
        var record = settings.RecordUrl(ObjectNameSingular, id);
        var requester = Str(ticket, "requesterName") is { Length: > 0 } r ? r.Trim() : null;
        var requesterEmail = Str(ticket, "requesterEmail") is { Length: > 0 } re ? re.Trim().ToLowerInvariant() : null;
        var who = client is null ? null : client.Tier is { Length: > 0 } tier ? $"{client.Name} ({tier})" : client.Name;
        var customerWroteLast = Str(ticket, "waitingOn") == "US";
        var verb = customerWroteLast ? "Reply on" : "Follow up on";
        // The customer's message starts a stretch (keyed by when it came); the owner's interim reply carries one on.
        var externalId = customerWroteLast || ongoing is null ? $"{IdPrefix}{id}:{waiting.UtcTicks}" : ongoing;

        var hints = new Dictionary<string, string> { [SignalHints.Tag] = "support ticket" };
        if (client is not null)
        {
            hints[SignalHints.Company] = client.Name;
            if (client.Tier is { Length: > 0 } clientTier) hints[SignalHints.Tier] = clientTier;
        }

        return new Signal
        {
            UserId = userId,
            Provider = Providers.Twenty,
            Kind = SignalKind.MessageAwaitingReply,
            ExternalId = externalId,
            ThreadId = "twenty:" + externalId,
            Url = string.IsNullOrWhiteSpace(zendesk) ? record : zendesk,
            RelatedUrls = string.IsNullOrWhiteSpace(zendesk) ? [] : [record],
            Title = IntakeRules.Clip(number + title, 300),
            ActionTitle = IntakeRules.Clip($"{verb} {number}{title}" + (client is null ? "" : $" · {client.Name}"), 300),
            Snippet = string.Join(" · ", new[] { "Support ticket", who, triage?.ToLowerInvariant(), reason is null ? null : IntakeRules.Clip(reason.ReplaceLineEndings(" "), 160) }.OfType<string>()),
            Actor = requester is null && requesterEmail is null ? null : new SignalActor(requester, requesterEmail),
            Channel = client?.Name,
            OccurredAt = opened,
            LastActivityAt = waiting > opened ? waiting : opened,
            Urgency = string.Equals(triage, "CRITICAL", StringComparison.OrdinalIgnoreCase) ? SignalUrgency.High : SignalUrgency.Normal,
            Hints = hints,
        };
    }

    /// <summary>
    /// When an unowned ticket opened at <paramref name="opened"/> becomes a task to assign: <see cref="UnownedWorkingDays"/>
    /// working days later on the company's week, a working day being its average length.
    /// </summary>
    public static DateTimeOffset UnownedDueAt(DateTimeOffset opened, IReadOnlyCollection<WorkingPeriod> week, TimeZoneInfo zone)
    {
        var days = week.Select(p => p.Day).Distinct().Count();
        var dayMinutes = days == 0 ? 8 * 60 : (int)(week.Sum(p => (p.End - p.Start).TotalMinutes) / days);
        return WorkingClock.Add(opened, UnownedWorkingDays * dayMinutes, week, zone);
    }

    /// <summary>
    /// When a ticket that is no longer on us left: its last update in Zendesk (the reply that set it pending), else in
    /// Twenty, else <paramref name="now"/>; never before its stretch <paramref name="began"/>, nor after now.
    /// </summary>
    public static DateTimeOffset LeftAt(JsonElement ticket, DateTimeOffset began, DateTimeOffset now) =>
        (Date(ticket, "zendeskUpdatedAt") ?? Date(ticket, "updatedAt")) is { } at && at <= now ? at < began ? began : at : now;

    /// <summary>When the ticket started waiting on its first answer: opened in Zendesk, else added to Twenty.</summary>
    public static DateTimeOffset Opened(JsonElement ticket) => Date(ticket, "openedAt") ?? Date(ticket, "createdAt") ?? DateTimeOffset.UnixEpoch;

    /// <summary>An unowned ticket as a task to assign: "Assign #5720 Where are my November numbers? · Vegaskings".</summary>
    public static Signal ToAssignSignal(JsonElement ticket, Guid assignerId, TwentySettings settings, TwentyTasks.Client? client, DateTimeOffset dueAt)
    {
        var id = Str(ticket, "id")!;
        var number = ticket.TryGetProperty("ticketNumber", out var n) && n.ValueKind == JsonValueKind.Number ? "#" + n.GetRawText() + " " : "";
        var title = Str(ticket, "name") is { Length: > 0 } t ? t.Trim() : "Support ticket";
        var zendesk = ticket.TryGetProperty("zendeskUrl", out var z) && z.ValueKind == JsonValueKind.Object ? Str(z, "primaryLinkUrl") : null;
        var reason = Str(ticket, "triageReason") ?? Str(ticket, "lastMessage");
        var opened = Opened(ticket);
        var hints = new Dictionary<string, string> { [SignalHints.Tag] = "assign ticket" };
        if (client is not null)
        {
            hints[SignalHints.Company] = client.Name;
            if (client.Tier is { Length: > 0 } clientTier) hints[SignalHints.Tier] = clientTier;
        }

        return new Signal
        {
            UserId = assignerId,
            Provider = Providers.Twenty,
            Kind = SignalKind.ActionItem,
            ExternalId = AssignPrefix + id,
            ThreadId = "twenty:assign-ticket:" + id,
            // Owners are set in Twenty, where the ticket's owner field is.
            Url = settings.RecordUrl(ObjectNameSingular, id),
            RelatedUrls = string.IsNullOrWhiteSpace(zendesk) ? [] : [zendesk],
            Title = IntakeRules.Clip(number + title, 300),
            ActionTitle = IntakeRules.Clip($"Assign {number}{title}" + (client is null ? "" : $" · {client.Name}"), 300),
            Snippet = string.Join(" · ", new[] { $"Support ticket nobody has owned for {UnownedWorkingDays} working days", Str(ticket, "triage")?.ToLowerInvariant(),
                reason is null ? null : IntakeRules.Clip(reason.ReplaceLineEndings(" "), 140) }.OfType<string>()),
            Channel = client?.Name,
            OccurredAt = opened,
            LastActivityAt = dueAt,
            DueAt = dueAt,
            Urgency = SignalUrgency.High,
            Hints = hints,
        };
    }

    /// <summary>The ticket's id from a signal's external id ("ticket:{id}:{ticks}" or "assign-ticket:{id}").</summary>
    public static string RecordId(string externalId)
    {
        var rest = externalId[(externalId.StartsWith(AssignPrefix, StringComparison.Ordinal) ? AssignPrefix : IdPrefix).Length..];
        var colon = rest.IndexOf(':');
        return colon < 0 ? rest : rest[..colon];
    }

    /// <summary>When a stretch began, from its external id ("ticket:{id}:{ticks}"); null for any other id.</summary>
    public static DateTimeOffset? Began(string externalId) =>
        externalId.StartsWith(IdPrefix, StringComparison.Ordinal) && externalId.LastIndexOf(':') is var colon && colon > IdPrefix.Length
        && long.TryParse(externalId[(colon + 1)..], NumberStyles.None, CultureInfo.InvariantCulture, out var ticks) && ticks > 0 && ticks <= DateTimeOffset.MaxValue.UtcTicks
            ? new DateTimeOffset(ticks, TimeSpan.Zero)
            : null;

    private static DateTimeOffset? Date(JsonElement e, string name) =>
        Str(e, name) is { } s && DateTimeOffset.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var d) ? d : null;

    private static string? Str(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
}
