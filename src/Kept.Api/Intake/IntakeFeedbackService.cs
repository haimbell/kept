using Kept.Api.Member;
using Kept.Api.Planning;
using Kept.Api.Platform;
using Kept.Core.Intake;
using Kept.Core.Planning;
using Kept.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Kept.Api.Intake;

public sealed record IntakeRuleDto(Guid Id, string Provider, SignalKind? Kind, string? Channel, string? Actor, IntakeRuleAction Action, string Description, DateTimeOffset CreatedAt);

/// <summary>
/// What feedback changed. Effect: <c>dropped</c> (not relevant: the task is gone), <c>deferred</c> (not now: when there is
/// room), <c>created</c> (wrong on an ignored signal: it is planned now), <c>policyOwned</c> (a response policy owns the
/// task, so it stays; tell the manager), or <c>recorded</c> (kept for future decisions).
/// </summary>
public sealed record FeedbackResultDto(IncomingItemDto Item, IntakeRuleDto? Rule, string Effect);

/// <summary>
/// "Not relevant", "not now" and "wrong" on an intake decision. Stored on the signal (the AI sees recent feedback in its
/// prompt) and turned into a simple per-person rule, so the next similar signal is decided the same way without AI.
/// </summary>
public sealed class IntakeFeedbackService(KeptDbContext db, IntakeService intake, IncomingQueries queries, PlanningService planning, TimeProvider clock)
{
    public async Task<FeedbackResultDto> ApplyAsync(Actor me, IncomingSignal row, IntakeFeedback kind, string? note, IntakeRuleScope scope, CancellationToken ct,
        bool makeRule = true)
    {
        var now = clock.GetUtcNow();
        row.Feedback = kind;
        row.FeedbackNote = string.IsNullOrWhiteSpace(note) ? null : IntakeRules.Clip(note, 500);
        row.FeedbackAt = now;

        var personal = row.UserId == me.Id;
        var item = row.WorkItemId is { } id ? await db.WorkItems.SingleOrDefaultAsync(w => w.Id == id, ct) : null;
        var mine = item is not null && item.OwnerId == me.Id && item.Status == WorkStatus.Open;
        IntakeRule? rule = null;
        var effect = "recorded";

        switch (kind)
        {
            case IntakeFeedback.NotRelevant:
                if (personal && makeRule) rule = await RuleAsync(me, row, IntakeRuleAction.Ignore, scope, ct);
                if (mine && item!.TriggerEventId is not null)
                {
                    effect = "policyOwned";
                }
                else if (mine)
                {
                    item!.Status = WorkStatus.Dropped;
                    item.UpdatedAt = now;
                    db.PlanEvents.Add(new PlanEvent { WorkItemId = item.Id, ActorId = me.Id, UserId = me.Id, Kind = PlanEventKind.Dropped, Reason = "Not relevant (intake feedback)", At = now });
                    effect = "dropped";
                }

                break;

            case IntakeFeedback.NotNow:
                if (personal && makeRule) rule = await RuleAsync(me, row, IntakeRuleAction.Later, scope, ct);
                if (mine && item!.TriggerEventId is not null)
                {
                    effect = "policyOwned";
                }
                else if (mine)
                {
                    item!.Horizon = Horizon.WhenThereIsRoom;
                    item.Rank = Math.Min(item.Rank, 30);
                    item.UpdatedAt = now;
                    db.PlanEvents.Add(new PlanEvent { WorkItemId = item.Id, ActorId = me.Id, UserId = me.Id, Kind = PlanEventKind.Updated, Reason = "Not now (intake feedback): when there is room", At = now });
                    effect = "deferred";
                }

                break;

            case IntakeFeedback.Wrong when personal && row.Outcome == IntakeOutcome.Ignored:
                // The person says it was work after all: drop the rule that ignored it, then plan it.
                if (row.Rule is { } r && r.StartsWith("rule:", StringComparison.Ordinal) && Guid.TryParse(r[5..], out var ruleId))
                {
                    await db.IntakeRules.Where(x => x.Id == ruleId && x.UserId == me.Id).ExecuteDeleteAsync(ct);
                }

                var language = await db.Users.Where(u => u.Id == me.Id).Select(u => u.Language).SingleAsync(ct);
                await intake.CreateFromFeedbackAsync(row, me.Id, language, ct);
                effect = "created";
                break;
        }

        await db.SaveChangesAsync(ct);
        if (effect is "dropped" or "deferred")
        {
            await MemberWork.ReplanAsync(planning, me.Id, ct, me.Today(clock));
        }

        var dto = (await queries.DtosAsync(me, [row], ct))[0];
        return new FeedbackResultDto(dto, rule is null ? null : Dto(rule), effect);
    }

    /// <summary>Adds the rule unless the person already has the same one.</summary>
    public async Task<IntakeRule> RuleAsync(Actor me, IncomingSignal row, IntakeRuleAction action, IntakeRuleScope scope, CancellationToken ct)
    {
        var rule = IntakeRules.RuleFrom(me.Id, row, action, scope);
        var existing = await db.IntakeRules.FirstOrDefaultAsync(x => x.UserId == me.Id && x.Provider == rule.Provider && x.Kind == rule.Kind
            && x.Channel == rule.Channel && x.ActorKey == rule.ActorKey, ct);
        if (existing is not null)
        {
            if (existing.Action == action)
            {
                return existing;
            }

            db.IntakeRules.Remove(existing);
        }

        db.IntakeRules.Add(rule);
        return rule;
    }

    public static IntakeRuleDto Dto(IntakeRule r) => new(r.Id, r.Provider, r.Kind, r.Channel, r.ActorKey, r.Action, r.Description, r.CreatedAt);
}
