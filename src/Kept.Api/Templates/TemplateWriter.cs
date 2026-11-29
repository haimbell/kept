using Kept.Api.Sources;
using Kept.Core.People;
using Kept.Core.Planning;
using Kept.Core.Policies;
using Kept.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Kept.Api.Templates;

/// <summary>
/// Turns templates into ordinary rows: policies, load ranges, recurring work and constants that people then edit
/// or delete like any other. Every method is idempotent: adding a template twice changes nothing the second time.
/// Callers save.
/// </summary>
public static class TemplateWriter
{
    /// <summary>The policy added from <paramref name="template"/>, or the one already added (Added is then false).</summary>
    public static async Task<(ResponsePolicy Policy, bool Added)> PolicyAsync(KeptDbContext db, Guid orgId, PolicyTemplate template, string language, CancellationToken ct)
    {
        var existing = await db.ResponsePolicies.FirstOrDefaultAsync(p => p.TemplateKey == template.Key, ct)
                       ?? db.ResponsePolicies.Local.FirstOrDefault(p => p.TemplateKey == template.Key);
        if (existing is not null)
        {
            return (existing, false);
        }

        var input = template.For(language);
        var policy = new ResponsePolicy { OrgId = orgId, Name = await FreeNameAsync(db, input.Name!, ct), TemplateKey = template.Key };
        PoliciesModule.Apply(policy, input);
        if (policy.Source == TriggerSource.Webhook)
        {
            // The URL is ready; the secret is made when someone asks for it (it is shown only then). Without one the hook refuses every call.
            policy.Key = await PoliciesModule.UniqueKeyAsync(db, PolicyMatch.Slug(policy.Name), ct);
        }

        db.ResponsePolicies.Add(policy);
        return (policy, true);
    }

    /// <summary>Sets the range of a team, or of the organisation when <paramref name="teamId"/> is null; an existing range is updated.</summary>
    public static async Task RangeAsync(KeptDbContext db, Guid orgId, Guid? teamId, int min, int max, string note, CancellationToken ct)
    {
        var scope = teamId is null ? LoadTargetScope.Organisation : LoadTargetScope.Team;
        var target = await db.LoadTargets.FirstOrDefaultAsync(t => t.Scope == scope && t.TeamId == teamId, ct);
        if (target is null)
        {
            db.LoadTargets.Add(new LoadTarget { OrgId = orgId, Scope = scope, TeamId = teamId, MinPercent = min, MaxPercent = max, Note = note });
            return;
        }

        target.MinPercent = min;
        target.MaxPercent = max;
        target.Note = note;
    }

    /// <summary>
    /// Adds the recurring work the person doesn't have yet (same title, any case), with its note; what they have stays as
    /// they set it. Work that needs the CRM (client check-ins) is left out without one: it would be an empty box.
    /// </summary>
    public static async Task RecurringAsync(KeptDbContext db, Guid orgId, Guid ownerId, IEnumerable<RecurringTemplate> recurring, string language, bool crm, CancellationToken ct)
    {
        var titles = (await db.RecurringWork.Where(r => r.OwnerId == ownerId && r.Active).Select(r => r.Title).ToListAsync(ct))
            .ToHashSet(StringComparer.CurrentCultureIgnoreCase);
        foreach (var r in recurring.Where(r => crm || !r.NeedsCrm))
        {
            var title = r.Title.In(language);
            if (!titles.Add(title))
            {
                continue;
            }

            var min = (int)Math.Round(r.MinHours * 60);
            var max = (int)Math.Round(r.MaxHours * 60);
            db.RecurringWork.Add(new RecurringWork
            {
                OrgId = orgId, OwnerId = ownerId, Title = title, Cadence = Cadence.Weekly,
                MinMinutes = min, TargetMinutes = (min + max) / 2, MaxMinutes = max, Note = r.Note.In(language),
            });
        }
    }

    /// <summary>A CRM is connected (Twenty now): client work can name real clients.</summary>
    public static Task<bool> CrmConnectedAsync(KeptDbContext db, CancellationToken ct) =>
        db.Connections.AsNoTracking().AnyAsync(c => c.Provider == Providers.Twenty && c.Status != Kept.Core.Integrations.ConnectionStatus.Disconnected, ct);

    /// <summary>
    /// The person's working days in the order their week runs: their saved hours, else the company week (which
    /// follows the company's time zone until it is set). What planning uses for them, so suggestions land on days they work.
    /// </summary>
    public static async Task<List<DayOfWeek>> WorkDaysAsync(KeptDbContext db, Guid userId, CancellationToken ct)
    {
        var saved = await db.WorkingHours.AsNoTracking().Where(h => h.UserId == userId).Select(h => h.Periods).SingleOrDefaultAsync(ct);
        if (saved is null)
        {
            var org = await db.Organisations.AsNoTracking().SingleAsync(o => o.Id == db.CurrentOrgId, ct);
            saved = org.Week();
        }

        return WorkingPeriod.OrderedDays(saved);
    }

    /// <summary>The person's constant from <paramref name="template"/>, or theirs of the same name (Added is then false). Null when they have the maximum.</summary>
    /// <remarks>Its days are the template's pattern in the person's own working week.</remarks>
    public static async Task<(Constant? Constant, bool Added)> ConstantAsync(KeptDbContext db, Guid orgId, Guid ownerId, ConstantTemplate template, string language, CancellationToken ct)
    {
        var name = template.Name.In(language);
        var mine = await db.Constants.Where(c => c.OwnerId == ownerId).ToListAsync(ct);
        if (mine.FirstOrDefault(c => string.Equals(c.Name, name, StringComparison.CurrentCultureIgnoreCase)) is { } existing)
        {
            return (existing, false);
        }

        if (mine.Count >= 30)
        {
            return (null, false);
        }

        // What the manager sees starts where a constant made by hand does; the person changes it on the Constants screen.
        var constant = new Constant
        {
            OrgId = orgId, OwnerId = ownerId, Name = name, Days = [.. template.Days.In(await WorkDaysAsync(db, ownerId, ct))],
            DurationMinutes = template.DurationMinutes, WindowStart = template.WindowStart, WindowEnd = template.WindowEnd,
        };
        db.Constants.Add(constant);
        return (constant, true);
    }

    /// <summary>
    /// A fresh organisation's defaults: the org-wide healthy range and the default policies, in the org's language.
    /// Client tiers are not seeded: a tier is a rule on a real domain or a CRM field, and the key-client policy's
    /// tier shows up in the tier choices as soon as it exists.
    /// </summary>
    public static async Task SeedDefaultsAsync(KeptDbContext db, Guid orgId, string language, CancellationToken ct)
    {
        await RangeAsync(db, orgId, null, TemplateCatalog.OrgTargetMin, TemplateCatalog.OrgTargetMax, TemplateCatalog.OrgTargetNote.In(language), ct);
        foreach (var key in TemplateCatalog.DefaultPolicies)
        {
            await PolicyAsync(db, orgId, TemplateCatalog.Policy(key)!, language, ct);
        }
    }

    private static async Task<string> FreeNameAsync(KeptDbContext db, string name, CancellationToken ct)
    {
        var taken = (await db.ResponsePolicies.Select(p => p.Name).ToListAsync(ct)).Concat(db.ResponsePolicies.Local.Select(p => p.Name))
            .ToHashSet(StringComparer.Ordinal);
        var free = name;
        for (var n = 2; taken.Contains(free); n++)
        {
            free = $"{name} ({n})";
        }

        return free;
    }
}
