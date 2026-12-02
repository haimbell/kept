using System.Net;
using Kept.Api.Email;
using Kept.Api.Platform;
using Kept.Infrastructure.Identity;
using Kept.Infrastructure.Persistence;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Kept.Api.Auth;

/// <summary>
/// What became of an invite. The link is always returned, so the admin can also pass it on another way.
/// </summary>
/// <param name="Emailed">Sent to the person's email.</param>
/// <param name="Problem">Why it wasn't: "not-configured" (no SMTP on this install) or "failed" (the server refused it).</param>
public sealed record InviteDto(bool Emailed, string? Problem, string Link, DateTimeOffset ExpiresAt);

/// <summary>The welcome page's header: who is joining what, and whether single sign-on is there instead of a password.</summary>
public sealed record InviteInfoDto(string Name, string Email, string Org, string? Sso);

public sealed record AcceptInviteRequest(Guid UserId, string Token, string Password);

/// <summary>Invite links: a token tied to the person's security stamp, so it stops working once they set a password or a newer invite is sent.</summary>
public sealed class InviteTokenProvider(IDataProtectionProvider protection, IOptions<InviteTokenOptions> options, ILogger<DataProtectorTokenProvider<KeptUser>> log)
    : DataProtectorTokenProvider<KeptUser>(protection, options, log)
{
    public const string ProviderName = "invite";
    public const string Purpose = "invite";
    public static readonly TimeSpan Lifespan = TimeSpan.FromDays(7);
}

public sealed class InviteTokenOptions : DataProtectionTokenProviderOptions
{
    public InviteTokenOptions()
    {
        Name = InviteTokenProvider.ProviderName;
        TokenLifespan = InviteTokenProvider.Lifespan;
    }
}

/// <summary>
/// Invites someone an admin added: a single-use link to a welcome page where they set their password (or use SSO),
/// emailed to them when SMTP is set up. A new invite replaces the last one. The email never carries a password.
/// </summary>
public sealed class Invites(UserManager<KeptUser> users, KeptDbContext db, IEmailSender email, IOptions<OidcOptions> oidc, TimeProvider clock, ILogger<Invites> log)
{
    /// <summary>The guide a new person reads first; the welcome page links to it too.</summary>
    public const string GuideUrl = "https://github.com/haimbell/kept/blob/main/docs/getting-started.md";

    public async Task<InviteDto> SendAsync(KeptUser person, string inviter, string baseUrl, CancellationToken ct)
    {
        // A fresh stamp: any earlier link for this person stops working.
        await users.UpdateSecurityStampAsync(person);
        var token = await users.GenerateUserTokenAsync(person, InviteTokenProvider.ProviderName, InviteTokenProvider.Purpose);
        var link = $"{baseUrl}/welcome?user={person.Id}&token={Uri.EscapeDataString(token)}";
        var expires = clock.GetUtcNow() + InviteTokenProvider.Lifespan;
        if (!email.Enabled)
        {
            return new InviteDto(false, "not-configured", link, expires);
        }

        var org = await db.Organisations.AsNoTracking().Where(o => o.Id == person.OrgId).Select(o => o.Name).SingleAsync(ct);
        var sso = oidc.Value.Enabled ? oidc.Value.DisplayName : null;
        try
        {
            await email.SendAsync(InviteEmail.For(person, inviter, org, link, baseUrl, sso), ct);
            return new InviteDto(true, null, link, expires);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            log.LogWarning(e, "The invite email to user {UserId} wasn't sent", person.Id);
            return new InviteDto(false, "failed", link, expires);
        }
    }

    /// <summary>The person the link is for, or null when it is wrong, used or out of date.</summary>
    public async Task<KeptUser?> CheckAsync(Guid userId, string? token)
    {
        var user = await users.FindByIdAsync(userId.ToString());
        return user is not null && !string.IsNullOrEmpty(token)
            && await users.VerifyUserTokenAsync(user, InviteTokenProvider.ProviderName, InviteTokenProvider.Purpose, token)
            ? user
            : null;
    }
}

public sealed class InvitesModule : IEndpointModule, IServiceModule
{
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        new IdentityBuilder(typeof(KeptUser), typeof(IdentityRole<Guid>), services).AddTokenProvider<InviteTokenProvider>(InviteTokenProvider.ProviderName);
        services.AddScoped<Invites>();
    }

    public void Map(IEndpointRouteBuilder app)
    {
        var invite = app.MapGroup("/api/auth/invite");

        // 410 for a link that is wrong, used or out of date: the page says to ask for a new one.
        invite.MapGet("/", async (Guid user, string token, Invites invites, KeptDbContext db, IOptions<OidcOptions> oidc) =>
        {
            if (await invites.CheckAsync(user, token) is not { } person)
            {
                return Gone();
            }

            var org = await db.Organisations.AsNoTracking().Where(o => o.Id == person.OrgId).Select(o => o.Name).SingleAsync();
            return Results.Ok(new InviteInfoDto(person.DisplayName, person.Email ?? "", org, oidc.Value.Enabled ? oidc.Value.DisplayName : null));
        });

        // Sets their password and signs them in. Changing the password changes the stamp, so the link works once.
        invite.MapPost("/", async (AcceptInviteRequest request, Invites invites, UserManager<KeptUser> users, SignInManager<KeptUser> signIn, KeptDbContext db, LastActive lastActive, CancellationToken ct) =>
        {
            if (await invites.CheckAsync(request.UserId, request.Token) is not { } person)
            {
                return Gone();
            }

            var password = request.Password ?? "";
            var weak = new List<string>();
            foreach (var validator in users.PasswordValidators)
            {
                var checkedPassword = await validator.ValidateAsync(users, person, password);
                weak.AddRange(checkedPassword.Errors.Select(e => e.Description));
            }

            if (password.Length == 0 || weak.Count > 0)
            {
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["password"] = weak.Count > 0 ? [.. weak] : ["Give a password."] });
            }

            // Someone added before invites had a one-time password: the link replaces it.
            if (await users.HasPasswordAsync(person))
            {
                await users.RemovePasswordAsync(person);
            }

            var added = await users.AddPasswordAsync(person, password);
            if (!added.Succeeded)
            {
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["password"] = [.. added.Errors.Select(e => e.Description)] });
            }

            person.EmailConfirmed = true;
            person.MustChangePassword = false;
            await users.UpdateAsync(person);
            await signIn.SignInAsync(person, isPersistent: true);
            await lastActive.TouchAsync(db, person.Id, ct);
            return Results.Ok(await AuthEndpoints.LoadCurrentUser(person, users, db, signedInWithSso: false));
        });
    }

    private static IResult Gone() =>
        Results.Problem(statusCode: StatusCodes.Status410Gone, title: "This invite link was used or is out of date. Ask your admin for a new one.", type: "invite-gone");
}

/// <summary>The invite email, in the invited person's language (the organisation's default when they were added).</summary>
public static class InviteEmail
{
    public static EmailMessage For(KeptUser person, string inviter, string org, string link, string baseUrl, string? sso)
    {
        var he = person.Language == "he";
        var first = person.DisplayName.Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? person.DisplayName;
        var days = (int)InviteTokenProvider.Lifespan.TotalDays;
        var subject = he ? $"{inviter} מזמין/ה אותך להצטרף ל-{org} ב-Kept" : $"{inviter} invited you to join {org} on Kept";
        string[] lines = he
            ?
            [
                $"שלום {first},",
                $"{inviter} הזמין/ה אותך להצטרף ל-{org} ב-Kept. Kept מתכנן לך את היום מתוך היומן, המייל וכלי העבודה, כדי שיהיה ברור מה נכנס היום ומה לא.",
                "הכניסה הראשונה: בקישור הזה בוחרים סיסמה ונכנסים.",
                $"הקישור עובד פעם אחת, במשך {days} ימים." + (sso is null ? "" : $" אפשר גם להיכנס עם {sso} ב-{baseUrl}/login."),
                $"מה עושים בעשר הדקות הראשונות: {Invites.GuideUrl}",
            ]
            :
            [
                $"Hi {first},",
                $"{inviter} invited you to join {org} on Kept. Kept plans your day from your calendar, email and work tools, so you can see what fits today and what doesn't.",
                "Use this link to sign in for the first time and choose your password.",
                $"The link works once, for {days} days." + (sso is null ? "" : $" You can also sign in with {sso} at {baseUrl}/login."),
                $"What to do in your first ten minutes: {Invites.GuideUrl}",
            ];
        var button = he ? "כניסה ל-Kept" : "Sign in to Kept";
        var text = string.Join("\n\n", lines[..3]) + $"\n\n{link}\n\n" + string.Join("\n\n", lines[3..]) + "\n";

        static string e(string text) => WebUtility.HtmlEncode(text);
        var dir = he ? "rtl" : "ltr";
        var html = $"""
            <!doctype html>
            <html lang="{(he ? "he" : "en")}" dir="{dir}"><body style="margin:0;padding:24px;background:#fafaf9;font-family:Inter,system-ui,sans-serif;font-size:15px;line-height:1.5;color:#18181b">
            <div style="max-width:520px;margin:0 auto;background:#fff;border:1px solid #e4e4e7;border-radius:12px;padding:28px">
            <p style="margin:0 0 20px;font-weight:700;font-size:18px">Kept</p>
            <p>{e(lines[0])}</p>
            <p>{e(lines[1])}</p>
            <p>{e(lines[2])}</p>
            <p style="margin:24px 0"><a href="{e(link)}" style="display:inline-block;background:#6938ef;color:#fff;text-decoration:none;font-weight:600;padding:12px 20px;border-radius:8px">{e(button)}</a></p>
            <p style="color:#52525b;font-size:13px">{e(lines[3])}</p>
            <p style="color:#52525b;font-size:13px"><a href="{e(Invites.GuideUrl)}" style="color:#6938ef">{e(he ? "מה עושים בעשר הדקות הראשונות" : "What to do in your first ten minutes")}</a></p>
            </div></body></html>
            """;
        return new EmailMessage(person.Email ?? "", person.DisplayName, subject, text, html);
    }
}
