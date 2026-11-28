using System.Security.Claims;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;

namespace Kept.Infrastructure.Identity;

/// <summary>Adds the organisation to the sign-in cookie so the org query filter needs no lookup per request.</summary>
public sealed class KeptClaimsPrincipalFactory(
    UserManager<KeptUser> users,
    RoleManager<IdentityRole<Guid>> roles,
    IOptions<IdentityOptions> options)
    : UserClaimsPrincipalFactory<KeptUser, IdentityRole<Guid>>(users, roles, options)
{
    protected override async Task<ClaimsIdentity> GenerateClaimsAsync(KeptUser user)
    {
        var identity = await base.GenerateClaimsAsync(user);
        identity.AddClaim(new Claim(KeptClaims.OrgId, user.OrgId.ToString()));
        return identity;
    }
}
