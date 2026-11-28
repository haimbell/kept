using Microsoft.AspNetCore.Identity;

namespace Kept.Infrastructure.Identity;

public sealed class KeptUser : IdentityUser<Guid>
{
    public KeptUser() => Id = Guid.CreateVersion7();

    public Guid OrgId { get; set; }
    public required string DisplayName { get; set; }
    public required string Language { get; set; }
    public required string TimeZone { get; set; }

    /// <summary>The job role ("Account owner"), used for load targets and policy eligibility. Not an access role.</summary>
    public string? JobRole { get; set; }

    /// <summary>Who takes this person's policy work while they are away.</summary>
    public Guid? BackupUserId { get; set; }

    public DateTimeOffset CreatedAt { get; init; } = DateTimeOffset.UtcNow;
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
}
