using Kept.Core.Organisations;
using Kept.Infrastructure.Identity;

namespace Kept.Api.Auth;

public sealed record OrgDto(Guid Id, string Name, string Mode);

public sealed record CurrentUserDto(
    Guid Id,
    string DisplayName,
    string Email,
    string Language,
    string TimeZone,
    IReadOnlyList<string> Roles,
    OrgDto Org)
{
    public static CurrentUserDto From(KeptUser user, IEnumerable<string> roles, Organisation org) => new(
        user.Id,
        user.DisplayName,
        user.Email!,
        user.Language,
        user.TimeZone,
        [.. roles],
        new OrgDto(org.Id, org.Name, org.Mode.ToString().ToLowerInvariant()));
}
