using Kept.Core.Ai;

namespace Kept.Api.Ai;

/// <summary>
/// The price table Kept ships, per million tokens (USD). Admins override any model on the provider's own price list;
/// models not listed here or there cost 0 (local models), so an unknown model never blocks a call.
/// </summary>
public static class AiPrices
{
    /// <summary>The default chat model for Anthropic providers: the current Opus.</summary>
    public const string DefaultClaudeModel = "claude-opus-5-5";

    public static readonly string[] ClaudeModels = ["claude-opus-5-5", "claude-sonnet-5-5", "claude-haiku-5-5"];

    public static readonly IReadOnlyList<ModelPrice> Defaults =
    [
        new() { Model = "claude-fable-5-1", InputPerMillion = 10m, OutputPerMillion = 50m, CachedPerMillion = 0.25m },
        new() { Model = "claude-opus-5-5", InputPerMillion = 4m, OutputPerMillion = 20m, CachedPerMillion = 0.20m },
        new() { Model = "claude-sonnet-5-5", InputPerMillion = 2m, OutputPerMillion = 10m, CachedPerMillion = 0.20m },
        new() { Model = "claude-haiku-5-5", InputPerMillion = 0.10m, OutputPerMillion = 0.50m, CachedPerMillion = 0.01m },
    ];

    public static ModelPrice? Find(AiProvider? provider, string model) =>
        provider?.Prices.FirstOrDefault(p => string.Equals(p.Model, model, StringComparison.OrdinalIgnoreCase))
        ?? Defaults.FirstOrDefault(p => string.Equals(p.Model, model, StringComparison.OrdinalIgnoreCase));

    public static decimal Cost(ModelPrice? price, int input, int output, int cached, int speechCharacters = 0) =>
        price is null
            ? 0m
            : (input * price.InputPerMillion + output * price.OutputPerMillion + cached * price.CachedPerMillion
               + speechCharacters * price.SpeechPerMillionCharacters) / 1_000_000m;
}
