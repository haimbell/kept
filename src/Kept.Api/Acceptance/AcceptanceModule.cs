using System.Security.Claims;
using Kept.Api.Notifications;
using Kept.Api.Platform;
using Kept.Core.Organisations;
using Kept.Infrastructure.Identity;
using Kept.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace Kept.Api.Acceptance;

/// <param name="Via">"push" when the person came from a notification, else "app".</param>
public sealed record SeenRequest(string? Via = null);

public sealed record CantByThenRequest(string? Reason);

/// <summary>
/// Replies to a task someone gave you (rules in <see cref="AcceptanceService"/>; Accept and Pick a time are
/// POST /api/tasks/{id}/commit): POST /api/tasks/{id}/seen logs that you opened it, POST /api/tasks/{id}/cant-by-then
/// hands it back with your reason. POST /api/acceptance/answer is the push's Accept button: the single-use token sent
/// with that push is the credential, as for check-ins (404 unknown, 410 used or expired, 400 not an answer).
/// </summary>
public sealed class AcceptanceModule : IEndpointModule
{
    public const string AnswerPath = "/api/acceptance/answer";

    public void Map(IEndpointRouteBuilder app)
    {
        app.MapPost("/api/tasks/{id:guid}/seen", async (Guid id, SeenRequest? request, ClaimsPrincipal principal, UserManager<KeptUser> users, KeptDbContext db,
            AcceptanceService acceptance, CancellationToken ct) =>
        {
            var me = await Actor.LoadAsync(principal, users, db);
            // Only a task waiting for your reply is logged; anything else is simply not news.
            await acceptance.SeenAsync(me, id, request?.Via ?? "app", ct);
            return Results.NoContent();
        }).RequireAuthorization();

        app.MapPost("/api/tasks/{id:guid}/cant-by-then", async (Guid id, CantByThenRequest request, ClaimsPrincipal principal, UserManager<KeptUser> users, KeptDbContext db,
            AcceptanceService acceptance, CancellationToken ct) =>
        {
            var me = await Actor.LoadAsync(principal, users, db);
            var result = await acceptance.CantByThenAsync(me, id, request.Reason, ct);
            return result.Ok ? Results.NoContent() : result.ToHttp();
        }).RequireAuthorization();

        app.MapPost(AnswerPath, async (CheckInAnswerInput input, ClaimsPrincipal principal, UserManager<KeptUser> users, KeptDbContext db, ICurrentOrg currentOrg,
            AcceptanceService acceptance, TimeProvider clock, CancellationToken ct) =>
        {
            if (input.Token is not { Length: > 20 and < 200 } token || input.Action is not { Length: > 0 and < 20 } action)
            {
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["token"] = ["Give the push's token and the chosen action."] });
            }

            var hash = CheckInService.Hash(token);
            var found = await db.TaskAcceptances.IgnoreQueryFilters([KeptDbContext.OrgFilter]).AsNoTracking()
                .Where(a => a.TokenHash == hash).Select(a => new { a.Id, a.OrgId, a.UserId, a.WorkItemId }).SingleOrDefaultAsync(ct);
            if (found is null)
            {
                return Results.NotFound();
            }

            if (principal.Identity?.IsAuthenticated == true && users.GetUserId(principal) is { } signedIn && signedIn != found.UserId.ToString())
            {
                return Results.Forbid();
            }

            using var _ = currentOrg.Use(found.OrgId);
            var answer = await acceptance.AnswerAsync(found.Id, action, ct);
            return answer.Status switch
            {
                CheckInAnswerStatus.Ok or CheckInAnswerStatus.Failed => Results.Ok(new CheckInAnswerDto(answer.Text, answer.Url)),
                CheckInAnswerStatus.Gone => Results.Json(new CheckInAnswerDto(answer.Text, answer.Url), statusCode: StatusCodes.Status410Gone),
                CheckInAnswerStatus.Invalid => Results.ValidationProblem(new Dictionary<string, string[]> { ["action"] = ["Not an answer to this push."] }),
                _ => Results.NotFound(),
            };
        }).AllowAnonymous();
    }
}

public sealed class AcceptanceServicesModule : IServiceModule
{
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddScoped<AcceptanceService>();
        services.AddScoped<AcceptanceReminders>();
    }
}
