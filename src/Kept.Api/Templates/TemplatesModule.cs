using System.Globalization;
using System.Security.Claims;
using Kept.Api.Member;
using Kept.Api.Platform;
using Kept.Api.Setup;
using Kept.Api.Sources;
using Kept.Api.Teams;
using Kept.Core.Localisation;
using Kept.Infrastructure.Identity;
using Kept.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace Kept.Api.Templates;

public sealed record PolicyTemplateDto(string Key, string Name, string Description, PolicyInput Fields, bool Applied);

/// <param name="Days">The days it falls on in the caller's own working week.</param>
/// <param name="DayPattern">How those days follow a working week, for a screen that is still choosing it (the setup wizard).</param>
/// <param name="WindowStart">"12:00", or null for no window.</param>
public sealed record ConstantTemplateDto(string Key, string Name, int DurationMinutes, IReadOnlyList<DayOfWeek> Days, DayPattern DayPattern, string? WindowStart, string? WindowEnd);

public sealed record TeamTemplateDto(
    string Key, string Name, string Description, int TargetMin, int TargetMax, string TargetNote,
    IReadOnlyList<RecurringRange> Recurring, IReadOnlyList<ConstantTemplateDto> Constants, IReadOnlyList<string> Policies);

public sealed record TemplatesDto(IReadOnlyList<PolicyTemplateDto> Policies, IReadOnlyList<TeamTemplateDto> Teams, IReadOnlyList<ConstantTemplateDto> Constants);

/// <param name="TeamId">The team whose range to set; null sets the organisation's.</param>
/// <param name="Recurring">Also add the template's recurring work to the caller's own week.</param>
/// <param name="Policies">Also add the template's policies that aren't there yet (admins only; skipped for others).</param>
public sealed record ApplyTeamTemplateRequest(Guid? TeamId, bool Recurring, bool Policies);

/// <summary>
/// <c>/api/templates</c>: the catalog in the caller's language (<c>?lang=</c> overrides their setting), and adding
/// from it. Everything added is an ordinary policy, range, recurring item or constant, edited and deleted as usual.
/// </summary>
public sealed class TemplatesModule : IEndpointModule
{
    public void Map(IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/templates").RequireAuthorization();

        group.MapGet("/", async (string? lang, ClaimsPrincipal p, UserManager<KeptUser> users, KeptDbContext db, CancellationToken ct) =>
        {
            var me = await Actor.LoadAsync(p, users, db);
            var language = await LanguageAsync(db, me, lang, ct);
            var week = await TemplateWriter.WorkDaysAsync(db, me.Id, ct);
            var crm = await TemplateWriter.CrmConnectedAsync(db, ct);
            var applied = (await db.ResponsePolicies.AsNoTracking().Where(x => x.TemplateKey != null).Select(x => x.TemplateKey!).ToListAsync(ct)).ToHashSet();
            return Results.Ok(new TemplatesDto(
                [.. TemplateCatalog.Policies.Select(t => new PolicyTemplateDto(t.Key, t.Name.In(language), t.Description.In(language), t.For(language), applied.Contains(t.Key)))],
                [.. TemplateCatalog.Teams.Select(t => new TeamTemplateDto(
                    t.Key, t.Name.In(language), t.Description.In(language), t.TargetMin, t.TargetMax, t.TargetNote.In(language),
                    [.. t.Recurring.Where(r => crm || !r.NeedsCrm).Select(r => new RecurringRange(r.Title.In(language), r.MinHours, r.MaxHours, r.Note.In(language)))],
                    [.. t.Constants.Select(k => ConstantDto(TemplateCatalog.Constant(k)!, language, week))],
                    t.Policies))],
                [.. TemplateCatalog.GenericConstants.Select(k => ConstantDto(TemplateCatalog.Constant(k)!, language, week))]));
        });

        group.MapPost("/policies/{key}", async (string key, string? lang, ClaimsPrincipal p, UserManager<KeptUser> users, KeptDbContext db, CancellationToken ct) =>
        {
            var me = await Actor.LoadAsync(p, users, db);
            if (!me.IsAdmin) return Results.Forbid();
            if (TemplateCatalog.Policy(key) is not { } template) return Results.NotFound();
            var (policy, added) = await TemplateWriter.PolicyAsync(db, me.OrgId, template, await LanguageAsync(db, me, lang, ct), ct);
            await db.SaveChangesAsync(ct);
            var dto = PoliciesModule.ToDto(policy, null);
            return added ? Results.Created($"/api/policies/{policy.Id}", dto) : Results.Ok(dto);
        });

        group.MapPost("/teams/{key}/apply", async (string key, ApplyTeamTemplateRequest request, string? lang, ClaimsPrincipal p, UserManager<KeptUser> users,
            KeptDbContext db, CancellationToken ct) =>
        {
            var me = await Actor.LoadAsync(p, users, db);
            if (!me.IsManager) return Results.Forbid();
            if (TemplateCatalog.Team(key) is not { } template) return Results.NotFound();
            if (request.TeamId is { } teamId)
            {
                if (!await db.Teams.AnyAsync(t => t.Id == teamId, ct)) return Results.NotFound();
                if (!me.IsAdmin && !await me.CanManageTeamAsync(db, teamId, ct)) return Results.Forbid();
            }
            else if (!me.IsAdmin)
            {
                // The organisation's range is the admins' to set, as on the Targets screen.
                return Results.Forbid();
            }

            var language = await LanguageAsync(db, me, lang, ct);
            await TemplateWriter.RangeAsync(db, me.OrgId, request.TeamId, template.TargetMin, template.TargetMax, template.TargetNote.In(language), ct);
            if (request.Recurring)
            {
                await TemplateWriter.RecurringAsync(db, me.OrgId, me.Id, template.Recurring, language, await TemplateWriter.CrmConnectedAsync(db, ct), ct);
            }

            if (request.Policies && me.IsAdmin)
            {
                foreach (var policyKey in template.Policies)
                {
                    await TemplateWriter.PolicyAsync(db, me.OrgId, TemplateCatalog.Policy(policyKey)!, language, ct);
                }
            }

            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        });

        group.MapPost("/constants/{key}", async (string key, string? lang, ClaimsPrincipal p, UserManager<KeptUser> users, KeptDbContext db, TimeProvider clock, CancellationToken ct) =>
        {
            var me = await Actor.LoadAsync(p, users, db);
            if (TemplateCatalog.Constant(key) is not { } template) return Results.NotFound();
            var (constant, added) = await TemplateWriter.ConstantAsync(db, me.OrgId, me.Id, template, await LanguageAsync(db, me, lang, ct), ct);
            if (constant is null)
            {
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["name"] = ["Up to 30 constants."] });
            }

            await db.SaveChangesAsync(ct);
            var dto = ConstantsModule.Dto(constant, me.Today(clock));
            return added ? Results.Created($"/api/constants/{constant.Id}", dto) : Results.Ok(dto);
        });
    }

    private static ConstantTemplateDto ConstantDto(ConstantTemplate c, string language, IReadOnlyList<DayOfWeek> week) => new(
        c.Key, c.Name.In(language), c.DurationMinutes, c.Days.In(week), c.Days,
        c.WindowStart?.ToString("HH:mm", CultureInfo.InvariantCulture), c.WindowEnd?.ToString("HH:mm", CultureInfo.InvariantCulture));

    /// <summary>The asked language when Kept has it, else the person's own.</summary>
    private static async Task<string> LanguageAsync(KeptDbContext db, Actor me, string? asked, CancellationToken ct) =>
        asked is not null && Languages.IsSupported(asked)
            ? asked
            : await db.Users.Where(u => u.Id == me.Id).Select(u => u.Language).SingleAsync(ct);
}
