using Kept.Core.Ai;

namespace Kept.Api.Ai;

/// <summary>
/// The price table Kept ships, per million tokens (USD). Admins override any model on the provider's own price list.
/// A model priced nowhere costs 0 so an unknown model never blocks a call, but Settings → AI and spend lists it as
/// "no price set" (its spend isn't counted toward the budget) with a field to price it.
/// </summary>
public static class AiPrices
{
    /// <summary>The default chat model for Anthropic providers: the current Opus.</summary>
    public const string DefaultClaudeModel = "claude-opus-5-5";

    public static readonly string[] ClaudeModels = ["claude-opus-5-5", "claude-sonnet-5-5", "claude-haiku-5-5"];

    // Cached input: Kept meters cached prompt tokens apart from the rest. Where the vendor's cached rate wasn't read off
    // its page, cached is priced as full input, which can only overstate spend (a budget stops early, never late).
    private static ModelPrice P(string model, decimal input, decimal output, decimal? cached = null) =>
        new() { Model = model, InputPerMillion = input, OutputPerMillion = output, CachedPerMillion = cached ?? input };

    public static readonly IReadOnlyList<ModelPrice> Defaults =
    [
        P("claude-fable-5-1", 10m, 50m, 0.25m),
        P("claude-opus-5-5", 4m, 20m, 0.20m),
        P("claude-sonnet-5-5", 2m, 10m, 0.20m),
        P("claude-haiku-5-5", 0.10m, 0.50m, 0.01m),

        // OpenAI, Standard tier, short context (under 272K input tokens).
        // Source: https://developers.openai.com/api/docs/pricing (redirected from platform.openai.com/docs/pricing), read 2026-11-29.
        // gpt-5.6-sol is on a promotional price until 2026-11-30; re-check it.
        P("gpt-6-astra", 10m, 50m),
        P("gpt-6.2-astra", 8m, 40m),
        P("gpt-6.2-sol", 2m, 10m),
        P("gpt-6.1-sol", 2m, 10m),
        P("gpt-6.1-terra", 1m, 5m),
        P("gpt-6-sol", 2m, 10m),
        P("gpt-6-luna", 0.10m, 0.50m),
        P("gpt-5.6-sol", 4m, 20m),
        P("gpt-5.6-terra", 2m, 12m),
        P("gpt-5.6-luna", 0.20m, 1.20m),
        P("gpt-5.5", 5m, 30m),
        P("gpt-5.5-pro", 30m, 180m),
        P("gpt-5.4", 2.50m, 15m),
        P("gpt-5.4-pro", 30m, 180m),
        P("gpt-5.4-mini", 0.75m, 4.50m),
        P("gpt-5.4-nano", 0.20m, 1.25m),
        P("gpt-5.2", 1.75m, 14m),
        P("gpt-5.2-pro", 21m, 168m),
        P("gpt-5.1", 1.25m, 10m),
        P("gpt-5", 1.25m, 10m),
        P("gpt-5-mini", 0.25m, 2m),
        P("gpt-5-nano", 0.05m, 0.40m),
        P("gpt-5-pro", 15m, 120m),
        P("gpt-4.1", 2m, 8m),
        P("gpt-4.1-mini", 0.40m, 1.60m),
        P("gpt-4o", 2.50m, 10m),
        P("gpt-4o-mini", 0.15m, 0.60m),
        P("o3", 2m, 8m),
        P("o3-pro", 20m, 80m),

        // xAI Grok, text, under 200K prompt tokens (longer prompts cost double; not modelled).
        // Source: https://docs.x.ai/docs/models ("Text API Pricing"), read 2026-11-29.
        P("grok-4.7", 2m, 6m),
        P("grok-4.6", 2m, 6m),
        P("grok-4.5", 2m, 6m),
        P("grok-4.3", 1.25m, 2.50m),
        P("grok-4.20-0309-reasoning", 1.25m, 2.50m),
        P("grok-4.20-0309-non-reasoning", 1.25m, 2.50m),
        P("grok-4.20-multi-agent-0309", 1.25m, 2.50m),

        // Google Gemini, Standard, paid tier.
        // Source: https://aistudio.google.com/docs/pricing (redirected from ai.google.dev/gemini-api/docs/pricing), read 2026-11-29.
        // gemini-4-carbon/argon: the page's price from 2026-12-01 (was $2/$10). gemini-3.8/3.6-flash rise to $1.50/$7.50
        // on 2027-01-01; re-check then.
        P("gemini-4-carbon", 4m, 20m),
        P("gemini-4-argon", 4m, 20m),
        P("gemini-4-neon", 3m, 15m),
        P("gemini-4-hydrogen", 1.50m, 7.50m),
        P("gemini-3.8-flash", 0.75m, 3.75m),
        P("gemini-3.6-flash", 0.75m, 3.75m),
        P("gemini-3.5-flash-lite", 0.30m, 2.50m),
        // APPROXIMATE: the same page, but only a summary of its truncated lower half was read, not the table itself.
        P("gemini-3.1-pro-preview", 2m, 12m),
        P("gemini-3-flash-preview", 0.50m, 3m),
        P("gemini-3.1-flash-lite", 0.25m, 1.50m),
        P("gemini-2.5-flash-lite", 0.10m, 0.40m),
    ];

    /// <summary>Gemini's OpenAI-compatible listing may prefix ids with "models/"; prices are keyed by the bare name.</summary>
    private static string Bare(string model) => model.StartsWith("models/", StringComparison.OrdinalIgnoreCase) ? model[7..] : model;

    public static ModelPrice? Find(AiProvider? provider, string model) =>
        provider?.Prices.FirstOrDefault(p => string.Equals(Bare(p.Model), Bare(model), StringComparison.OrdinalIgnoreCase))
        ?? Defaults.FirstOrDefault(p => string.Equals(p.Model, Bare(model), StringComparison.OrdinalIgnoreCase));

    public static decimal Cost(ModelPrice? price, int input, int output, int cached, int speechCharacters = 0) =>
        price is null
            ? 0m
            : (input * price.InputPerMillion + output * price.OutputPerMillion + cached * price.CachedPerMillion
               + speechCharacters * price.SpeechPerMillionCharacters) / 1_000_000m;
}
