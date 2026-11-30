using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Kept.Api.Desktop;
using Kept.Core.Alerts;
using Kept.Core.Planning;

namespace Kept.Api.Tests.Notifications;

/// <summary>The desktop app: it identifies the server, pairs as a device, and collects what the notify job sent it.</summary>
public sealed class DesktopTests(KeptApiFactory factory) : IClassFixture<KeptApiFactory>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>Malta local time in December 2026 (UTC+1); Thursday the 3rd is a working day.</summary>
    private static DateTimeOffset L(int day, string hhmm) =>
        new DateTimeOffset(2026, 12, day, 0, 0, 0, TimeSpan.FromHours(1)).Add(TimeSpan.Parse(hhmm)).ToUniversalTime();

    private readonly PushHost _host = PushHost.For(factory);

    private static async Task<JsonElement> Json(HttpResponseMessage response) => await response.Content.ReadFromJsonAsync<JsonElement>(Ct);

    private Task ActNowAsync(Guid userId, string title, DateTimeOffset at) => _host.AsOrgAsync(async (_, db) =>
    {
        var item = new WorkItem { Title = title, OwnerId = userId, CreatedById = userId, Status = WorkStatus.Open, CreatedAt = at, UpdatedAt = at };
        db.WorkItems.Add(item);
        db.Alerts.Add(new Alert { UserId = userId, Kind = AlertKind.PolicyTask, Level = AlertLevel.ActNow, WorkItemId = item.Id, Text = title, DueAt = at.AddHours(1), CreatedAt = at });
        await Task.CompletedTask;
    });

    private async Task<JsonElement> InboxAsync(string token, string? after = null, HttpStatusCode expect = HttpStatusCode.OK)
    {
        var anonymous = _host.App.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, after is null ? "/api/desktop/inbox" : $"/api/desktop/inbox?after={Uri.EscapeDataString(after)}");
        request.Headers.Add(DesktopModule.TokenHeader, token);
        var response = await anonymous.SendAsync(request, Ct);
        Assert.Equal(expect, response.StatusCode);
        return expect == HttpStatusCode.OK ? await Json(response) : default;
    }

    [Fact]
    public async Task Hello_names_a_kept_server_to_anyone()
    {
        var hello = await Json(await _host.App.CreateClient().GetAsync("/api/desktop/hello", Ct));
        Assert.Equal("kept", hello.GetProperty("app").GetString());
        Assert.Equal(1, hello.GetProperty("desktop").GetInt32());
    }

    [Fact]
    public async Task The_app_pairs_as_a_device_and_collects_what_was_sent()
    {
        factory.Clock.Set(L(3, "10:00"));
        var anonymous = _host.App.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.PostAsJsonAsync("/api/desktop/devices", new { label = "Kept desktop on macOS" }, Ct)).StatusCode);

        var (dana, danaId) = await _host.MemberAsync("dana.desktop@example.com");
        var paired = await Json(await dana.PostAsJsonAsync("/api/desktop/devices", new { label = "Kept desktop on macOS" }, Ct));
        var token = paired.GetProperty("token").GetString()!;
        var endpoint = paired.GetProperty("endpoint").GetString()!;
        Assert.StartsWith(DesktopDevices.EndpointPrefix, endpoint);

        // It is one of her devices, listed like a browser.
        var devices = (await Json(await dana.GetAsync("/api/notifications", Ct))).GetProperty("devices").EnumerateArray().ToList();
        Assert.Equal("Kept desktop on macOS", Assert.Single(devices).GetProperty("label").GetString());

        // First call: nothing from before, and a cursor.
        var first = await InboxAsync(token);
        Assert.Empty(first.GetProperty("items").EnumerateArray());
        var cursor = first.GetProperty("cursor").GetString()!;

        await ActNowAsync(danaId, "Signup · Lumen Labs", L(3, "10:00"));
        await ActNowAsync(danaId, "Halden renewal", L(3, "10:00").AddSeconds(1));
        factory.Clock.Set(L(3, "10:01"));
        await _host.TickAsync();
        // The notify job counted it delivered, through the same path as a browser.
        Assert.Single(_host.Push.To(endpoint));

        var inbox = await InboxAsync(token, cursor);
        var item = Assert.Single(inbox.GetProperty("items").EnumerateArray());
        Assert.Equal("Act now · Signup · Lumen Labs", item.GetProperty("title").GetString());
        Assert.Equal("New for you, due 11:00 · and 1 more", item.GetProperty("body").GetString());
        Assert.StartsWith("/today?task=", item.GetProperty("url").GetString());
        Assert.True(item.GetProperty("urgent").GetBoolean());

        // Collected once.
        var again = await InboxAsync(token, inbox.GetProperty("cursor").GetString());
        Assert.Empty(again.GetProperty("items").EnumerateArray());

        // Removed in My settings: the token stops working, so the app pairs again.
        var id = paired.GetProperty("id").GetGuid();
        Assert.Equal(HttpStatusCode.NoContent, (await dana.DeleteAsync($"/api/notifications/devices/{id}", Ct)).StatusCode);
        await InboxAsync(token, expect: HttpStatusCode.Unauthorized);
        await InboxAsync("not-a-token-but-long-enough-to-look-up", expect: HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Pairing_again_replaces_the_apps_old_device_even_as_someone_else()
    {
        factory.Clock.Set(L(3, "10:00"));
        var (ron, ronId) = await _host.MemberAsync("ron.desktop@example.com");
        var browser = await PushHost.DeviceAsync(ron, "ron");
        var old = await Json(await ron.PostAsJsonAsync("/api/desktop/devices", new { label = "Kept desktop on Windows" }, Ct));
        Assert.Equal(ronId, old.GetProperty("userId").GetGuid());
        var fresh = await Json(await ron.PostAsJsonAsync("/api/desktop/devices", new { label = "Kept desktop on Windows", replaces = old.GetProperty("token").GetString() }, Ct));

        var endpoints = (await Json(await ron.GetAsync("/api/notifications", Ct))).GetProperty("devices").EnumerateArray().Select(d => d.GetProperty("endpoint").GetString()).ToList();
        Assert.Equal(2, endpoints.Count);
        Assert.Contains(browser, endpoints);
        Assert.Contains(fresh.GetProperty("endpoint").GetString(), endpoints);
        await InboxAsync(old.GetProperty("token").GetString()!, expect: HttpStatusCode.Unauthorized);
        await InboxAsync(fresh.GetProperty("token").GetString()!);

        // Gal signs in on the same app: Ron's device goes with the token, and the app is now Gal's.
        var (gal, galId) = await _host.MemberAsync("gal.desktop@example.com");
        var hers = await Json(await gal.PostAsJsonAsync("/api/desktop/devices", new { label = "Kept desktop on Windows", replaces = fresh.GetProperty("token").GetString() }, Ct));
        Assert.Equal(galId, hers.GetProperty("userId").GetGuid());
        var left = (await Json(await ron.GetAsync("/api/notifications", Ct))).GetProperty("devices").EnumerateArray().Select(d => d.GetProperty("endpoint").GetString()).ToList();
        Assert.Equal([browser], left);
    }
}
