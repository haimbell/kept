using Kept.Core.Ai;

namespace Kept.Api.Ai;

/// <summary>Where one call goes: the provider kind, its endpoint, the decrypted key and the model.</summary>
public sealed record AiTarget(AiProviderKind Kind, string? Endpoint, string? ApiKey, string Model);

public sealed record AiMessage(string Role, string Text);

/// <param name="Effort">low, medium or high, where the model supports it.</param>
public sealed record AiChatRequest(string System, IReadOnlyList<AiMessage> Messages, int MaxTokens = 2000, string? Effort = null);

/// <param name="Refused">The model declined (a safety refusal); the text may be empty.</param>
public sealed record AiChatResult(string Text, int InputTokens, int OutputTokens, int CachedTokens, bool Refused = false);

public sealed record AiEmbedResult(IReadOnlyList<float[]> Vectors, int InputTokens);

/// <summary>Why a key check failed: the key was refused, the endpoint couldn't be reached, or anything else.</summary>
public enum AiKeyProblem
{
    Rejected,
    Unreachable,
    Failed,
}

/// <summary>
/// The one seam to the model vendors. <see cref="AiGateway"/> is the only caller of the metered calls, so every
/// token is counted; <see cref="CheckKeyAsync"/> lists models only, which costs nothing. Tests replace this with a
/// fake and make no live calls.
/// </summary>
public interface IAiClient
{
    Task<AiChatResult> ChatAsync(AiTarget target, AiChatRequest request, CancellationToken ct);

    Task<AiEmbedResult> EmbedAsync(AiTarget target, IReadOnlyList<string> inputs, CancellationToken ct);

    /// <summary>Whether the key works, by listing the vendor's models (no tokens used). Null: it works.</summary>
    Task<AiKeyProblem?> CheckKeyAsync(AiTarget target, CancellationToken ct);
}
