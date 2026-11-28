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

public enum AiProviderKind
{
    Anthropic = 0,
    OpenAi = 1,
    OpenAiCompatible = 2,
}
