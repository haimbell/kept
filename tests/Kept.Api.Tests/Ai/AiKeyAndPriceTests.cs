using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Kept.Api.Ai;

namespace Kept.Api.Tests.Ai;

/// <summary>
/// A key's last check is kept on the provider: a refused key turns AI off until it's replaced, an unreachable vendor
/// doesn't. A key can be replaced on its own, and models with no price are called out so their spend can be counted.
/// </summary>
public sealed class AiKeyAndPriceTests(KeptApiFactory factory) : IClassFixture<KeptApiFactory>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task ClearProvidersAsync(HttpClient admin)
    {
        foreach (var p in (await admin.GetFromJsonAsync<JsonElement>("/api/ai/providers", Ct)).EnumerateArray())
        {
            await admin.DeleteAsync($"/api/ai/providers/{p.GetProperty("id").GetString()}", Ct);
        }
    }

    [Fact]
    public async Task A_refused_key_turns_AI_off_until_a_replaced_key_tests_ok()
    {
        var admin = await factory.ManagerAsync();
        await ClearProvidersAsync(admin);
        var created = await (await admin.PostAsJsonAsync("/api/ai/providers", new { kind = "anthropic", name = "Claude", apiKey = "bad-key" }, Ct))
            .Content.ReadFromJsonAsync<JsonElement>(Ct);
        var id = created.GetProperty("id").GetString();
        Assert.Equal("untested", created.GetProperty("keyStatus").GetString());
        // Untested keys still route, as before.
        Assert.True((await admin.GetFromJsonAsync<JsonElement>("/api/ai/status", Ct)).GetProperty("available").GetBoolean());

        var check = await (await admin.PostAsync($"/api/ai/providers/{id}/test", null, Ct)).Content.ReadFromJsonAsync<JsonElement>(Ct);
        Assert.Equal("rejected", check.GetProperty("problem").GetString());
        Assert.Equal("rejected", check.GetProperty("provider").GetProperty("keyStatus").GetString());
        Assert.False((await admin.GetFromJsonAsync<JsonElement>("/api/ai/status", Ct)).GetProperty("available").GetBoolean());

        // Replacing the key: encrypted, never echoed, untested again; the next check makes it ok.
        var replaced = await admin.PutAsJsonAsync($"/api/ai/providers/{id}/key", new { apiKey = "sk-ant-new-secret-9z9z" }, Ct);
        Assert.Equal(HttpStatusCode.OK, replaced.StatusCode);
        var body = await replaced.Content.ReadAsStringAsync(Ct);
        Assert.DoesNotContain("sk-ant-new-secret", body);
        var provider = JsonDocument.Parse(body).RootElement;
        Assert.Equal("9z9z", provider.GetProperty("keyHint").GetString());
        Assert.Equal("untested", provider.GetProperty("keyStatus").GetString());

        check = await (await admin.PostAsync($"/api/ai/providers/{id}/test", null, Ct)).Content.ReadFromJsonAsync<JsonElement>(Ct);
        Assert.True(check.GetProperty("ok").GetBoolean());
        Assert.Equal("ok", check.GetProperty("provider").GetProperty("keyStatus").GetString());
        Assert.Contains(factory.Ai.Checks, c => c.ApiKey == "sk-ant-new-secret-9z9z");
        Assert.True((await admin.GetFromJsonAsync<JsonElement>("/api/ai/status", Ct)).GetProperty("available").GetBoolean());

        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PutAsJsonAsync($"/api/ai/providers/{id}/key", new { apiKey = " " }, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await admin.PutAsJsonAsync($"/api/ai/providers/{Guid.NewGuid()}/key", new { apiKey = "x" }, Ct)).StatusCode);
        var (member, _) = await factory.MemberAsync("eli.key@example.com");
        Assert.Equal(HttpStatusCode.Forbidden, (await member.PutAsJsonAsync($"/api/ai/providers/{id}/key", new { apiKey = "x" }, Ct)).StatusCode);
    }

    [Fact]
    public async Task An_unreachable_vendor_is_not_a_refused_key_and_keeps_AI_on()
    {
        var admin = await factory.ManagerAsync();
        await ClearProvidersAsync(admin);
        var id = (await (await admin.PostAsJsonAsync("/api/ai/providers", new { kind = "anthropic", name = "Claude", apiKey = "sk-ant-flaky" }, Ct))
            .Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("id").GetString();
        var before = factory.Ai.Check;
        factory.Ai.Check = t => t.ApiKey == "sk-ant-flaky" ? AiKeyProblem.Unreachable : before(t);
        try
        {
            var check = await (await admin.PostAsync($"/api/ai/providers/{id}/test", null, Ct)).Content.ReadFromJsonAsync<JsonElement>(Ct);
            Assert.Equal("unreachable", check.GetProperty("problem").GetString());
            Assert.Equal("unreachable", check.GetProperty("provider").GetProperty("keyStatus").GetString());
            Assert.True((await admin.GetFromJsonAsync<JsonElement>("/api/ai/status", Ct)).GetProperty("available").GetBoolean());
        }
        finally
        {
            factory.Ai.Check = before;
        }
    }

    [Fact]
    public async Task Models_with_no_price_are_listed_until_an_admin_prices_them()
    {
        var admin = await factory.ManagerAsync();
        await ClearProvidersAsync(admin);
        var created = await (await admin.PostAsJsonAsync("/api/ai/providers",
            new { kind = "openAiCompatible", name = "xAI (Grok)", endpoint = "https://api.x.ai/v1", apiKey = "xai-k", models = new[] { "grok-4.7", "grok-house-tune" } }, Ct))
            .Content.ReadFromJsonAsync<JsonElement>(Ct);
        var id = created.GetProperty("id").GetString();

        var unpriced = (await admin.GetFromJsonAsync<JsonElement>("/api/ai/spend", Ct)).GetProperty("unpriced").EnumerateArray().ToList();
        // grok-4.7 is in Kept's table; the house model isn't.
        Assert.Equal(["grok-house-tune"], unpriced.Select(u => u.GetProperty("model").GetString()));
        Assert.Equal("xAI (Grok)", unpriced[0].GetProperty("providerName").GetString());

        var priced = await admin.PutAsJsonAsync($"/api/ai/providers/{id}/prices", new { model = "grok-house-tune", inputPerMillion = 3, outputPerMillion = 9 }, Ct);
        Assert.Equal(HttpStatusCode.OK, priced.StatusCode);
        Assert.Equal(3m, (await priced.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("prices")[0].GetProperty("inputPerMillion").GetDecimal());
        Assert.Empty((await admin.GetFromJsonAsync<JsonElement>("/api/ai/spend", Ct)).GetProperty("unpriced").EnumerateArray());

        // Setting it again replaces the earlier price; an override for a listed model wins over Kept's table.
        await admin.PutAsJsonAsync($"/api/ai/providers/{id}/prices", new { model = "grok-house-tune", inputPerMillion = 4, outputPerMillion = 9 }, Ct);
        await admin.PutAsJsonAsync($"/api/ai/providers/{id}/prices", new { model = "grok-4.7", inputPerMillion = 1, outputPerMillion = 1 }, Ct);
        var provider = (await admin.GetFromJsonAsync<JsonElement>("/api/ai/providers", Ct)).EnumerateArray().Single();
        Assert.Equal(2, provider.GetProperty("prices").GetArrayLength());
        Assert.Equal("untested", provider.GetProperty("keyStatus").GetString());

        var removed = await admin.DeleteAsync($"/api/ai/providers/{id}/prices?model=grok-house-tune", Ct);
        Assert.Equal(HttpStatusCode.OK, removed.StatusCode);
        Assert.Single((await admin.GetFromJsonAsync<JsonElement>("/api/ai/spend", Ct)).GetProperty("unpriced").EnumerateArray());

        Assert.Equal(HttpStatusCode.BadRequest,
            (await admin.PutAsJsonAsync($"/api/ai/providers/{id}/prices", new { model = "x", inputPerMillion = -1, outputPerMillion = 1 }, Ct)).StatusCode);
    }

    [Fact]
    public void Kept_prices_OpenAI_Grok_and_Gemini_models_so_their_spend_counts()
    {
        foreach (var model in new[] { "gpt-5", "gpt-4.1-mini", "grok-4.7", "gemini-4-neon", "models/gemini-3.8-flash" })
        {
            Assert.True(AiPrices.Find(null, model) is { InputPerMillion: > 0, OutputPerMillion: > 0 }, model);
        }

        Assert.Equal(1.25m + 10m, AiPrices.Cost(AiPrices.Find(null, "gpt-5"), 1_000_000, 1_000_000, 0));
    }
}
