using Kept.Core.Organisations;
using Kept.Infrastructure.Identity;

namespace Kept.Api.Auth;

public sealed record OrgDto(Guid Id, string Name, string Mode);

public sealed record TeamRefDto(Guid Id, string Name, bool IsManager);

/// <summary>Where the person is in the setup wizard. <paramref name="CompletedAt"/> null: the app sends them into it.</summary>
/// <param name="Step">The step to resume ("week", "connect", "ai", "chatbot", "start"); null before the first.</param>
/// <param name="Template">The team template picked on "Your team &amp; week" ("support").</param>
public sealed record SetupProgressDto(string? Step, string? Template, DateTimeOffset? CompletedAt)
{
    public static SetupProgressDto From(KeptUser user) => new(user.SetupStep, user.SetupTemplate, user.SetupCompletedAt);
}

/// <param name="MustChangePassword">Signed in with an admin's one-time password: the app asks for their own before anything else.</param>
public sealed record CurrentUserDto(
    Guid Id,
    string DisplayName,
    string Email,
    string Language,
    string TimeZone,
    IReadOnlyList<string> Roles,
    OrgDto Org,
    string? JobRole,
    IReadOnlyList<TeamRefDto> Teams,
    SetupProgressDto Setup,
    bool MustChangePassword)
{
    public static CurrentUserDto From(KeptUser user, IEnumerable<string> roles, Organisation org, IReadOnlyList<TeamRefDto> teams, bool mustChangePassword) => new(
        user.Id,
        user.DisplayName,
        user.Email!,
        user.Language,
        user.TimeZone,
        [.. roles],
        new OrgDto(org.Id, org.Name, org.Mode.ToString().ToLowerInvariant()),
        user.JobRole,
        teams,
        SetupProgressDto.From(user),
        mustChangePassword);
}
