using System.Security.Claims;
using System.Text.RegularExpressions;
using Kept.Api.Auth;
using Kept.Api.Platform;
using Kept.Infrastructure.Identity;
using Kept.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace Kept.Api.Setup;

/// <param name="Step">The step to resume; null keeps the saved one.</param>
/// <param name="Template">The team template key picked; null keeps the saved one.</param>
/// <param name="Done">True: the person finished or skipped the wizard, so the app stops sending them into it.</param>
public sealed record SetupProgressRequest(string? Step, string? Template, bool Done = false);

/// <summary>
/// The setup wizard's progress, per person and server-side so a refresh (or another browser) resumes at the same
/// step. Everyone has their own: an admin's wizard has the AI step, an invited member's is shorter. Finishing or
/// skipping sets <c>completedAt</c>; the steps stay reachable afterwards to finish what was skipped.
/// </summary>
public sealed partial class SetupProgressModule : IEndpointModule
{
    /// <summary>Every wizard step after the account, in order. Which of them a person sees is the web app's call.</summary>
    public static readonly string[] Steps = ["week", "connect", "ai", "chatbot", "start"];

    [GeneratedRegex("^[a-z][a-z0-9-]{0,63}$")]
    private static partial Regex TemplateKey();

    public void Map(IEndpointRouteBuilder app)
    {
        app.MapGet("/api/setup/progress", async (ClaimsPrincipal principal, UserManager<KeptUser> users, KeptDbContext db) =>
        {
            var me = await Actor.LoadAsync(principal, users, db);
            var user = await db.Users.AsNoTracking().SingleAsync(u => u.Id == me.Id);
            return SetupProgressDto.From(user);
        }).RequireAuthorization();

        app.MapPut("/api/setup/progress", async (SetupProgressRequest request, ClaimsPrincipal principal, UserManager<KeptUser> users, KeptDbContext db, TimeProvider clock) =>
        {
            var errors = new Dictionary<string, string[]>();
            if (request.Step is not null && !Steps.Contains(request.Step, StringComparer.Ordinal))
            {
                errors["step"] = [$"Use one of: {string.Join(", ", Steps)}."];
            }

            if (request.Template is not null && !TemplateKey().IsMatch(request.Template))
            {
                errors["template"] = ["Use a team template key, like \"support\"."];
            }

            if (errors.Count > 0)
            {
                return Results.ValidationProblem(errors);
            }

            var me = await Actor.LoadAsync(principal, users, db);
            var user = await db.Users.SingleAsync(u => u.Id == me.Id);
            user.SetupStep = request.Step ?? user.SetupStep;
            user.SetupTemplate = request.Template ?? user.SetupTemplate;
            if (request.Done)
            {
                // Postgres keeps microseconds: round here so this reply says what /api/me will read back.
                var now = clock.GetUtcNow();
                user.SetupCompletedAt ??= now.AddTicks(-(now.Ticks % TimeSpan.TicksPerMicrosecond));
            }

            await db.SaveChangesAsync();
            return Results.Ok(SetupProgressDto.From(user));
        }).RequireAuthorization();
    }
}
