using Kept.Core.Organisations;

namespace Kept.Core.Agents;

/// <summary>
/// A coding agent's run on one of the person's tasks, in one repo and branch: it said it started, it keeps saying it is
/// still at it, and it says when its part is finished. Separate from the person's own clock, so several agents (BE and
/// FE, three at once) run side by side without stopping each other or the person. An agent never finishes the task:
/// the most it reports is that its part is done and waits for the person's review.
/// </summary>
public sealed class AgentSession : IOrgScoped
{
    public const int MaxRepoLength = 200;
    public const int MaxBranchLength = 250;
    public const int MaxSummaryLength = 1000;
    public const int MaxUrlLength = 2000;
    public const int MaxClientLength = 100;

    /// <summary>Not heard from for this long, an unfinished session is idle.</summary>
    public static readonly TimeSpan IdleAfter = TimeSpan.FromMinutes(15);

    /// <summary>Spans kept per session; past this the two oldest are joined, so a long run stays small.</summary>
    public const int MaxSpans = 200;

    public Guid Id { get; init; } = Guid.CreateVersion7();
    public Guid OrgId { get; init; }

    /// <summary>The person the agent works for (the token's owner).</summary>
    public Guid UserId { get; init; }

    public Guid WorkItemId { get; init; }

    /// <summary>"owner/repo", lower-case.</summary>
    public required string Repo { get; init; }

    public required string Branch { get; init; }

    /// <summary>The GitHub issue or PR it works on, "owner/repo#45", when it said.</summary>
    public string? Thread { get; set; }

    /// <summary>The MCP client it came through ("Claude Code"), for the person to tell agents apart.</summary>
    public string? Client { get; init; }

    public DateTimeOffset StartedAt { get; init; }
    public DateTimeOffset LastSeenAt { get; set; }
    public DateTimeOffset? FinishedAt { get; set; }

    /// <summary>What the agent says it did (its words: data).</summary>
    public string? Summary { get; set; }

    public string? PullRequestUrl { get; set; }

    /// <summary>
    /// When it was heard from, as spans: a report within <see cref="IdleAfter"/> of the last one stretches the current
    /// span, a later one starts a new span. So a day shows the part of the run that happened on it, quiet gaps left out.
    /// </summary>
    public List<AgentSpan> Spans { get; set; } = [];

    /// <summary>The agent was heard from now (it started, said it's still at it, or finished).</summary>
    public void Heard(DateTimeOffset now)
    {
        LastSeenAt = now;
        if (Spans.Count > 0 && now - Spans[^1].To < IdleAfter)
        {
            Spans[^1] = Spans[^1] with { To = now };
            return;
        }

        Spans.Add(new AgentSpan(now, now));
        if (Spans.Count > MaxSpans)
        {
            Spans[0] = Spans[0] with { To = Spans[1].To };
            Spans.RemoveAt(1);
        }
    }

    /// <summary>
    /// The part of the run between from and to: when it was first and last heard from in it, or null when it was quiet
    /// throughout. Sessions from before spans were kept count as one span, from start to last heard.
    /// </summary>
    public (DateTimeOffset From, DateTimeOffset To)? HeardBetween(DateTimeOffset from, DateTimeOffset to)
    {
        var spans = Spans.Count > 0 ? Spans : [new AgentSpan(StartedAt, LastSeenAt)];
        var inside = spans.Where(s => s.To >= from && s.From < to).ToList();
        return inside.Count == 0 ? null : (Max(inside[0].From, from), Min(inside[^1].To, to));
    }

    private static DateTimeOffset Max(DateTimeOffset a, DateTimeOffset b) => a > b ? a : b;
    private static DateTimeOffset Min(DateTimeOffset a, DateTimeOffset b) => a < b ? a : b;

    public AgentSessionState StateAt(DateTimeOffset now) =>
        FinishedAt is not null ? AgentSessionState.Finished
        : now - LastSeenAt < IdleAfter ? AgentSessionState.Working
        : AgentSessionState.Idle;
}

/// <summary>A stretch of time an agent kept reporting, with no gap of <see cref="AgentSession.IdleAfter"/> or more.</summary>
public sealed record AgentSpan(DateTimeOffset From, DateTimeOffset To);

public enum AgentSessionState
{
    Working = 0,

    /// <summary>Not finished, and not heard from lately: stopped, closed or waiting on the person.</summary>
    Idle = 1,

    /// <summary>Its part is done: the person's review.</summary>
    Finished = 2,
}
