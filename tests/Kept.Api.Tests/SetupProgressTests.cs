using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace Kept.Api.Tests;

/// <summary>
/// The setup wizard's progress is kept per person on the server, so a refresh resumes at the same step and a finished
/// (or skipped) wizard stays finished. And the AI step's "Test key" checks the stored key without ever returning it.
/// </summary>
public sealed class SetupProgressTests(KeptApiFactory factory) : IClassFixture<KeptApiFactory>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static JsonElement Setup(JsonElement me) => me.GetProperty("setup");

    [Fact]
    public async Task A_new_admin_starts_unfinished_and_resumes_at_the_saved_step_until_done()
    {
        var admin = await factory.ManagerAsync();

        var me = await admin.GetFromJsonAsync<JsonElement>("/api/me", Ct);
        Assert.Equal(JsonValueKind.Null, Setup(me).GetProperty("completedAt").ValueKind);

        var saved = await admin.PutAsJsonAsync("/api/setup/progress", new { step = "connect", template = "support" }, Ct);
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);

        // A refresh: /api/me and the progress endpoint both say where to resume.
        me = await admin.GetFromJsonAsync<JsonElement>("/api/me", Ct);
        Assert.Equal("connect", Setup(me).GetProperty("step").GetString());
        Assert.Equal("support", Setup(me).GetProperty("template").GetString());
        var progress = await admin.GetFromJsonAsync<JsonElement>("/api/setup/progress", Ct);
        Assert.Equal("connect", progress.GetProperty("step").GetString());

        // A later save without a template keeps it.
        await admin.PutAsJsonAsync("/api/setup/progress", new { step = "ai" }, Ct);
        progress = await admin.GetFromJsonAsync<JsonElement>("/api/setup/progress", Ct);
        Assert.Equal("ai", progress.GetProperty("step").GetString());
        Assert.Equal("support", progress.GetProperty("template").GetString());

        var done = await (await admin.PutAsJsonAsync("/api/setup/progress", new { step = "start", done = true }, Ct)).Content.ReadFromJsonAsync<JsonElement>(Ct);
        var completedAt = done.GetProperty("completedAt").GetDateTimeOffset();

        // Done stays done: visiting a step later (to finish what was skipped) doesn't reopen or move it.
        await admin.PutAsJsonAsync("/api/setup/progress", new { step = "connect", done = true }, Ct);
        me = await admin.GetFromJsonAsync<JsonElement>("/api/me", Ct);
        Assert.Equal(completedAt, Setup(me).GetProperty("completedAt").GetDateTimeOffset());
    }

    [Fact]
    public async Task Progress_is_per_person()
    {
        var admin = await factory.ManagerAsync();
        await admin.PutAsJsonAsync("/api/setup/progress", new { step = "chatbot" }, Ct);
        var (member, _) = await factory.MemberAsync("noa.setup@example.com");

        var mine = await member.GetFromJsonAsync<JsonElement>("/api/setup/progress", Ct);
        Assert.Equal(JsonValueKind.Null, mine.GetProperty("step").ValueKind);
        Assert.Equal(JsonValueKind.Null, mine.GetProperty("completedAt").ValueKind);

        await member.PutAsJsonAsync("/api/setup/progress", new { step = "week", done = true }, Ct);
        Assert.Equal("chatbot", (await admin.GetFromJsonAsync<JsonElement>("/api/setup/progress", Ct)).GetProperty("step").GetString());
    }

    [Fact]
    public async Task The_week_says_it_is_the_default_until_the_person_saves_their_own_days()
    {
        var (member, _) = await factory.MemberAsync("tal.week@example.com");

        var week = await member.GetFromJsonAsync<JsonElement>("/api/setup/week", Ct);
        Assert.True(week.GetProperty("isDefault").GetBoolean());

        var saved = await member.PutAsJsonAsync("/api/setup/week", new
        {
            days = new[] { "sunday", "monday", "tuesday", "wednesday", "thursday" }, start = "08:30", end = "17:00",
            timeZone = "Asia/Jerusalem", language = "he", recurring = Array.Empty<object>(),
        }, Ct);
        Assert.Equal(HttpStatusCode.NoContent, saved.StatusCode);

        week = await member.GetFromJsonAsync<JsonElement>("/api/setup/week", Ct);
        Assert.False(week.GetProperty("isDefault").GetBoolean());
        Assert.Equal(["sunday", "monday", "tuesday", "wednesday", "thursday"], week.GetProperty("days").EnumerateArray().Select(d => d.GetString()));
    }

    [Fact]
    public async Task Unknown_steps_and_odd_template_keys_are_refused()
    {
        var admin = await factory.ManagerAsync();

        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PutAsJsonAsync("/api/setup/progress", new { step = "account-delete" }, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PutAsJsonAsync("/api/setup/progress", new { template = "../Support" }, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await factory.CreateClient().GetAsync("/api/setup/progress", Ct)).StatusCode);
    }

    [Fact]
    public async Task Test_key_checks_the_stored_key_is_admin_only_and_never_echoes_it()
    {
        var admin = await factory.ManagerAsync();
        var good = await (await admin.PostAsJsonAsync("/api/ai/providers", new { kind = "anthropic", name = "Claude setup", apiKey = "sk-ant-setup-secret" }, Ct))
            .Content.ReadFromJsonAsync<JsonElement>(Ct);
        var bad = await (await admin.PostAsJsonAsync("/api/ai/providers", new { kind = "anthropic", name = "Claude bad", apiKey = "bad-key" }, Ct))
            .Content.ReadFromJsonAsync<JsonElement>(Ct);

        var ok = await admin.PostAsync($"/api/ai/providers/{good.GetProperty("id").GetString()}/test", null, Ct);
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        var okBody = await ok.Content.ReadAsStringAsync(Ct);
        Assert.DoesNotContain("sk-ant-setup-secret", okBody);
        Assert.True(JsonDocument.Parse(okBody).RootElement.GetProperty("ok").GetBoolean());
        Assert.Equal(["claude-opus-5-5", "claude-sonnet-5-5", "claude-haiku-5-5"],
            JsonDocument.Parse(okBody).RootElement.GetProperty("models").EnumerateArray().Select(m => m.GetString()));
        Assert.Contains(factory.Ai.Checks, c => c.ApiKey == "sk-ant-setup-secret");

        var refused = await (await admin.PostAsync($"/api/ai/providers/{bad.GetProperty("id").GetString()}/test", null, Ct)).Content.ReadFromJsonAsync<JsonElement>(Ct);
        Assert.False(refused.GetProperty("ok").GetBoolean());
        Assert.Equal("rejected", refused.GetProperty("problem").GetString());
        Assert.Empty(refused.GetProperty("models").EnumerateArray());

        Assert.Equal(HttpStatusCode.NotFound, (await admin.PostAsync($"/api/ai/providers/{Guid.NewGuid()}/test", null, Ct)).StatusCode);

        var (member, _) = await factory.MemberAsync("eli.setup@example.com");
        Assert.Equal(HttpStatusCode.Forbidden, (await member.PostAsync($"/api/ai/providers/{good.GetProperty("id").GetString()}/test", null, Ct)).StatusCode);
    }

    [Fact]
    public async Task A_Grok_preset_is_saved_without_a_model_lists_its_models_and_the_picked_one_becomes_the_default()
    {
        var admin = await factory.ManagerAsync();
        // The web app's xAI preset: an OpenAI-compatible provider with the endpoint filled in and no model yet.
        var created = await admin.PostAsJsonAsync("/api/ai/providers",
            new { kind = "openAiCompatible", name = "xAI (Grok)", endpoint = "https://api.x.ai/v1", apiKey = "xai-preset-secret", enabledFeatures = new[] { "recap" } }, Ct);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var grok = await created.Content.ReadFromJsonAsync<JsonElement>(Ct);
        var id = grok.GetProperty("id").GetString();
        Assert.Empty(grok.GetProperty("models").EnumerateArray());

        var check = await (await admin.PostAsync($"/api/ai/providers/{id}/test", null, Ct)).Content.ReadFromJsonAsync<JsonElement>(Ct);
        Assert.True(check.GetProperty("ok").GetBoolean());
        Assert.Equal(["grok-4", "grok-4-fast"], check.GetProperty("models").EnumerateArray().Select(m => m.GetString()));
        Assert.Contains(factory.Ai.Checks, c => c.ApiKey == "xai-preset-secret" && c.Endpoint == "https://api.x.ai/v1");

        // Picking a model saves it first; the key is kept because it isn't sent.
        var picked = await admin.PutAsJsonAsync($"/api/ai/providers/{id}",
            new { kind = "openAiCompatible", name = "xAI (Grok)", endpoint = "https://api.x.ai/v1", models = new[] { "grok-4-fast" }, enabledFeatures = new[] { "recap" } }, Ct);
        var saved = await picked.Content.ReadFromJsonAsync<JsonElement>(Ct);
        Assert.Equal("grok-4-fast", saved.GetProperty("models")[0].GetString());
        Assert.Equal("cret", saved.GetProperty("keyHint").GetString());
    }
}
