using System.Security.Claims;
using Kept.Api.Platform;
using Kept.Core.Organisations;
using Kept.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Kept.Infrastructure.Identity;

namespace Kept.Api.Notifications;

public sealed record CheckInAnswerInput(string? Token, string? Action);

public sealed record CheckInAnswerDto(string? Text, string? Url);

/// <summary>
/// <c>POST /api/check-ins/answer</c>: a check-in's answer from a push notification's button (the service worker posts
/// it). The single-use token sent with that one check-in is the credential: it names the person and the question, works
/// once, and only until the question expires (an hour or two). Only its hash is stored. A signed-in session of someone
/// else is refused. 404 for an unknown token, 410 once it was used, replaced or expired, 400 for an answer the
/// question doesn't have; 200 with what happened ("✓ Started 09:32") and where Kept shows it.
/// </summary>
public sealed class CheckInsModule : IEndpointModule
{
    public const string AnswerPath = "/api/check-ins/answer";

    public void Map(IEndpointRouteBuilder app) =>
        app.MapPost(AnswerPath, async (CheckInAnswerInput input, ClaimsPrincipal principal, UserManager<KeptUser> users, KeptDbContext db, ICurrentOrg currentOrg,
            CheckInService checkIns, CancellationToken ct) =>
        {
            if (input.Token is not { Length: > 20 and < 200 } token || input.Action is not { Length: > 0 and < 20 } action)
            {
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["token"] = ["Give the check-in's token and the chosen action."] });
            }

            var hash = CheckInService.Hash(token);
            var found = await db.CheckIns.IgnoreQueryFilters([KeptDbContext.OrgFilter]).AsNoTracking()
                .Where(c => c.TokenHash == hash).Select(c => new { c.Id, c.OrgId, c.UserId }).SingleOrDefaultAsync(ct);
            if (found is null)
            {
                return Results.NotFound();
            }

            if (principal.Identity?.IsAuthenticated == true && users.GetUserId(principal) is { } signedIn && signedIn != found.UserId.ToString())
            {
                return Results.Forbid();
            }

            using var _ = currentOrg.Use(found.OrgId);
            var answer = await checkIns.AnswerAsync(found.Id, action, "push", ct);
            return answer.Status switch
            {
                CheckInAnswerStatus.Ok or CheckInAnswerStatus.Failed => Results.Ok(new CheckInAnswerDto(answer.Text, answer.Url)),
                CheckInAnswerStatus.Gone => Results.Json(new CheckInAnswerDto(answer.Text, answer.Url), statusCode: StatusCodes.Status410Gone),
                CheckInAnswerStatus.Invalid => Results.ValidationProblem(new Dictionary<string, string[]> { ["action"] = ["Not an answer to this check-in."] }),
                _ => Results.NotFound(),
            };
        }).AllowAnonymous();
}
