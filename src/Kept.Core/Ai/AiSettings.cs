using Kept.Core.Organisations;

namespace Kept.Core.Ai;

/// <summary>
/// The org's AI budget rules and per-feature model choice. The org-wide monthly cap lives on
/// <see cref="Organisation.MonthlyAiBudget"/>; this adds the per-person cap, the alert threshold and what happens at 100%.
/// </summary>
public sealed class AiSettings : IOrgScoped
{
    public Guid Id { get; init; } = Guid.CreateVersion7();
    public Guid OrgId { get; init; }

    /// <summary>Monthly cap per person, in the price table's currency. Null means no per-person cap.</summary>
    public decimal? PerUserMonthlyBudget { get; set; }

    /// <summary>Share of a budget at which admins are alerted (80 by default).</summary>
    public int AlertPercent { get; set; } = 80;

    public BudgetAction AtLimit { get; set; } = BudgetAction.PauseNonEssential;

    /// <summary>Keep task titles and notes out of prompts, for orgs that can't send them off-site.</summary>
    public bool KeepTextOutOfPrompts { get; set; }

    /// <summary>The model an admin picked per feature; features not listed use the provider's first model.</summary>
    public List<FeatureModel> FeatureModels { get; set; } = [];

    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
}

public sealed class FeatureModel
{
    public required string Feature { get; set; }
    public Guid? ProviderId { get; set; }
    public required string Model { get; set; }
}

public enum BudgetAction
{
    /// <summary>Alert, keep going.</summary>
    NotifyOnly = 0,

    /// <summary>Switch to the provider's cheapest priced model.</summary>
    CheaperModel = 1,

    /// <summary>Pause summaries, recaps and breakdowns; planning keeps working.</summary>
    PauseNonEssential = 2,
}

/// <summary>A budget threshold crossed in a month (once per threshold, org or person), shown to admins.</summary>
public sealed class AiBudgetAlert : IOrgScoped
{
    public Guid Id { get; init; } = Guid.CreateVersion7();
    public Guid OrgId { get; init; }

    /// <summary>Null for the org budget; the person for a per-person budget.</summary>
    public Guid? UserId { get; init; }

    /// <summary>The first day of the month the budget is for.</summary>
    public DateOnly Month { get; init; }

    /// <summary>80 (the alert threshold) or 100.</summary>
    public int Percent { get; init; }
    public decimal Spent { get; init; }
    public decimal Budget { get; init; }
    public DateTimeOffset At { get; init; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? DismissedAt { get; set; }
}

/// <summary>AI features Kept meters. Non-essential ones pause at the budget limit; planning never does.</summary>
public static class AiFeatures
{
    public const string Recap = "recap";
    public const string EstimateHint = "estimate-hint";
    public const string Embedding = "embedding";
    public const string GoalBreakdown = "goal-breakdown";
    public const string NeedsReply = "needs-reply";
    public const string Push = "push";
    public const string Speech = "speech";

    /// <summary>The intake agent: what an incoming signal means for the person's plan. Pauses to the rules-only fallback.</summary>
    public const string Intake = "intake";

    public static readonly string[] All = [Recap, EstimateHint, Embedding, GoalBreakdown, NeedsReply, Push, Speech, Intake];

    public static bool IsEssential(string feature) => feature is NeedsReply or Push;
}
