using System.Text.Json;
using Kept.Api.Ai;
using Kept.Core.Ai;

namespace Kept.Api.Tests.Ai;

/// <summary>"Test key" turns the vendor's model listing into the models the admin can pick as the default.</summary>
public sealed class ModelListingTests
{
    private static IReadOnlyList<string> Models(string json, AiProviderKind kind)
    {
        using var doc = JsonDocument.Parse(json);
        return AiClient.ChatModels(doc.RootElement, kind);
    }

    [Fact]
    public void Anthropic_keeps_the_newest_first_order_it_lists()
    {
        Assert.Equal(["claude-opus-5-5", "claude-haiku-5-5"],
            Models("""{"data":[{"id":"claude-opus-5-5","type":"model"},{"id":"claude-haiku-5-5","type":"model"}],"has_more":false}""", AiProviderKind.Anthropic));
    }

    [Fact]
    public void OpenAI_shaped_listings_drop_models_that_do_not_chat_and_sort_by_name()
    {
        Assert.Equal(["gpt-5", "gpt-5-mini"], Models(
            """{"object":"list","data":[{"id":"text-embedding-3-small"},{"id":"gpt-5-mini"},{"id":"whisper-1"},{"id":"gpt-5"},{"id":"dall-e-3"},{"id":"tts-1"}]}""",
            AiProviderKind.OpenAi));
    }

    [Fact]
    public void Gemini_ids_lose_their_models_prefix_so_chat_gets_the_bare_name()
    {
        Assert.Equal(["gemini-2.5-flash", "gemini-2.5-pro"], Models(
            """{"object":"list","data":[{"id":"models/gemini-2.5-pro"},{"id":"models/gemini-embedding-001"},{"id":"models/gemini-2.5-flash"},{"id":"models/imagen-4.0-generate-001"}]}""",
            AiProviderKind.OpenAiCompatible));
    }

    [Fact]
    public void An_odd_listing_gives_no_models_rather_than_failing()
    {
        Assert.Empty(Models("""{"models":[]}""", AiProviderKind.OpenAiCompatible));
        Assert.Empty(Models("""{"data":[{"name":"x"},"y",{"id":42}]}""", AiProviderKind.OpenAiCompatible));
    }

    [Theory]
    [InlineData(401, AiKeyProblem.Rejected)]
    [InlineData(403, AiKeyProblem.Rejected)]
    [InlineData(429, AiKeyProblem.Unreachable)]
    [InlineData(408, AiKeyProblem.Unreachable)]
    [InlineData(500, AiKeyProblem.Unreachable)]
    [InlineData(503, AiKeyProblem.Unreachable)]
    [InlineData(404, AiKeyProblem.Failed)]
    [InlineData(400, AiKeyProblem.Failed)]
    public void Only_401_and_403_call_the_key_refused(int status, AiKeyProblem expected) =>
        Assert.Equal(expected, AiClient.ProblemOf((System.Net.HttpStatusCode)status));
}
