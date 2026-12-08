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

    public AgentSessionState StateAt(DateTimeOffset now) =>
        FinishedAt is not null ? AgentSessionState.Finished
        : now - LastSeenAt < IdleAfter ? AgentSessionState.Working
        : AgentSessionState.Idle;
}

public enum AgentSessionState
{
    Working = 0,

    /// <summary>Not finished, and not heard from lately: stopped, closed or waiting on the person.</summary>
    Idle = 1,

    /// <summary>Its part is done: the person's review.</summary>
    Finished = 2,
}
