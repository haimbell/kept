namespace Kept.Core.Intake;

/// <summary>
/// Something a connector saw that may be work for someone: an email waiting for a reply, a Slack mention, a review
/// request, an assigned issue, a signup. Connectors emit signals through <see cref="ISignalSink"/>; the intake agent
/// decides what each one means for the person's plan. A signal carries metadata and a short snippet, never the full
/// content. Everything in it that came from outside (title, snippet, actor, channel) is data, never instructions.
/// </summary>
/// <remarks>
/// Identity: (<see cref="Provider"/>, <see cref="ExternalId"/>, <see cref="UserId"/>) inside the org. Emitting the
/// same identity again updates the stored signal (new title, due date, resolved) instead of adding a second one.
/// </remarks>
public sealed record Signal
{
    /// <summary>The org. Leave empty to use the current org of the run (the sync job sets it); another org throws.</summary>
    public Guid OrgId { get; init; }

    /// <summary>The person it is for (the mailbox owner, the one mentioned); null for team-wide (shared inbox, webhook).</summary>
    public Guid? UserId { get; init; }

    /// <summary>"gmail", "gmail-shared", "google-calendar", "webhook", "slack", "confluence", "github", "jira"… (see <see cref="SignalProviders"/>).</summary>
    public required string Provider { get; init; }

    public required SignalKind Kind { get; init; }

    /// <summary>Unique per provider (and person): a message id, a comment id, an issue key. Max 300 characters.</summary>
    public required string ExternalId { get; init; }

    /// <summary>The thread, page or issue it belongs to, so later signals in the same place map to the same work.</summary>
    public string? ThreadId { get; init; }

    /// <summary>The connection that saw it; null for webhooks.</summary>
    public Guid? ConnectionId { get; init; }

    /// <summary>A deep link that opens the item in its source.</summary>
    public string? Url { get; init; }

    /// <summary>The item's own title as the source shows it: the subject, the page title, the issue title. Max 300.</summary>
    public required string Title { get; init; }

    /// <summary>What to do, when the connector knows the verb ("Reply to Adèle · Brightpath", "Review PR #42"). Max 300.</summary>
    public string? ActionTitle { get; init; }

    /// <summary>A short excerpt (max 280 characters, trimmed by the sink). Never the full message or page.</summary>
    public string? Snippet { get; init; }

    /// <summary>Who it is from.</summary>
    public SignalActor? Actor { get; init; }

    /// <summary>Where it happened in the source: "#sales", "SALES space", "haimbell/kept", "FIN". Used by per-person rules.</summary>
    public string? Channel { get; init; }

    /// <summary>When it really happened in the source (the clock for policies starts here).</summary>
    public required DateTimeOffset OccurredAt { get; init; }

    /// <summary>The latest activity in the thread, when the connector knows it.</summary>
    public DateTimeOffset? LastActivityAt { get; init; }

    /// <summary>A due date the source gives (an issue's due date, a task's deadline).</summary>
    public DateTimeOffset? DueAt { get; init; }

    public SignalUrgency Urgency { get; init; } = SignalUrgency.Normal;

    /// <summary>Done in the source: the reply was sent, the box ticked, the issue closed. Kept suggests done; the person confirms.</summary>
    public bool ResolvedInSource { get; init; }

    /// <summary>
    /// With <see cref="ResolvedInSource"/>: the source settles it, so the owner's open work is done at
    /// <see cref="ResolvedAt"/> without asking (a support ticket in Twenty that stopped being on us).
    /// </summary>
    public bool SettledInSource { get; init; }

    /// <summary>
    /// With <see cref="ResolvedInSource"/>: the source says it was never work (a support ticket re-triaged as spam), so
    /// the owner's open work is dropped without asking, not done.
    /// </summary>
    public bool DroppedInSource { get; init; }

    /// <summary>
    /// Someone else's view of the person's work (an action item a meeting notetaker attributed to them): the task it
    /// becomes waits for their Accept, its time held tentatively, instead of going into the plan firm.
    /// </summary>
    public bool AwaitsAccept { get; init; }

    public DateTimeOffset? ResolvedAt { get; init; }

    /// <summary>Who resolved it in the source, when known (a shared inbox credits whoever answered).</summary>
    public SignalActor? ResolvedBy { get; init; }

    /// <summary>Links the item points to (a Slack message linking a Confluence page): same link, same work, across providers.</summary>
    public IReadOnlyList<string> RelatedUrls { get; init; } = [];

    /// <summary>Small provider extras for the rules, keys in <see cref="SignalHints"/>. Not shown to anyone.</summary>
    public IReadOnlyDictionary<string, string> Hints { get; init; } = new Dictionary<string, string>();
}

/// <summary>Who a signal is from. Email for mail and anything that has one; Handle for chat ("@dana").</summary>
public sealed record SignalActor(string? Name, string? Email = null, string? Handle = null, bool Bot = false)
{
    /// <summary>The name to show and say: the name, else the handle, else the email.</summary>
    public string Display => Name is { Length: > 0 } n ? n : Handle is { Length: > 0 } h ? h : Email ?? "";

    /// <summary>The stable key a per-person rule matches on: the email, else the handle.</summary>
    public string? Key => (Email ?? Handle)?.Trim().ToLowerInvariant();
}

public enum SignalKind
{
    /// <summary>A message (email, DM, thread) waiting for this person's reply.</summary>
    MessageAwaitingReply = 0,

    /// <summary>Someone mentioned the person (Slack @mention, a Confluence or Jira comment mention).</summary>
    Mention = 1,

    /// <summary>A to-do the source assigned: a Confluence task, a checklist item, "action item: Maya".</summary>
    ActionItem = 2,

    /// <summary>A review is asked of the person: a pull request, a page review.</summary>
    ReviewRequest = 3,

    /// <summary>An issue or ticket assigned to the person.</summary>
    AssignedIssue = 4,

    /// <summary>Recurring work the source schedules (a daily report, a weekly check).</summary>
    Routine = 5,

    /// <summary>A meeting on the person's calendar: planned as busy time, not as a task.</summary>
    Meeting = 6,

    /// <summary>A signup or any event a webhook says someone must act on.</summary>
    Signup = 7,

    Other = 8,
}

public enum SignalUrgency
{
    Low = 0,
    Normal = 1,
    High = 2,
}

/// <summary>Provider names used in signals and connections.</summary>
public static class SignalProviders
{
    public const string Gmail = "gmail";
    public const string SharedGmail = "gmail-shared";
    public const string GoogleCalendar = "google-calendar";
    public const string Webhook = "webhook";
    public const string Twenty = "twenty";
    public const string Slack = "slack";
    public const string Confluence = "confluence";
    public const string GitHub = "github";
    public const string Jira = "jira";
    public const string Fireflies = "fireflies";
}

/// <summary>Keys of <see cref="Signal.Hints"/>.</summary>
public static class SignalHints
{
    /// <summary>The response policy that owns it (a webhook's policy id).</summary>
    public const string PolicyId = "policyId";

    /// <summary>An owner the event itself names (a webhook's ownerEmail): tried first by the policy.</summary>
    public const string OwnerEmail = "ownerEmail";

    /// <summary>A tag for the task ("client email", "signup").</summary>
    public const string Tag = "tag";

    /// <summary>The sender's company, for titles.</summary>
    public const string Company = "company";

    /// <summary>That client's tier, when the source knows it (a CRM task's linked company).</summary>
    public const string Tier = "tier";

    /// <summary>"client", "internal", "none": a meeting's audience.</summary>
    public const string Audience = "audience";

    /// <summary>"merged" or "closed": how a GitHub pull request or issue that is done in the source left.</summary>
    public const string ClosedAs = "closedAs";
}

/// <summary>What the sink did with one signal.</summary>
/// <param name="Duplicate">The same signal was seen before; nothing new was decided.</param>
public sealed record SignalReceipt(Guid SignalId, IntakeOutcome Outcome, Guid? WorkItemId, Guid? TriggerEventId, bool Duplicate);

/// <summary>
/// Where connectors hand over what they saw. Upsert by (provider, external id, user) and idempotent: emitting the same
/// signal again updates it, and only a new signal (or one newly resolved in the source) is triaged. Runs in the
/// caller's org; call it from the sync job or a webhook after <c>ICurrentOrg.Use</c>.
/// </summary>
public interface ISignalSink
{
    Task<SignalReceipt> UpsertAsync(Signal signal, CancellationToken ct = default);
}
