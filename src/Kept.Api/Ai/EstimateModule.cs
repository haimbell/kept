using System.Security.Claims;
using Kept.Api.Platform;
using Kept.Infrastructure.Identity;
using Kept.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;

namespace Kept.Api.Ai;

/// <param name="TaskId">When given, the hint is also saved as the task's HintEffortSeconds (used only when nobody estimated).</param>
public sealed record EstimateRequest(string Title, string? Notes = null, Guid? TaskId = null);

/// <summary>POST /api/ai/estimate: effort, minimum block and context hints, shown beside the person's own values.</summary>
public sealed class EstimateModule : IEndpointModule
{
    public void Map(IEndpointRouteBuilder app) =>
        app.MapPost("/api/ai/estimate", async (EstimateRequest request, ClaimsPrincipal principal, UserManager<KeptUser> users, KeptDbContext db,
            AiFeaturesService features, CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(request.Title) || request.Title.Length > 300 || request.Notes?.Length > 10_000)
            {
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["title"] = ["Give a title of up to 300 characters."] });
            }

            var me = await Actor.LoadAsync(principal, users, db);
            var (error, hint) = await features.EstimateAsync(me, request.Title.Trim(), request.Notes, request.TaskId, ct);
            return hint is null ? AiFeaturesService.ToResult(error) : Results.Ok(hint);
        }).RequireAuthorization();
}
