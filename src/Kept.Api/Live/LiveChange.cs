using Kept.Core.Agents;
using Kept.Core.Alerts;
using Kept.Core.Calendar;
using Kept.Core.Integrations;
using Kept.Core.Intake;
using Kept.Core.Notifications;
using Kept.Core.Organisations;
using Kept.Core.People;
using Kept.Core.Planning;
using Kept.Core.Policies;
using Kept.Infrastructure.Identity;

namespace Kept.Api.Live;

/// <summary>
/// The areas a page can follow. A page reloads what it shows when one of its topics changes; the change itself never
/// travels, only that it happened (the page asks the API again, with the person's own access).
/// </summary>
public static class LiveTopics
{
    public const string Plan = "plan";
    public const string Incoming = "incoming";
    public const string Agents = "agents";
    public const string Attention = "attention";
    public const string Team = "team";
    public const string Sources = "sources";

    /// <summary>The topic of a saved row, or null for rows no page shows (tokens, AI usage, the search index…).</summary>
    public static string? Of(object entity) => entity switch
    {
        WorkItem or ScheduledBlock or PlanEvent or Commitment or CalendarEvent or TimeEntry or Routine or RecurringWork or Goal
            or Constant or WorkingHours or LoadTarget => Plan,
        IncomingSignal or WorkItemSource or SkippedSourceItem or TriggerEvent or TriggerThread => Incoming,
        AgentSession => Agents,
        Alert or AttentionDismissal or TaskAcceptance or CheckIn or MorningMessage or Notification or FrameMiss => Attention,
        Team or TeamMember or KeptUser => Team,
        Connection or ExternalItem => Sources,
        _ => null,
    };
}

/// <summary>
/// Something changed in an org: in these topics, for these people (null: anyone in the org, as for a team mission or a
/// shared row). Pages of people not listed may still follow it (a manager's Team page follows everyone).
/// </summary>
public sealed record LiveChange(Guid OrgId, IReadOnlyCollection<string> Topics, IReadOnlyCollection<Guid>? Users)
{
    /// <summary>More than this many people is sent as "anyone", so a NOTIFY stays far below Postgres' 8000-byte limit.</summary>
    public const int MaxUsers = 100;

    /// <summary>One change per org from many: topics and people together; anyone wins over a list.</summary>
    public static IEnumerable<LiveChange> Merge(IEnumerable<LiveChange> changes) =>
        changes.GroupBy(c => c.OrgId).Select(org =>
        {
            var topics = org.SelectMany(c => c.Topics).Distinct().Order(StringComparer.Ordinal).ToArray();
            var users = org.Any(c => c.Users is null) ? null : org.SelectMany(c => c.Users!).Distinct().ToArray();
            return new LiveChange(org.Key, topics, users is { Length: > MaxUsers } ? null : users);
        });
}
