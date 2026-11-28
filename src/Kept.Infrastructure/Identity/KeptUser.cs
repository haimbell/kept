using Microsoft.AspNetCore.Identity;

namespace Kept.Infrastructure.Identity;

public sealed class KeptUser : IdentityUser<Guid>
{
    public KeptUser() => Id = Guid.CreateVersion7();

    public Guid OrgId { get; set; }
    public required string DisplayName { get; set; }
    public required string Language { get; set; }
    public required string TimeZone { get; set; }
    public DateTimeOffset CreatedAt { get; init; } = DateTimeOffset.UtcNow;
}

public static class Roles
{
    public const string Admin = "admin";
    public const string Manager = "manager";
    public const string Member = "member";

    public static readonly string[] All = [Admin, Manager, Member];
}
