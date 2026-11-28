using Kept.Core.Organisations;

namespace Kept.Core.People;

/// <summary>
/// A healthy load range (work time ÷ available time) at org, team, role or person scope. The most specific
/// wins: person, then role, then team, then organisation. Kept never stores salary; a higher expectation for
/// a role or person is set here directly.
/// </summary>
public sealed class LoadTarget : IOrgScoped
{
    public Guid Id { get; init; } = Guid.CreateVersion7();
    public Guid OrgId { get; init; }
    public LoadTargetScope Scope { get; init; }
    public Guid? TeamId { get; init; }

    /// <summary>The job role it applies to ("Account owner"), matched against people's job role.</summary>
    public string? Role { get; init; }

    public Guid? UserId { get; init; }
    public int MinPercent { get; set; }
    public int MaxPercent { get; set; }

    /// <summary>Optional end date, e.g. a new joiner's range until 15 January.</summary>
    public DateOnly? Until { get; set; }

    public string? Note { get; set; }
}

public enum LoadTargetScope
{
    Organisation = 0,
    Team = 1,
    Role = 2,
    Person = 3,
}

public sealed record LoadRange(int MinPercent, int MaxPercent, LoadTargetScope From, Guid TargetId);

public static class LoadTargets
{
    /// <summary>The range that applies to a person on a date: person, then role, then team, then org.</summary>
    public static LoadRange? Resolve(IEnumerable<LoadTarget> targets, Guid userId, string? jobRole, IReadOnlyCollection<Guid> teamIds, DateOnly on)
    {
        var live = targets.Where(t => t.Until is null || t.Until >= on).ToList();
        var match =
            live.Where(t => t.Scope == LoadTargetScope.Person && t.UserId == userId).OrderBy(t => t.Id).FirstOrDefault()
            ?? live.Where(t => t.Scope == LoadTargetScope.Role && jobRole is not null
                               && string.Equals(t.Role, jobRole, StringComparison.OrdinalIgnoreCase)).OrderBy(t => t.Id).FirstOrDefault()
            ?? live.Where(t => t.Scope == LoadTargetScope.Team && t.TeamId is { } team && teamIds.Contains(team))
                   .OrderByDescending(t => t.MinPercent).ThenBy(t => t.Id).FirstOrDefault()
            ?? live.Where(t => t.Scope == LoadTargetScope.Organisation).OrderBy(t => t.Id).FirstOrDefault();
        return match is null ? null : new LoadRange(match.MinPercent, match.MaxPercent, match.Scope, match.Id);
    }
}
