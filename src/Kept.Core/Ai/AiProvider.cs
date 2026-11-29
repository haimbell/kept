using Kept.Core.Organisations;

namespace Kept.Core.Ai;

/// <summary>An AI model connection for the org: a vendor with the org's key, or any OpenAI-compatible endpoint.</summary>
public sealed class AiProvider : IOrgScoped
{
    public Guid Id { get; init; } = Guid.CreateVersion7();
    public Guid OrgId { get; init; }
    public AiProviderKind Kind { get; set; }
    public required string Name { get; set; }
    public string? Endpoint { get; set; }
    public List<string> Models { get; set; } = [];

    /// <summary>The API key, encrypted with Data Protection.</summary>
    public string? ApiKeyCiphertext { get; set; }

    /// <summary>
    /// What the last "Test key" said about the stored key. A new key (or a new kind or endpoint) is untested again.
    /// A refused key takes the provider out of routing until it is replaced, so AI features stay off rather than fail
    /// on every call; an unreachable provider is only a transient result and keeps routing.
    /// </summary>
    public AiKeyStatus KeyStatus { get; set; } = AiKeyStatus.Untested;

    public DateTimeOffset? KeyCheckedAt { get; set; }

    public List<ModelPrice> Prices { get; set; } = [];
    public List<string> EnabledFeatures { get; set; } = [];
    public bool Enabled { get; set; } = true;
    public DateTimeOffset CreatedAt { get; init; } = DateTimeOffset.UtcNow;
}

/// <summary>Editable price per million tokens for one model (local models: 0).</summary>
public sealed class ModelPrice
{
    public required string Model { get; set; }
    public decimal InputPerMillion { get; set; }
    public decimal OutputPerMillion { get; set; }
    public decimal CachedPerMillion { get; set; }
    public decimal SpeechPerMillionCharacters { get; set; }
}

public enum AiKeyStatus
{
    Untested = 0,
    Ok = 1,

    /// <summary>The vendor answered 401/403: wrong, revoked or for another provider.</summary>
    Rejected = 2,

    /// <summary>Network error, timeout, 429 or 5xx: try again.</summary>
    Unreachable = 3,

    /// <summary>Any other answer (e.g. 404 from a wrong endpoint).</summary>
    Failed = 4,
}

public enum AiProviderKind
{
    Anthropic = 0,
    OpenAi = 1,
    OpenAiCompatible = 2,
}
