using System.Security.Claims;
using Kept.Infrastructure.Identity;
using Kept.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Kept.Api.Auth;

/// <summary>Finds, links or (if allowed) creates the Kept user behind an OIDC sign-in.</summary>
public sealed class OidcAccounts(UserManager<KeptUser> users, KeptDbContext db, IOptions<OidcOptions> options)
{
    public async Task<KeptUser?> ResolveAsync(ClaimsPrincipal external)
    {
        var subject = external.FindFirst(ClaimTypes.NameIdentifier);
        if (subject is null)
        {
            return null;
        }

        // Issuer and subject together: a subject is only unique within its provider.
        var key = $"{subject.Issuer}|{subject.Value}";
        var user = await users.FindByLoginAsync(OidcOptions.Scheme, key);
        if (user is null)
        {
            var email = external.FindFirstValue(ClaimTypes.Email)?.Trim();
            var verified = string.Equals(external.FindFirstValue("email_verified"), "true", StringComparison.OrdinalIgnoreCase);
            if (string.IsNullOrEmpty(email) || (options.Value.RequireVerifiedEmail && !verified))
            {
                return null;
            }

            user = await users.FindByEmailAsync(email) ?? await ProvisionAsync(email, external.FindFirstValue("name"));
            if (user is null || !(await users.AddLoginAsync(user, new UserLoginInfo(OidcOptions.Scheme, key, options.Value.DisplayName))).Succeeded)
            {
                return null;
            }
        }

        return await users.IsLockedOutAsync(user) ? null : user;
    }

    private async Task<KeptUser?> ProvisionAsync(string email, string? name)
    {
        var o = options.Value;
        var domain = email[(email.LastIndexOf('@') + 1)..];
        // Blank entries come from unset env vars (compose passes OIDC_ALLOWED_DOMAIN through even when empty).
        var allowed = o.AllowedDomains.Where(d => !string.IsNullOrWhiteSpace(d)).ToArray();
        if (!o.AutoProvision || (allowed.Length > 0 && !allowed.Contains(domain, StringComparer.OrdinalIgnoreCase)))
        {
            return null;
        }

        var org = await db.Organisations.OrderBy(x => x.CreatedAt).FirstOrDefaultAsync();
        if (org is null)
        {
            return null;
        }

        var user = new KeptUser
        {
            OrgId = org.Id,
            UserName = email,
            Email = email,
            EmailConfirmed = true,
            DisplayName = string.IsNullOrWhiteSpace(name) ? email : name.Trim(),
            Language = org.DefaultLanguage,
            TimeZone = org.TimeZone,
        };
        if (!(await users.CreateAsync(user)).Succeeded)
        {
            return null;
        }

        await users.AddToRoleAsync(user, Roles.Member);
        return user;
    }
}
