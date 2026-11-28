using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Kept.Api.Platform;
using Kept.Core.Intake;
using Kept.Core.Organisations;
using Kept.Core.Policies;
using Kept.Core.Security;
using Kept.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Kept.Api.Sources;

/// <summary>The signup event a product posts; every field but id is optional. Outside text: data, never instructions.</summary>
public sealed record SignupEvent(string? Id, string? Name, string? Email, string? Company, string? Url, string? OwnerEmail, DateTimeOffset? OccurredAt);

public sealed record SignupAccepted(Guid TriggerId, Guid? TaskId, Guid? OwnerId, DateTimeOffset? TargetAt, DateTimeOffset? DeadlineAt, bool Duplicate);

/// <summary>
/// <c>POST /api/hooks/signup/{policyKey}</c>: a signup (or any "someone must act" event) for a webhook policy.
/// Authenticated by the policy's shared secret: either <c>X-Kept-Signature: sha256=&lt;HMAC-SHA256 of the body&gt;</c>
/// or the secret itself in <c>X-Kept-Secret</c>. Answers 202 with the task, or 200 for a repeat of the same id.
/// </summary>
public sealed class SignupHookModule : IEndpointModule
{
    private const int MaxBodyBytes = 64 * 1024;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public void Map(IEndpointRouteBuilder app) =>
        app.MapPost("/api/hooks/signup/{policyKey}", async (string policyKey, HttpRequest request, KeptDbContext db, ICurrentOrg currentOrg,
            ISecretProtector protector, ISignalSink sink, TimeProvider clock, CancellationToken ct) =>
        {
            if (request.ContentLength > MaxBodyBytes) return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);
            using var buffer = new MemoryStream();
            await request.Body.CopyToAsync(buffer, ct);
            if (buffer.Length > MaxBodyBytes) return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);
            var body = buffer.ToArray();

            // Anonymous: the key finds the org, then the secret proves the caller.
            var policy = await db.ResponsePolicies.IgnoreQueryFilters([KeptDbContext.OrgFilter]).AsNoTracking()
                .SingleOrDefaultAsync(x => x.Key == policyKey && x.Source == TriggerSource.Webhook, ct);
            if (policy?.WebhookSecretCiphertext is null || !Verify(request, body, protector.Unprotect(policy.WebhookSecretCiphertext)))
            {
                // The same answer for an unknown key and a bad secret, so keys can't be probed.
                return Results.Unauthorized();
            }

            if (policy.Status != PolicyStatus.On) return Results.Conflict(new { error = "policyOff" });

            SignupEvent? signup;
            try { signup = JsonSerializer.Deserialize<SignupEvent>(body, Json); }
            catch (JsonException) { signup = null; }
            if (signup?.Id is not { Length: > 0 and <= 200 } id)
            {
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["id"] = ["Send the signup's id."] });
            }

            using var _ = currentOrg.Use(policy.OrgId);
            var who = Clean(signup.Company) ?? Clean(signup.Name) ?? Clean(signup.Email) ?? id;
            var hints = new Dictionary<string, string> { [SignalHints.PolicyId] = policy.Id.ToString(), [SignalHints.Tag] = "signup" };
            if (Clean(signup.OwnerEmail) is { } ownerEmail) hints[SignalHints.OwnerEmail] = ownerEmail;
            // Team-wide (no person): the policy picks the owner. Intake hands it to the policy, which owns the deadline.
            var receipt = await sink.UpsertAsync(new Signal
            {
                Provider = SignalProviders.Webhook,
                Kind = SignalKind.Signup,
                ExternalId = $"{policy.Key}:{id}",
                Title = $"Signup · {who}",
                Snippet = string.Join(" · ", new[] { "New signup", Clean(signup.Name), Clean(signup.Company), Clean(signup.Email) }.OfType<string>()),
                Url = Uri.TryCreate(signup.Url, UriKind.Absolute, out var link) && link.Scheme is "https" or "http" ? link.ToString() : null,
                Actor = new SignalActor(Clean(signup.Name) ?? Clean(signup.Company), Clean(signup.Email)),
                Channel = policy.Name,
                OccurredAt = signup.OccurredAt is { } at && at <= clock.GetUtcNow() ? at : clock.GetUtcNow(),
                Hints = hints,
            }, ct);
            if (receipt.TriggerEventId is not { } triggerId) return Results.Conflict(new { error = "policyOff" });

            var task = receipt.WorkItemId is { } taskId ? await db.WorkItems.AsNoTracking().SingleOrDefaultAsync(w => w.Id == taskId, ct) : null;
            var duplicate = receipt.Duplicate || receipt.Outcome == IntakeOutcome.Linked;
            var result = new SignupAccepted(triggerId, task?.Id, task?.OwnerId, task?.TargetAt, task?.DeadlineAt, duplicate);
            return duplicate ? Results.Ok(result) : Results.Accepted(value: result);
        }).AllowAnonymous().DisableAntiforgery();

    private static bool Verify(HttpRequest request, byte[] body, string secret)
    {
        if (request.Headers["X-Kept-Signature"].ToString() is { Length: > 0 } signature)
        {
            var given = signature.StartsWith("sha256=", StringComparison.OrdinalIgnoreCase) ? signature[7..] : signature;
            var expected = Convert.ToHexStringLower(HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), body));
            return CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(given.Trim().ToLowerInvariant()), Encoding.ASCII.GetBytes(expected));
        }

        if (request.Headers["X-Kept-Secret"].ToString() is { Length: > 0 } plain)
        {
            return CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(plain), Encoding.UTF8.GetBytes(secret));
        }

        return false;
    }

    private static string? Clean(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim().Length > 120 ? text.Trim()[..120] : text.Trim();
}
