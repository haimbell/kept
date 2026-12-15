using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Kept.Api.Sources.Twenty;
using Kept.Core.Integrations;
using Microsoft.EntityFrameworkCore;

namespace Kept.Api.Tests.Sources;

/// <summary>
/// Twenty tells Kept its changes (issue #163): connecting Twenty registers a webhook for what Kept reads; a signed event
/// brings the connection's sync forward to seconds from now; a wrong or old signature is refused; disconnecting removes the
/// webhook. When the API key may not manage webhooks, the admin sees the address and secret to add it by hand.
/// </summary>
public sealed class TwentyWebhookTests(KeptApiFactory factory) : IClassFixture<KeptApiFactory>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly DateTimeOffset Now = new(2026, 12, 8, 8, 12, 0, TimeSpan.Zero);

    private readonly SourcesHost _host = SourcesHost.For(factory);

    /// <summary>The admin, opening Kept at its public address (Twenty can't call back to localhost).</summary>
    private async Task<HttpClient> AdminAsync()
    {
        factory.Clock.Set(Now);
        var admin = await _host.AdminAsync();
        admin.DefaultRequestHeaders.Host = "kept.example";
        foreach (var o in new[] { "companies", "people", "workspaceMembers", "tasks", "zendeskTickets" }) _host.Twenty.Records[o] = [];
        return admin;
    }

    private static async Task<JsonElement> TwentyStatusAsync(HttpClient admin, Guid connectionId) =>
        (await admin.GetFromJsonAsync<JsonElement>("/api/connections", Ct)).GetProperty("org").EnumerateArray()
            .Single(c => c.GetProperty("id").GetGuid() == connectionId).GetProperty("twenty").GetProperty("webhook");

    private static HttpRequestMessage Event(Guid connectionId, string secret, string body, DateTimeOffset at, string? signature = null)
    {
        var timestamp = at.ToUnixTimeMilliseconds().ToString();
        signature ??= Convert.ToHexStringLower(HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), Encoding.UTF8.GetBytes($"{timestamp}:{body}")));
        var request = new HttpRequestMessage(HttpMethod.Post, TwentyWebhooks.Path(connectionId)) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        request.Headers.Add("X-Twenty-Webhook-Timestamp", timestamp);
        request.Headers.Add("X-Twenty-Webhook-Signature", signature);
        return request;
    }

    private Task<JobLease> JobAsync(Guid connectionId) =>
        _host.AsOrgAsync((_, db) => db.JobLeases.AsNoTracking().SingleAsync(j => j.Key == JobLease.SyncKey(connectionId), Ct));

    private Task PushJobOutAsync(Guid connectionId) => _host.AsOrgAsync(async (_, db) =>
        (await db.JobLeases.SingleAsync(j => j.Key == JobLease.SyncKey(connectionId), Ct)).NextRunAt = Now.AddMinutes(5));

    [Fact]
    public async Task Connecting_registers_the_webhook_a_signed_ticket_event_syncs_at_once_and_disconnecting_removes_it()
    {
        _host.Twenty.RefuseWebhooks = false;
        var admin = await AdminAsync();
        // Start unconnected: another test in the class may have left a connection whose webhook is already registered.
        foreach (var c in (await admin.GetFromJsonAsync<JsonElement>("/api/connections", Ct)).GetProperty("org").EnumerateArray().Where(c => c.TryGetProperty("twenty", out _)).ToList())
        {
            Assert.Equal(HttpStatusCode.NoContent, (await admin.DeleteAsync($"/api/connections/{c.GetProperty("id").GetGuid()}", Ct)).StatusCode);
        }

        _host.Twenty.Webhooks.Clear();
        var saved = await admin.PutAsJsonAsync("/api/connections/twenty", new { baseUrl = "https://crm.example", apiKey = "k" }, Ct);
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        var connectionId = (await SourcesHost.Json(saved)).GetProperty("id").GetGuid();

        var (url, operations, secret) = Assert.Single(_host.Twenty.Webhooks.Values);
        Assert.Equal($"http://kept.example/api/hooks/twenty/{connectionId}", url);
        Assert.Contains("zendeskTicket.*", operations);
        var status = await TwentyStatusAsync(admin, connectionId);
        Assert.True(status.GetProperty("registered").GetBoolean());
        // Registered: the secret never leaves Kept again.
        Assert.Equal(JsonValueKind.Null, status.GetProperty("secret").ValueKind);

        // The ticket is taken in Twenty: the sync that was 5 minutes away runs in seconds.
        await PushJobOutAsync(connectionId);
        using var anonymous = _host.Client();
        var body = """{"eventName":"zendeskTicket.updated","objectMetadata":{"nameSingular":"zendeskTicket"},"record":{"id":"e1fcc1a6"}}""";
        Assert.Equal(HttpStatusCode.OK, (await anonymous.SendAsync(Event(connectionId, secret, body, Now), Ct)).StatusCode);
        Assert.Equal(Now + TwentyWebhooks.Debounce, (await JobAsync(connectionId)).NextRunAt);
        Assert.Equal(Now, (await TwentyStatusAsync(admin, connectionId)).GetProperty("lastEventAt").GetDateTimeOffset());

        // Reconnecting the same workspace keeps the one webhook.
        Assert.Equal(HttpStatusCode.OK, (await admin.PutAsJsonAsync("/api/connections/twenty", new { baseUrl = "https://crm.example", tierField = "segment" }, Ct)).StatusCode);
        Assert.Single(_host.Twenty.Webhooks);

        Assert.Equal(HttpStatusCode.NoContent, (await admin.DeleteAsync($"/api/connections/{connectionId}", Ct)).StatusCode);
        Assert.Empty(_host.Twenty.Webhooks);
    }

    [Fact]
    public async Task A_wrong_or_old_signature_is_refused_and_events_about_other_objects_change_nothing()
    {
        _host.Twenty.RefuseWebhooks = false;
        var admin = await AdminAsync();
        var connectionId = (await SourcesHost.Json(await admin.PutAsJsonAsync("/api/connections/twenty", new { baseUrl = "https://crm.example", apiKey = "k" }, Ct)))
            .GetProperty("id").GetGuid();
        var secret = _host.Twenty.Webhooks.Values.Single(w => w.Url.EndsWith(connectionId.ToString())).Secret;
        await PushJobOutAsync(connectionId);
        using var anonymous = _host.Client();
        var body = """{"eventName":"zendeskTicket.updated","record":{"id":"t1"}}""";

        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.SendAsync(Event(connectionId, "not-the-secret", body, Now), Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.SendAsync(Event(connectionId, secret, body, Now.AddMinutes(-10)), Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.SendAsync(Event(Guid.NewGuid(), secret, body, Now), Ct)).StatusCode);
        // Signed for one body, sent with another.
        var tampered = Event(connectionId, secret, body, Now);
        tampered.Content = new StringContent(body.Replace("t1", "t2"), Encoding.UTF8, "application/json");
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.SendAsync(tampered, Ct)).StatusCode);
        Assert.Equal(Now.AddMinutes(5), (await JobAsync(connectionId)).NextRunAt);

        // Genuine, but about something Kept doesn't read: acknowledged, no sync.
        Assert.Equal(HttpStatusCode.OK, (await anonymous.SendAsync(Event(connectionId, secret, """{"eventName":"opportunity.updated","record":{}}""", Now), Ct)).StatusCode);
        Assert.Equal(Now.AddMinutes(5), (await JobAsync(connectionId)).NextRunAt);
    }

    [Fact]
    public async Task When_Twenty_refuses_the_admin_gets_the_address_and_secret_to_add_it_by_hand_and_the_poll_carries_on()
    {
        _host.Twenty.RefuseWebhooks = true;
        var admin = await AdminAsync();
        var saved = await admin.PutAsJsonAsync("/api/connections/twenty", new { baseUrl = "https://crm.example", apiKey = "k2" }, Ct);
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        var connectionId = (await SourcesHost.Json(saved)).GetProperty("id").GetGuid();

        var status = await TwentyStatusAsync(admin, connectionId);
        Assert.False(status.GetProperty("registered").GetBoolean());
        Assert.Equal("Forbidden resource", status.GetProperty("error").GetString());
        Assert.Equal($"http://kept.example/api/hooks/twenty/{connectionId}", status.GetProperty("url").GetString());
        var secret = status.GetProperty("secret").GetString()!;

        // Added by hand in Twenty with that secret: its events count like any other.
        await PushJobOutAsync(connectionId);
        using var anonymous = _host.Client();
        Assert.Equal(HttpStatusCode.OK, (await anonymous.SendAsync(Event(connectionId, secret, """{"eventName":"task.created","record":{}}""", Now), Ct)).StatusCode);
        Assert.Equal(Now + TwentyWebhooks.Debounce, (await JobAsync(connectionId)).NextRunAt);
        _host.Twenty.RefuseWebhooks = false;
    }

    [Fact]
    public void The_signature_is_twentys_hex_hmac_of_timestamp_and_body()
    {
        // As Twenty's docs compute it: createHmac("sha256", secret).update(`${timestamp}:${payload}`).digest("hex").
        const string secret = "s3cret", timestamp = "1765181535000", body = """{"event":"person.created","data":{"id":"abc"}}""";
        var hex = Convert.ToHexStringLower(HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), Encoding.UTF8.GetBytes($"{timestamp}:{body}")));
        var at = DateTimeOffset.FromUnixTimeMilliseconds(1765181535000);
        Assert.True(TwentyWebhooks.Verify(secret, timestamp, hex, Encoding.UTF8.GetBytes(body), at));
        Assert.True(TwentyWebhooks.Verify(secret, timestamp, hex.ToUpperInvariant(), Encoding.UTF8.GetBytes(body), at.AddMinutes(4)));
        Assert.False(TwentyWebhooks.Verify(secret, timestamp, hex, Encoding.UTF8.GetBytes(body), at.AddMinutes(6)));
        Assert.False(TwentyWebhooks.Verify(secret, timestamp, "zz", Encoding.UTF8.GetBytes(body), at));
        Assert.Equal("person", TwentyWebhooks.ObjectOf(JsonDocument.Parse(body).RootElement));
    }
}
