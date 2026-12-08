using Microsoft.AspNetCore.Identity;

namespace Kept.Infrastructure.Identity;

public sealed class KeptUser : IdentityUser<Guid>
{
    public KeptUser() => Id = Guid.CreateVersion7();

    public Guid OrgId { get; set; }
    public required string DisplayName { get; set; }
    public required string Language { get; set; }
    public required string TimeZone { get; set; }

    /// <summary>
    /// The day this person's week starts on, for someone who works where the week starts on another day than the
    /// company's. Null: the organisation's (<see cref="Kept.Core.Organisations.Organisation.FirstDay"/>).
    /// </summary>
    public DayOfWeek? WeekStartsOn { get; set; }

    /// <summary>
    /// The country they work from (ISO code, "MT"), for public holidays. Null: the country of their time zone
    /// (<see cref="Kept.Core.Calendar.Countries.FromTimeZone"/>).
    /// </summary>
    public string? Country { get; set; }

    /// <summary>The job role ("Account owner"), used for load targets and policy eligibility. Not an access role.</summary>
    public string? JobRole { get; set; }

    /// <summary>Who takes this person's policy work while they are away.</summary>
    public Guid? BackupUserId { get; set; }

    /// <summary>The setup wizard step the person is on ("week", "connect"…), so a refresh resumes there.</summary>
    public string? SetupStep { get; set; }

    /// <summary>The team template picked in setup ("support"), so later steps can suggest the right sources.</summary>
    public string? SetupTemplate { get; set; }

    /// <summary>The team setup made for an admin's own team, so picking again updates it instead of adding another.</summary>
    public Guid? SetupTeamId { get; set; }

    /// <summary>When the person finished or skipped the setup wizard. Null: the app sends them into it.</summary>
    public DateTimeOffset? SetupCompletedAt { get; set; }

    /// <summary>The password is a one-time one an admin handed over: the person sets their own before using Kept.</summary>
    public bool MustChangePassword { get; set; }

    public DateTimeOffset CreatedAt { get; init; } = DateTimeOffset.UtcNow;

    /// <summary>
    /// When the person last signed in or made a signed-in call (web app, API, MCP), to within a few minutes (writes are
    /// throttled). Only this one time is kept: there is no record of what they did.
    /// </summary>
    public DateTimeOffset? LastActiveAt { get; set; }
}

public static class Roles
{
    public const string Admin = "admin";
    public const string Manager = "manager";
    public const string Member = "member";

    public static readonly string[] All = [Admin, Manager, Member];
}

public static class KeptClaims
{
    /// <summary>The user's organisation id, issued at sign-in so requests needn't look it up.</summary>
    public const string OrgId = "kept:org";

    /// <summary>Present while the person still has to replace an admin's one-time password (see <see cref="KeptUser.MustChangePassword"/>).</summary>
    public const string MustChangePassword = "kept:must-change-password";
}
