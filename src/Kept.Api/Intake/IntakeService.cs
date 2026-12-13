using System.Text.Json;
using Kept.Api.Sources;
using Kept.Api.Sources.Policies;
using Kept.Core.Alerts;
using Kept.Core.Integrations;
using Kept.Core.Intake;
using Kept.Core.Planning;
using Kept.Core.Policies;
using Kept.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Kept.Api.Intake;

/// <summary>
/// The signal sink and the intake agent. A signal is stored once per (provider, external id, person) and triaged once:
/// <list type="number">
/// <item>Already done in the source on first sight: linked to its work if Kept has it, else ignored.</item>
/// <item>A meeting: it is on the calendar, planned as busy time.</item>
/// <item>A response policy (a webhook's, or a client email's): the policy owns the deadline and the owner.</item>
/// <item>Noise: bots, no-reply senders, the person's own messages, old history.</item>
/// <item>The person's own rules from feedback ("ignore mentions in #random").</item>
/// <item>The same work: the same thread, or a link to a source of open work (across providers).</item>
/// <item>The AI, through the metered gateway: needs action? effort, block, deadline, context, title, same work as another task?</item>
/// <item>No AI: the rules-only defaults still plan it.</item>
/// </list>
/// A new task replans the owner's day (interrupt), as policy triggers do. Every decision keeps a one-line reason.
/// </summary>
public sealed class IntakeService(
    KeptDbContext db,
    TriggerService triggers,
    PolicyPeople people,
    IntakeAi ai,
    TimeProvider clock) : ISignalSink
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>Off only for seeding, which runs in its own transaction.</summary>
    public bool Replan { get; set; } = true;

    public async Task<SignalReceipt> UpsertAsync(Signal signal, CancellationToken ct = default)
    {
        Validate(signal);
        var now = clock.GetUtcNow();
        var row = await FindAsync(signal, ct);
        if (row is null)
        {
            row = new IncomingSignal
            {
                UserId = signal.UserId,
                Provider = signal.Provider,
                ExternalId = signal.ExternalId,
                ConnectionId = signal.ConnectionId,
                Title = "",
                ReceivedAt = now,
            };
            Apply(row, signal, now);
            db.IncomingSignals.Add(row);
            try
            {
                await db.SaveChangesAsync(ct);
            }
            catch (DbUpdateException e) when (e.InnerException is Npgsql.PostgresException { SqlState: "23505" })
            {
                // Another sync stored the same signal first: treat this one as a repeat.
                db.Entry(row).State = EntityState.Detached;
                row = await FindAsync(signal, ct) ?? throw new InvalidOperationException("The signal vanished.", e);
                return await RepeatAsync(row, signal, now, ct);
            }

            await TriageAsync(row, signal, ct);
            await db.SaveChangesAsync(ct);
            return new SignalReceipt(row.Id, row.Outcome, row.WorkItemId, row.TriggerEventId, false);
        }

        return await RepeatAsync(row, signal, now, ct);
    }

    private Task<IncomingSignal?> FindAsync(Signal s, CancellationToken ct) =>
        db.IncomingSignals.FirstOrDefaultAsync(x => x.Provider == s.Provider && x.ExternalId == s.ExternalId && x.UserId == s.UserId, ct);

    /// <summary>The same signal again: keep it current, triage it if it never was, and react when it becomes done in the source.</summary>
    private async Task<SignalReceipt> RepeatAsync(IncomingSignal row, Signal signal, DateTimeOffset now, CancellationToken ct)
    {
        var wasResolved = row.ResolvedInSource;
        await PreferWorkAccountAsync(row, signal, ct);
        Apply(row, signal, now);
        if (row.Outcome == IntakeOutcome.Pending)
        {
            await TriageAsync(row, signal, ct);
        }
        else if (signal.ResolvedInSource && (!wasResolved || (signal.SettledInSource && row.SuggestDone)))
        {
            // Newly done in the source; or Kept only suggested it and the source now settles it (GitHub's finished work, #192).
            await ResolvedAsync(row, signal, ct);
        }
        else if (!signal.ResolvedInSource && row.TriggerEventId is not null && Providers.IsMailbox(row.Provider))
        {
            // A thread still waiting: the policy path keeps its thread link current (the latest inbound message).
            await triggers.RaiseAsync(ToTrigger(signal, policy: null, namedOwner: null, await IsPrivateAsync(signal.ConnectionId, ct)), Replan, ct);
        }

        await db.SaveChangesAsync(ct);
        return new SignalReceipt(row.Id, row.Outcome, row.WorkItemId, row.TriggerEventId, true);
    }

    /// <summary>
    /// The same message in two of the person's accounts (a work mailbox forwarding to a personal one, or the other way):
    /// one signal, and the work account's view of it wins, so work never turns private just because a copy landed there.
    /// </summary>
    private async Task PreferWorkAccountAsync(IncomingSignal row, Signal signal, CancellationToken ct)
    {
        if (signal.ConnectionId is not { } incoming || incoming == row.ConnectionId || row.ConnectionId is not { } current)
        {
            return;
        }

        if (!await IsPrivateAsync(current, ct) || await IsPrivateAsync(incoming, ct))
        {
            return;
        }

        row.ConnectionId = incoming;
        if (row.Outcome == IntakeOutcome.Created && row.WorkItemId is { } id && await db.WorkItems.SingleOrDefaultAsync(w => w.Id == id, ct) is { Private: true } item)
        {
            item.Private = false;
        }
    }

    /// <summary>Whether the connection is one its owner marked Private.</summary>
    private async Task<bool> IsPrivateAsync(Guid? connectionId, CancellationToken ct) =>
        connectionId is { } id && await db.Connections.AnyAsync(c => c.Id == id && c.Private, ct);

    private static void Validate(Signal s)
    {
        if (string.IsNullOrWhiteSpace(s.Provider) || s.Provider.Length > 40)
        {
            throw new ArgumentException("A signal needs its provider (max 40 characters).", nameof(s));
        }

        if (string.IsNullOrWhiteSpace(s.ExternalId) || s.ExternalId.Length > 300)
        {
            throw new ArgumentException("A signal needs its external id (max 300 characters).", nameof(s));
        }
    }

    private void Apply(IncomingSignal row, Signal s, DateTimeOffset now)
    {
        if (s.OrgId != Guid.Empty && s.OrgId != db.CurrentOrgId)
        {
            throw new InvalidOperationException("A signal for another organisation.");
        }

        row.Kind = s.Kind;
        row.ThreadId = Clip(s.ThreadId, 300);
        row.Url = SafeUrl(s.Url);
        row.Title = Clip(s.Title, IncomingSignal.MaxTitle) ?? "";
        row.ActionTitle = Clip(s.ActionTitle, IncomingSignal.MaxTitle);
        row.Snippet = Clip(s.Snippet?.ReplaceLineEndings(" "), IncomingSignal.MaxSnippet);
        row.ActorName = Clip(s.Actor?.Display, 200);
        row.ActorKey = Clip(s.Actor?.Key, 320);
        row.ActorBot = s.Actor?.Bot ?? false;
        row.Channel = Clip(s.Channel, 200);
        row.OccurredAt = s.OccurredAt;
        row.LastActivityAt = s.LastActivityAt;
        row.DueAt = s.DueAt;
        row.Urgency = s.Urgency;
        row.RelatedUrls = [.. s.RelatedUrls.Select(SafeUrl).OfType<string>().Distinct().Take(20)];
        var hints = JsonSerializer.Serialize(s.Hints, Json);
        row.HintsJson = hints.Length <= 4000 ? hints : null;
        if (s.ResolvedInSource)
        {
            row.ResolvedInSource = true;
            row.ResolvedAt ??= s.ResolvedAt ?? now;
        }

        row.UpdatedAt = now;
    }

    // ---------- Triage ----------

    private sealed record Person(Guid Id, string Language, string? Email);

    private async Task TriageAsync(IncomingSignal row, Signal s, CancellationToken ct)
    {
        var person = row.UserId is { } uid
            ? await db.Users.AsNoTracking().Where(u => u.Id == uid).Select(u => new Person(u.Id, u.Language, u.Email)).SingleOrDefaultAsync(ct)
            : null;
        var language = person?.Language
                       ?? await db.Organisations.Where(o => o.Id == db.CurrentOrgId).Select(o => o.DefaultLanguage).SingleOrDefaultAsync(ct)
                       ?? "en";
        var now = clock.GetUtcNow();

        // 1. Done in the source before Kept ever saw it open.
        if (s.ResolvedInSource)
        {
            var known = await ExistingWorkAsync(row, s, ct);
            if (known is not null)
            {
                Decide(row, IntakeOutcome.Linked, IntakeDecider.Rule, "already-done", "Done in the source for work Kept already had", known.Id);
                await AddSourceAsync(known.Id, row, ct);
                await ResolvedAsync(row, s, ct);
                return;
            }

            Decide(row, IntakeOutcome.Ignored, IntakeDecider.Rule, "noise:resolved", $"Already handled in {IntakeRules.ProviderName(s.Provider)}");
            return;
        }

        // 2. Meetings are busy time on the calendar, not tasks.
        if (s.Kind == SignalKind.Meeting)
        {
            var client = s.Hints.TryGetValue(SignalHints.Audience, out var a) && a == "client";
            Decide(row, IntakeOutcome.Calendar, IntakeDecider.Rule, "meeting",
                language == "he"
                    ? client ? "פגישה עם לקוח ביומן: מתוכננת כזמן תפוס, עם הכנה" : "פגישה ביומן: מתוכננת כזמן תפוס"
                    : client ? "Client meeting on your calendar: planned as busy time, with prep" : "Meeting on your calendar: planned as busy time");
            return;
        }

        // 3. Response policies own the deadline and the owner.
        if (await PolicyAsync(row, s, language, ct))
        {
            return;
        }

        // 4. Noise.
        var selfKeys = person is null ? [] : await SelfKeysAsync(person, s.Provider, ct);
        if (IntakeRules.Noise(s, now, selfKeys) is { } noise)
        {
            Decide(row, IntakeOutcome.Ignored, IntakeDecider.Rule, noise.Rule, noise.Reason);
            return;
        }

        // 5. The person's own rules.
        var later = false;
        if (person is not null)
        {
            var rules = await db.IntakeRules.AsNoTracking().Where(r => r.UserId == person.Id && r.Provider == s.Provider).ToListAsync(ct);
            if (IntakeRules.Match(rules, s) is { } rule)
            {
                if (rule.Action == IntakeRuleAction.Ignore)
                {
                    Decide(row, IntakeOutcome.Ignored, IntakeDecider.PersonRule, $"rule:{rule.Id}", $"Your rule: {rule.Description}");
                    return;
                }

                later = true;
                row.Rule = $"rule:{rule.Id}";
            }
        }

        // 6. The same work, by thread or by link.
        var candidates = await CandidatesAsync(row.UserId, ct);
        if (IntakeRules.SameThread(s, candidates) is { } thread)
        {
            Decide(row, IntakeOutcome.Linked, IntakeDecider.Rule, "same-thread", $"Same thread as “{IntakeRules.Clip(thread.Title, 80)}”", thread.WorkItemId);
            await AddSourceAsync(thread.WorkItemId, row, ct);
            return;
        }

        if (IntakeRules.SameLink(s, candidates) is { } link)
        {
            Decide(row, IntakeOutcome.Linked, IntakeDecider.Rule, "same-link", $"Points to the same item as “{IntakeRules.Clip(link.Title, 80)}”", link.WorkItemId);
            await AddSourceAsync(link.WorkItemId, row, ct);
            return;
        }

        // Team-wide work without a policy has no owner to plan it for.
        if (person is null)
        {
            Decide(row, IntakeOutcome.Ignored, IntakeDecider.Rule, "no-owner", "Team-wide and no response policy owns it; add a policy to plan these");
            return;
        }

        // 7. The AI, else 8. the rules-only defaults.
        var defaults = IntakeRules.Defaults(s.Kind, s.Urgency, s.DueAt);
        var decision = await ai.DecideAsync(row, s, person.Id, language, candidates, ct);
        if (decision is { Reply: { } reply })
        {
            row.Model = decision.Model;
            if (!reply.NeedsAction)
            {
                Decide(row, IntakeOutcome.Ignored, IntakeDecider.Ai, row.Rule, reply.Why ?? "No action needed from you");
                return;
            }

            if (reply.SameAsWorkItemId is { } same && candidates.FirstOrDefault(c => c.WorkItemId == same) is { } match)
            {
                Decide(row, IntakeOutcome.Linked, IntakeDecider.Ai, row.Rule, reply.Why ?? $"Same work as “{IntakeRules.Clip(match.Title, 80)}”", match.WorkItemId);
                await AddSourceAsync(match.WorkItemId, row, ct);
                return;
            }

            var due = s.DueAt ?? (reply.DueAt is { } d && d > now ? d : null);
            var planned = IntakeRules.Defaults(s.Kind, reply.Urgency ?? s.Urgency, due);
            planned = planned with
            {
                EffortMinutes = reply.EffortMinutes ?? planned.EffortMinutes,
                MinBlockMinutes = Math.Min(reply.MinBlockMinutes ?? planned.MinBlockMinutes, reply.EffortMinutes ?? planned.EffortMinutes),
            };
            if (later)
            {
                planned = IntakeRules.Later(planned);
            }

            var contextId = reply.Context is { } name
                ? await db.Contexts.Where(c => c.Name.ToLower() == name.ToLower()).Select(c => (Guid?)c.Id).FirstOrDefaultAsync(ct)
                : null;
            row.Context = contextId is null ? null : reply.Context;
            if (!later && await SlackPolicyAsync(row, s, language, reply.Title, planned.EffortMinutes, IntakeDecider.Ai, reply.Why, ct))
            {
                return;
            }

            await CreateAsync(row, s, person.Id, reply.Title ?? s.ActionTitle ?? s.Title, planned, due, contextId, IntakeDecider.Ai,
                reply.Why ?? IntakeRules.Reason(language, s, planned.EffortMinutes), ct);
            return;
        }

        if (later)
        {
            defaults = IntakeRules.Later(defaults);
        }
        else if (await SlackPolicyAsync(row, s, language, null, defaults.EffortMinutes, IntakeDecider.Fallback, null, ct))
        {
            return;
        }

        var why = IntakeRules.Reason(language, s, defaults.EffortMinutes, later ? (language == "he" ? "לפי הכלל שלך: כשיש מקום" : "your rule: when there is room") : null);
        await CreateAsync(row, s, person.Id, s.ActionTitle ?? s.Title, defaults, s.DueAt, null, IntakeDecider.Fallback, why, ct);
    }

    private void Decide(IncomingSignal row, IntakeOutcome outcome, IntakeDecider by, string? rule, string reason, Guid? workItemId = null)
    {
        row.Outcome = outcome;
        row.DecidedBy = by;
        row.Rule = rule;
        row.Reason = IntakeRules.Clip(reason, IncomingSignal.MaxReason);
        row.WorkItemId = workItemId ?? row.WorkItemId;
        row.DecidedAt = clock.GetUtcNow();
    }

    private async Task CreateAsync(IncomingSignal row, Signal s, Guid ownerId, string title, WorkDefaults plan, DateTimeOffset? due, Guid? contextId,
        IntakeDecider by, string reason, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var item = new WorkItem
        {
            OwnerId = ownerId,
            CreatedById = ownerId,
            Title = IntakeRules.Clip(title, 300),
            TimeClass = plan.TimeClass,
            Horizon = plan.Horizon,
            Rank = plan.Rank,
            HintEffortSeconds = plan.EffortMinutes * 60,
            MinBlockMinutes = Math.Clamp(plan.MinBlockMinutes, 1, 480),
            Splittable = plan.Splittable,
            ContextId = contextId,
            DeadlineAt = due,
            Tags = [IntakeRules.ProviderName(s.Provider).ToLowerInvariant()],
            SourceUrl = row.Url,
            // Seen through a Private account (a personal Gmail): the owner's alone.
            Private = await IsPrivateAsync(row.ConnectionId, ct),
            // A meeting's action item: the source's guess at who does it, so the owner accepts it first (time held tentatively).
            AwaitsAccept = s.AwaitsAccept,
            CreatedAt = now,
            UpdatedAt = now,
        };
        db.WorkItems.Add(item);
        db.PlanEvents.Add(new PlanEvent { WorkItemId = item.Id, UserId = ownerId, Kind = PlanEventKind.Created, Reason = IntakeRules.Clip("Intake: " + reason, 500), At = now });
        row.EffortMinutes = plan.EffortMinutes;
        row.MinBlockMinutes = item.MinBlockMinutes;
        Decide(row, IntakeOutcome.Created, by, row.Rule, reason, item.Id);
        await AddSourceAsync(item.Id, row, ct);
        await db.SaveChangesAsync(ct);
        if (Replan)
        {
            await triggers.ReplanAsync(ownerId, item.Id, ct);
        }
    }

    // ---------- Response policies ----------

    /// <summary>Hands a webhook's or a mailbox's signal to the response policies. True when a policy decided.</summary>
    private async Task<bool> PolicyAsync(IncomingSignal row, Signal s, string language, CancellationToken ct)
    {
        ResponsePolicy? policy = null;
        var hinted = s.Hints.TryGetValue(SignalHints.PolicyId, out var pid) && Guid.TryParse(pid, out _);
        if (hinted)
        {
            var id = Guid.Parse(pid!);
            policy = await db.ResponsePolicies.AsNoTracking().SingleOrDefaultAsync(p => p.Id == id && p.Status == PolicyStatus.On, ct);
            if (policy is null)
            {
                Decide(row, IntakeOutcome.Ignored, IntakeDecider.Policy, "policy-off", "Its response policy is off");
                return true;
            }
        }
        else if (!Providers.IsMailbox(s.Provider))
        {
            return false;
        }

        Guid? named = null;
        if (s.Hints.TryGetValue(SignalHints.OwnerEmail, out var ownerEmail) && ownerEmail.Length > 0)
        {
            var normalized = ownerEmail.Trim().ToUpperInvariant();
            named = await db.Users.Where(u => u.OrgId == db.CurrentOrgId && u.NormalizedEmail == normalized).Select(u => (Guid?)u.Id).SingleOrDefaultAsync(ct);
        }

        return await RaiseAsync(row, s, policy, named, language, ct);
    }

    /// <summary>
    /// A Slack direct message or mention that needs the person's action (the AI or the rules said so) gets the deadline
    /// of the Slack response policy that is on, if any; the title and effort stay what intake decided.
    /// </summary>
    private async Task<bool> SlackPolicyAsync(IncomingSignal row, Signal s, string language, string? title, int effortMinutes, IntakeDecider decider, string? why, CancellationToken ct)
    {
        if (s.Provider != SignalProviders.Slack || row.UserId is null || s.Kind is not (SignalKind.Mention or SignalKind.MessageAwaitingReply))
        {
            return false;
        }

        var policy = await db.ResponsePolicies.AsNoTracking().Where(p => p.Source == TriggerSource.Slack && p.Status == PolicyStatus.On)
            .OrderBy(p => p.TargetMinutes).ThenBy(p => p.CreatedAt).FirstOrDefaultAsync(ct);
        return policy is not null && await RaiseAsync(row, s, policy, null, language, ct, title, effortMinutes, decider, why);
    }

    private async Task<bool> RaiseAsync(IncomingSignal row, Signal s, ResponsePolicy? policy, Guid? named, string language, CancellationToken ct,
        string? title = null, int? effortMinutes = null, IntakeDecider decider = IntakeDecider.Policy, string? why = null)
    {
        var trigger = ToTrigger(s, policy, named, await IsPrivateAsync(s.ConnectionId, ct));
        if (title is not null || effortMinutes is not null)
        {
            trigger = trigger with { Title = title ?? trigger.Title, EffortSeconds = effortMinutes * 60 };
        }

        var outcome = await triggers.RaiseAsync(trigger, Replan, ct);
        if (outcome is null)
        {
            // No policy for this sender: the rest of intake decides.
            return false;
        }

        var task = outcome.Task;
        var policyName = await db.ResponsePolicies.Where(p => p.Id == outcome.Trigger.PolicyId).Select(p => p.Name).SingleOrDefaultAsync(ct);
        var effort = (int)Math.Round((task?.EffectiveEffortSeconds ?? 1200) / 60.0);
        var owner = task?.OwnerId is null ? (language == "he" ? "משימה פתוחה לכל מי שיש לו מקום" : "an open mission anyone with room can claim")
            : task.OwnerId == row.UserId ? null
            : language == "he" ? "הוקצתה לבעלים לפי המדיניות" : "assigned to its owner by the policy";
        var extra = string.Join("; ", new[] { language == "he" ? $"מדיניות תגובה: {policyName}" : $"response policy: {policyName}", owner }.OfType<string>());
        Decide(row, outcome.Created ? IntakeOutcome.Created : IntakeOutcome.Linked, decider, "policy",
            why is null ? IntakeRules.Reason(language, s, effort, extra) : $"{why}; {extra}", task?.Id);
        row.TriggerEventId = outcome.Trigger.Id;
        row.EffortMinutes = effort;
        if (task is not null)
        {
            await AddSourceAsync(task.Id, row, ct);
        }

        return true;
    }

    /// <summary>The response-policy trigger for a signal: the clock starts when it happened; mail keeps its thread link.</summary>
    /// <param name="isPrivate">Seen through a Private account: the task stays with its recipient and the policy tells nobody else.</param>
    private static TriggerInput ToTrigger(Signal s, ResponsePolicy? policy, Guid? namedOwner, bool isPrivate)
    {
        var source = s.Provider switch
        {
            Providers.Gmail => TriggerSource.Mailbox,
            Providers.SharedGmail => TriggerSource.SharedInbox,
            SignalProviders.Slack => TriggerSource.Slack,
            _ => TriggerSource.Webhook,
        };
        var mail = source is TriggerSource.Mailbox or TriggerSource.SharedInbox;
        return new TriggerInput
        {
            Source = source,
            ExternalId = TriggerKey(s),
            OccurredAt = s.OccurredAt,
            Title = s.ActionTitle ?? s.Title,
            Summary = s.Snippet ?? s.Title,
            Url = s.Url,
            SenderEmail = s.Actor?.Email,
            RecipientUserId = s.UserId,
            Policy = policy,
            NamedOwnerId = namedOwner,
            Tag = s.Hints.TryGetValue(SignalHints.Tag, out var tag) ? tag : null,
            Private = isPrivate && s.UserId is not null,
            Thread = mail && s.ConnectionId is { } connection && s.ThreadId is { } thread && s.Actor?.Email is { } sender
                ? new MailThreadLink(connection, s.UserId, thread, sender, s.Actor.Name, s.Title, s.LastActivityAt ?? s.OccurredAt)
                : null,
        };
    }

    /// <summary>
    /// The trigger's id. A Slack message is one trigger per person it waits on: a mention of three people, or a group
    /// DM, gives each of them their own task and clock (each person's own Slack connection reports it to them), so the
    /// id carries the person. Mail keeps the Message-ID alone: one thread in a shared inbox and a Cc is one trigger.
    /// </summary>
    internal static string TriggerKey(Signal s) =>
        s.Provider == SignalProviders.Slack && s.UserId is { } user ? $"{s.ExternalId}#{user:N}" : s.ExternalId;

    // ---------- Done in the source ----------

    /// <summary>
    /// The source says it is done: Kept suggests done and the owner confirms. For a response-policy task the mail thread
    /// records the reply (the existing done suggestion); the owner and whoever replied are told. When the source settles
    /// it (<see cref="Signal.SettledInSource"/>: a Twenty ticket off us, a GitHub PR merged or issue completed), the
    /// owner's work is simply done (<see cref="SettleAsync"/>).
    /// </summary>
    private async Task ResolvedAsync(IncomingSignal row, Signal s, CancellationToken ct)
    {
        row.ResolvedInSource = true;
        row.ResolvedAt ??= s.ResolvedAt ?? clock.GetUtcNow();
        var resolverEmail = s.ResolvedBy?.Email?.ToLowerInvariant();
        if (resolverEmail is not null)
        {
            var normalized = resolverEmail.ToUpperInvariant();
            row.ResolvedByUserId = await db.Users.Where(u => u.OrgId == db.CurrentOrgId && u.NormalizedEmail == normalized).Select(u => (Guid?)u.Id).SingleOrDefaultAsync(ct);
        }

        var item = row.WorkItemId is { } id ? await db.WorkItems.AsNoTracking().SingleOrDefaultAsync(w => w.Id == id, ct) : await ExistingWorkAsync(row, s, ct);
        if (item is null)
        {
            return;
        }

        row.WorkItemId ??= item.Id;
        var triggerId = item.TriggerEventId ?? row.TriggerEventId;
        var replier = row.ResolvedByUserId ?? row.UserId;
        if (triggerId is { } t && row.ConnectionId is { } connection && row.ThreadId is { } thread)
        {
            var links = await db.TriggerThreads.Where(x => x.TriggerEventId == t && x.ConnectionId == connection && x.ThreadId == thread && x.RepliedAt == null).ToListAsync(ct);
            foreach (var link in links)
            {
                link.RepliedAt = row.ResolvedAt;
                link.RepliedByUserId = replier;
            }
        }

        // Settled in the source (a ticket that stopped being on us): the owner's own work is done, nothing to confirm.
        // Never work, by the source's word (a ticket re-triaged as spam): dropped, not done.
        if ((s.SettledInSource || s.DroppedInSource) && triggerId is null && item.OwnerId is { } owner && owner == row.UserId && item.Status is WorkStatus.Open or WorkStatus.Waiting)
        {
            await (s.DroppedInSource ? DropAsync(row, item.Id, owner, ct) : SettleAsync(row, item.Id, owner, ct));
            return;
        }

        if (item.Status != WorkStatus.Open)
        {
            return;
        }

        row.SuggestDone = true;
        var kind = triggerId is null ? AlertKind.DoneInSource : AlertKind.ReplyDetected;
        foreach (var who in new[] { item.OwnerId, triggerId is null ? null : replier }.OfType<Guid>().Distinct())
        {
            await people.AlertAsync(who, kind, AlertLevel.Digest, item.Id, triggerId, item.Title, ct: ct);
        }
    }

    /// <summary>
    /// Done in the source, by the source's word: the work is done at the time it left (<see cref="IncomingSignal.ResolvedAt"/>),
    /// its clock and commitments closed there, and nothing suggests it any more. Today shows a done block ending then, as
    /// long as its estimate (the triage's; the source's own record of time spent isn't read) but not before the stretch
    /// began, in place of what was planned for it from then on. Incoming says "Done in Twenty".
    /// GitHub's finished work (#192) is not the person's time on it (an agent's or a teammate's, often on another day):
    /// no done block, as when they mark it done; its event is when Kept closed it and keeps how the task was, so Today's
    /// "Closed for you" lists it and Undo puts it back (<see cref="Sources.GitHub.GitHubClosedWork"/>).
    /// </summary>
    private async Task SettleAsync(IncomingSignal row, Guid itemId, Guid ownerId, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var at = row.ResolvedAt is { } r && r < now ? r : now;
        var item = await db.WorkItems.SingleAsync(w => w.Id == itemId, ct);
        var github = row.Provider == SignalProviders.GitHub;
        var before = JsonSerializer.Serialize(new Sources.GitHub.SettledFrom(item.Status, item.WaitingUntil), Json);
        row.SuggestDone = false;
        await db.IncomingSignals.Where(s => s.WorkItemId == itemId && s.SuggestDone && s.Id != row.Id).ExecuteUpdateAsync(s => s.SetProperty(x => x.SuggestDone, false), ct);
        item.Status = WorkStatus.Done;
        item.WaitingUntil = null;
        item.CompletedAt = at;
        item.UpdatedAt = now;
        foreach (var entry in await db.TimeEntries.Where(e => e.WorkItemId == itemId && e.End == null).ToListAsync(ct))
        {
            entry.End = at > entry.Start ? at : now;
        }

        foreach (var commitment in await db.Commitments.Where(c => c.WorkItemId == itemId && c.State == CommitmentState.Open).ToListAsync(ct))
        {
            commitment.State = commitment.DueAt >= at ? CommitmentState.Kept : CommitmentState.Missed;
            commitment.ClosedAt = at;
        }

        if (!github)
        {
            // The done block takes the place of whatever was planned for it from then on.
            var start = at.AddMinutes(-Math.Max(1, (int)Math.Ceiling(item.EffectiveEffortSeconds / 60.0)));
            if ((row.LastActivityAt ?? row.OccurredAt) is var began && began > start && began < at) start = began;
            foreach (var block in await db.ScheduledBlocks.Where(b => b.WorkItemId == itemId && b.End > start).ToListAsync(ct))
            {
                if (block.Start >= start) db.ScheduledBlocks.Remove(block);
                else block.End = start;
            }

            db.ScheduledBlocks.Add(new ScheduledBlock { OrgId = item.OrgId, UserId = ownerId, WorkItemId = itemId, Start = start, End = at, PlannedAt = now });
        }

        db.PlanEvents.Add(new PlanEvent
        {
            OrgId = item.OrgId, WorkItemId = itemId, UserId = ownerId, Kind = PlanEventKind.Completed, ReasonCode = DoneInSourceReason,
            Reason = $"Done in {IntakeRules.ProviderName(row.Provider)}", At = github ? now : at, Before = before,
        });
        await db.SaveChangesAsync(ct);
        if (Replan)
        {
            await triggers.ReplanAsync(ownerId, itemId, ct);
        }
    }

    /// <summary>
    /// Never work, by the source's word (a ticket re-triaged as spam): the owner's task is dropped, its clock stopped and
    /// its planned time given back; no done block. Incoming says "Dropped".
    /// </summary>
    private async Task DropAsync(IncomingSignal row, Guid itemId, Guid ownerId, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var item = await db.WorkItems.SingleAsync(w => w.Id == itemId, ct);
        item.Status = WorkStatus.Dropped;
        item.WaitingUntil = null;
        item.CompletedAt = null;
        item.UpdatedAt = now;
        foreach (var entry in await db.TimeEntries.Where(e => e.WorkItemId == itemId && e.End == null).ToListAsync(ct))
        {
            entry.End = now;
        }

        db.PlanEvents.Add(new PlanEvent
        {
            OrgId = item.OrgId, WorkItemId = itemId, UserId = ownerId, Kind = PlanEventKind.Dropped, ReasonCode = DroppedInSourceReason,
            Reason = $"Spam in {IntakeRules.ProviderName(row.Provider)}", At = now,
        });
        await db.SaveChangesAsync(ct);
        if (Replan)
        {
            await triggers.ReplanAsync(ownerId, itemId, ct);
        }
    }

    /// <summary>On a task Kept dropped because its source says it was never work (<see cref="DropAsync"/>).</summary>
    public const string DroppedInSourceReason = "droppedInSource";

    /// <summary>On a task Kept marked done because its source settled it (<see cref="SettleAsync"/>).</summary>
    public const string DoneInSourceReason = "doneInSource";

    /// <summary>Work Kept already has for this signal: its own link, a source with the same id or thread, or its policy trigger.</summary>
    private async Task<WorkItem?> ExistingWorkAsync(IncomingSignal row, Signal s, CancellationToken ct)
    {
        var source = await db.WorkItemSources.AsNoTracking()
            .Where(x => x.Provider == s.Provider && (x.ExternalId == s.ExternalId || (s.ThreadId != null && x.ThreadId == s.ThreadId)))
            .Where(x => db.WorkItems.Any(w => w.Id == x.WorkItemId && (w.OwnerId == row.UserId || w.OwnerId == null || row.UserId == null)))
            .OrderByDescending(x => x.AddedAt).FirstOrDefaultAsync(ct);
        if (source is not null)
        {
            return await db.WorkItems.AsNoTracking().SingleOrDefaultAsync(w => w.Id == source.WorkItemId, ct);
        }

        var key = TriggerKey(s);
        var trigger = await db.TriggerEvents.AsNoTracking().Where(e => e.ExternalId == key).Select(e => (Guid?)e.Id).FirstOrDefaultAsync(ct);
        if (trigger is { } triggerId)
        {
            row.TriggerEventId = triggerId;
            return await db.WorkItems.AsNoTracking().FirstOrDefaultAsync(w => w.TriggerEventId == triggerId, ct);
        }

        return null;
    }

    // ---------- Helpers ----------

    /// <summary>The person's open work with its sources, newest first: what a new signal may be the same as.</summary>
    private async Task<List<DedupCandidate>> CandidatesAsync(Guid? userId, CancellationToken ct)
    {
        var items = await db.WorkItems.AsNoTracking()
            .Where(w => w.Status == WorkStatus.Open && (userId == null ? w.OwnerId == null : w.OwnerId == userId))
            .OrderByDescending(w => w.UpdatedAt).Take(40)
            .Select(w => new { w.Id, w.Title, w.SourceUrl })
            .ToListAsync(ct);
        var ids = items.Select(i => i.Id).ToList();
        var sources = await db.WorkItemSources.AsNoTracking().Where(s => ids.Contains(s.WorkItemId)).ToListAsync(ct);
        return [.. items.Select(i => new DedupCandidate(i.Id, i.Title,
            [.. sources.Where(s => s.WorkItemId == i.Id).Select(s => new DedupSource(s.Provider, s.ExternalId, s.ThreadId, s.Url)),
             .. i.SourceUrl is null ? Array.Empty<DedupSource>() : [new DedupSource("", "", null, i.SourceUrl)]]))];
    }

    private async Task<IReadOnlyCollection<string>> SelfKeysAsync(Person person, string provider, CancellationToken ct)
    {
        var keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (person.Email is { } email)
        {
            keys.Add(email.ToLowerInvariant());
        }

        var identities = await db.ExternalIdentities.AsNoTracking().Where(i => i.UserId == person.Id && i.Provider == provider)
            .Select(i => new { i.ExternalUserId, i.Login }).ToListAsync(ct);
        foreach (var i in identities)
        {
            keys.Add(i.ExternalUserId.ToLowerInvariant());
            if (i.Login is { } login)
            {
                keys.Add(login.ToLowerInvariant());
            }
        }

        return keys;
    }

    public async Task AddSourceAsync(Guid workItemId, IncomingSignal row, CancellationToken ct)
    {
        var exists = db.WorkItemSources.Local.Any(x => x.WorkItemId == workItemId && x.Provider == row.Provider && x.ExternalId == row.ExternalId)
                     || await db.WorkItemSources.AnyAsync(x => x.WorkItemId == workItemId && x.Provider == row.Provider && x.ExternalId == row.ExternalId, ct);
        if (!exists)
        {
            db.WorkItemSources.Add(new WorkItemSource
            {
                WorkItemId = workItemId,
                SignalId = row.Id,
                Provider = row.Provider,
                ExternalId = row.ExternalId,
                ThreadId = row.ThreadId,
                Url = row.Url,
                Title = row.Title,
                AddedAt = clock.GetUtcNow(),
            });
        }
    }

    /// <summary>Creates the task for a signal the person says needs action after all ("wrong" on an ignored signal).</summary>
    public async Task CreateFromFeedbackAsync(IncomingSignal row, Guid ownerId, string language, CancellationToken ct)
    {
        var signal = ToSignal(row);
        var plan = IntakeRules.Defaults(row.Kind, row.Urgency, row.DueAt);
        var why = IntakeRules.Reason(language, signal, plan.EffortMinutes, language == "he" ? "סימנת שזה דורש פעולה" : "you said it needs action");
        await CreateAsync(row, signal, ownerId, row.ActionTitle ?? row.Title, plan, row.DueAt, null, IntakeDecider.Fallback, why, ct);
    }

    public static Signal ToSignal(IncomingSignal row) => new()
    {
        UserId = row.UserId,
        Provider = row.Provider,
        Kind = row.Kind,
        ExternalId = row.ExternalId,
        ThreadId = row.ThreadId,
        ConnectionId = row.ConnectionId,
        Url = row.Url,
        Title = row.Title,
        ActionTitle = row.ActionTitle,
        Snippet = row.Snippet,
        Actor = row.ActorName is null && row.ActorKey is null ? null : new SignalActor(row.ActorName, row.ActorKey?.Contains('@') == true ? row.ActorKey : null, row.ActorKey?.Contains('@') == true ? null : row.ActorKey, row.ActorBot),
        Channel = row.Channel,
        OccurredAt = row.OccurredAt,
        LastActivityAt = row.LastActivityAt,
        DueAt = row.DueAt,
        Urgency = row.Urgency,
        ResolvedInSource = row.ResolvedInSource,
        ResolvedAt = row.ResolvedAt,
        RelatedUrls = row.RelatedUrls,
    };

    private static string? Clip(string? text, int max) => string.IsNullOrWhiteSpace(text) ? null : IntakeRules.Clip(text, max);

    /// <summary>Only http(s) links are kept; anything else (javascript:, data:) is dropped.</summary>
    private static string? SafeUrl(string? url) =>
        Uri.TryCreate(url?.Trim(), UriKind.Absolute, out var u) && u.Scheme is "https" or "http" && u.OriginalString.Length <= 2000 ? u.OriginalString : null;
}
