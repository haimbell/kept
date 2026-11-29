using System.Data;
using Kept.Api.Auth;
using Kept.Api.Platform;
using Kept.Api.Templates;
using Kept.Core.Localisation;
using Kept.Core.Organisations;
using Kept.Infrastructure.Identity;
using Kept.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Kept.Api.Setup;

/// <summary>
/// First run: creates the organisation (or solo space), its defaults (see <see cref="TemplateWriter.SeedDefaultsAsync"/>) and its
/// first admin. Works exactly once per install.
/// </summary>
public static class SetupEndpoints
{
    public sealed record SetupStatus(bool NeedsSetup);

    public sealed record SetupRequest(
        string OrgName,
        string Mode,
        string DisplayName,
        string Email,
        string Password,
        string Language,
        string TimeZone);

    public static void MapSetupEndpoints(this IEndpointRouteBuilder app)
    {
        var setup = app.MapGroup("/api/setup");

        setup.MapGet("/", async (KeptDbContext db) =>
            new SetupStatus(NeedsSetup: !await db.Organisations.AnyAsync()));

        setup.MapPost("/", async (
            SetupRequest request,
            KeptDbContext db,
            UserManager<KeptUser> users,
            RoleManager<IdentityRole<Guid>> roles,
            SignInManager<KeptUser> signIn,
            ICurrentOrg currentOrg,
            CancellationToken ct) =>
        {
            var errors = Validate(request, out var mode);
            if (errors.Count > 0)
            {
                return Results.ValidationProblem(errors);
            }

            try
            {
                await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable);
                if (await db.Organisations.AnyAsync())
                {
                    return Results.Conflict();
                }

                var org = new Organisation
                {
                    Name = request.OrgName.Trim(),
                    Mode = mode,
                    TimeZone = request.TimeZone,
                    DefaultLanguage = request.Language,
                };
                db.Organisations.Add(org);
                await db.SaveChangesAsync();

                // Usable from the first minute: the org-wide healthy range and the default policies, all editable.
                using (currentOrg.Use(org.Id))
                {
                    await TemplateWriter.SeedDefaultsAsync(db, org.Id, org.DefaultLanguage, ct);
                    await db.SaveChangesAsync(ct);
                }

                foreach (var role in Roles.All)
                {
                    if (!await roles.RoleExistsAsync(role))
                    {
                        await roles.CreateAsync(new IdentityRole<Guid>(role));
                    }
                }

                var user = new KeptUser
                {
                    OrgId = org.Id,
                    UserName = request.Email.Trim(),
                    Email = request.Email.Trim(),
                    DisplayName = request.DisplayName.Trim(),
                    Language = request.Language,
                    TimeZone = request.TimeZone,
                };
                var created = await users.CreateAsync(user, request.Password);
                if (!created.Succeeded)
                {
                    return Results.ValidationProblem(created.Errors
                        .GroupBy(e => e.Code.Contains("Password") ? "password" : "email")
                        .ToDictionary(g => g.Key, g => g.Select(e => e.Description).ToArray()));
                }

                await users.AddToRolesAsync(user, [Roles.Admin, Roles.Manager, Roles.Member]);
                await tx.CommitAsync();

                await signIn.SignInAsync(user, isPersistent: true);
                return Results.Created("/api/me", await AuthEndpoints.LoadCurrentUser(user, users, db, signedInWithSso: false));
            }
            catch (Exception ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.SerializationFailure }
                                        || ex is PostgresException { SqlState: PostgresErrorCodes.SerializationFailure })
            {
                // Two setups raced; the other one won.
                return Results.Conflict();
            }
        });
    }

    private static Dictionary<string, string[]> Validate(SetupRequest request, out OrgMode mode)
    {
        var errors = new Dictionary<string, string[]>();
        mode = OrgMode.Organisation;

        if (string.IsNullOrWhiteSpace(request.OrgName) || request.OrgName.Length > 200)
        {
            errors["orgName"] = ["Required, at most 200 characters."];
        }
        if (!Enum.TryParse(request.Mode, ignoreCase: true, out mode))
        {
            errors["mode"] = ["Must be 'organisation' or 'solo'."];
        }
        if (string.IsNullOrWhiteSpace(request.DisplayName) || request.DisplayName.Length > 200)
        {
            errors["displayName"] = ["Required, at most 200 characters."];
        }
        if (string.IsNullOrWhiteSpace(request.Email))
        {
            errors["email"] = ["Required."];
        }
        if (!Languages.IsSupported(request.Language))
        {
            errors["language"] = [$"Must be one of: {string.Join(", ", Languages.Supported)}."];
        }
        if (string.IsNullOrWhiteSpace(request.TimeZone) || !TimeZoneInfo.TryFindSystemTimeZoneById(request.TimeZone, out _))
        {
            errors["timeZone"] = ["Must be an IANA time zone, e.g. Europe/Malta."];
        }

        return errors;
    }
}

public sealed class SetupModule : IEndpointModule
{
    public void Map(IEndpointRouteBuilder app) => app.MapSetupEndpoints();
}
