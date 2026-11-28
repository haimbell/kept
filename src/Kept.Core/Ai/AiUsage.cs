using Kept.Core.Organisations;

namespace Kept.Core.Ai;

/// <summary>One metered AI call: the source of every spend report.</summary>
public sealed class AiUsage : IOrgScoped
{
    public Guid Id { get; init; } = Guid.CreateVersion7();
    public Guid OrgId { get; init; }
    public Guid? ProviderId { get; init; }
    public required string Model { get; init; }

    /// <summary>"goal-breakdown", "needs-reply", "recap", "embedding", "speech"…</summary>
    public required string Feature { get; init; }
    public Guid? UserId { get; init; }
    public Guid? GoalId { get; init; }
    public Guid? WorkItemId { get; init; }
    public int InputTokens { get; init; }
    public int OutputTokens { get; init; }
    public int CachedTokens { get; init; }
    public int SpeechCharacters { get; init; }
    public decimal Cost { get; init; }
    public int LatencyMs { get; init; }
    public AiOutcome Outcome { get; init; }
    public DateTimeOffset At { get; init; } = DateTimeOffset.UtcNow;
}

public enum AiOutcome
{
    Ok = 0,
    Error = 1,
    Refused = 2,
    OverBudget = 3,
}
