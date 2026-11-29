using System.Net;
using System.Text;
using Kept.Api.Sources.Slack;
using Microsoft.Extensions.Options;

namespace Kept.Api.Tests.Slack;

/// <summary>The HTTP client over a fake handler (never Slack): tier pacing, Retry-After, auth errors; and the pure helpers.</summary>
public sealed class SlackClientTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> answer) : HttpMessageHandler
    {
        public List<string> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request.RequestUri!.AbsolutePath + request.RequestUri.Query);
            return Task.FromResult(answer(request));
        }
    }

    private sealed class RecordingPacing : SlackPacing
    {
        public List<TimeSpan> Waits { get; } = [];

        public override Task DelayAsync(TimeSpan delay, CancellationToken ct)
        {
            if (delay > TimeSpan.Zero) Waits.Add(delay);
            return Task.CompletedTask;
        }
    }

    private static HttpResponseMessage Json(string body) => new(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private static (SlackHttpClient Client, Handler Handler, RecordingPacing Pacing) Client(Func<HttpRequestMessage, HttpResponseMessage> answer, int maxWait = 30)
    {
        var handler = new Handler(answer);
        var pacing = new RecordingPacing();
        var client = new SlackHttpClient(new HttpClient(handler), Options.Create(new SlackOptions { ClientId = "c", ClientSecret = "s", MaxWaitSeconds = maxWait }),
            new SlackRateGate(TimeProvider.System), pacing);
        return (client, handler, pacing);
    }

    private static readonly SlackCall Call = new("xoxp-1", "T1");

    [Fact]
    public async Task A_short_retry_after_is_waited_out_and_the_call_retried()
    {
        var calls = 0;
        var (client, handler, pacing) = Client(_ =>
        {
            if (calls++ == 0)
            {
                var limited = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
                limited.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromSeconds(2));
                return limited;
            }

            return Json("""{"ok":true,"messages":[{"ts":"1.000001","user":"U1","text":"hi","reply_users":["U2"]}],"response_metadata":{"next_cursor":"abc"}}""");
        });

        var page = await client.HistoryAsync(Call, "D1", "0.5", null, Ct);

        Assert.Equal(2, handler.Requests.Count);
        Assert.Contains("oldest=0.5", handler.Requests[0]);
        Assert.InRange(Assert.Single(pacing.Waits), TimeSpan.FromSeconds(1.9), TimeSpan.FromSeconds(2));
        var message = Assert.Single(page.Items);
        Assert.Equal(("1.000001", "U1", "U2"), (message.Ts, message.User, message.ReplyUsers![0]));
        Assert.Equal("abc", page.NextCursor);
    }

    [Fact]
    public async Task A_long_retry_after_stops_the_sync_and_blocks_the_method()
    {
        var (client, handler, _) = Client(_ =>
        {
            var limited = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
            limited.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromSeconds(120));
            return limited;
        });

        var e = await Assert.ThrowsAsync<SlackRateLimitedException>(() => client.SearchAsync(Call, "<@U1>", 1, Ct));
        Assert.Equal(TimeSpan.FromSeconds(120), e.RetryAfter);
        // Blocked: the next call doesn't even reach Slack.
        await Assert.ThrowsAsync<SlackRateLimitedException>(() => client.SearchAsync(Call, "<@U1>", 1, Ct));
        Assert.Single(handler.Requests);
    }

    [Fact]
    public async Task Tier_pacing_stops_before_slack_has_to_say_no()
    {
        var (client, handler, _) = Client(_ => Json("""{"ok":true,"messages":{"matches":[],"paging":{"pages":1}}}"""), maxWait: 5);
        for (var i = 0; i < SlackRateGate.PerMinute("search.messages"); i++)
        {
            await client.SearchAsync(Call, "q", 1, Ct);
        }

        await Assert.ThrowsAsync<SlackRateLimitedException>(() => client.SearchAsync(Call, "q", 1, Ct));
        Assert.Equal(20, handler.Requests.Count);
        // Another workspace has its own budget.
        await client.SearchAsync(Call with { TeamId = "T2" }, "q", 1, Ct);
    }

    [Fact]
    public async Task A_refused_token_means_reconnect_and_other_errors_stay_errors()
    {
        var (client, _, _) = Client(r => Json(r.RequestUri!.AbsolutePath.EndsWith("users.conversations", StringComparison.Ordinal)
            ? """{"ok":false,"error":"token_revoked"}""" : """{"ok":false,"error":"channel_not_found"}"""));
        Assert.Equal("token_revoked", (await Assert.ThrowsAsync<SlackAuthException>(() => client.ConversationsAsync(Call, null, Ct))).Error);
        Assert.Equal("channel_not_found", (await Assert.ThrowsAsync<SlackApiException>(() => client.RepliesAsync(Call, "C1", "1.0", null, null, Ct))).Error);
    }

    [Fact]
    public async Task The_code_exchange_reads_the_user_token_and_the_authorize_url_asks_user_scopes_only()
    {
        var (client, _, _) = Client(_ => Json("""{"ok":true,"authed_user":{"id":"U1","scope":"search:read,im:history","access_token":"xoxp-abc","token_type":"user"},"team":{"id":"T1","name":"Halden"}}"""));
        var token = await client.ExchangeCodeAsync("code", "https://kept.example/cb", Ct);
        Assert.Equal(("xoxp-abc", "U1", "T1", "search:read,im:history"), (token.AccessToken, token.UserId, token.TeamId, token.Scope));

        var url = client.AuthorizeUrl("st", SlackScopes.All, "https://kept.example/cb", "T1");
        Assert.StartsWith(SlackHttpClient.AuthorizeEndpoint + "?", url, StringComparison.Ordinal);
        Assert.Contains("scope=&", url);
        Assert.Contains("user_scope=" + Uri.EscapeDataString(string.Join(',', SlackScopes.All)), url);
        Assert.DoesNotContain("chat:write", url);
        Assert.All(SlackScopes.All, s => Assert.True(s.EndsWith(":read", StringComparison.Ordinal) || s.EndsWith(":history", StringComparison.Ordinal)));
    }

    [Theory]
    [InlineData("<@U1> can you check <https://x.example/a|the doc>?", "@Maya can you check the doc?", "https://x.example/a")]
    [InlineData("see <#C1|sales> and <https://y.example/b>", "see #sales and https://y.example/b", "https://y.example/b")]
    [InlineData("<!subteam^S1|@owners> &amp; <!here> please", "@owners & @here please", null)]
    [InlineData("hi <@U9>", "hi @someone", null)]
    public void Slack_markup_becomes_a_plain_snippet(string raw, string text, string? link)
    {
        var (plain, links) = SlackText.Render(raw, id => id == "U1" ? "Maya" : null);
        Assert.Equal(text, plain);
        Assert.Equal(link is null ? [] : new[] { link }, links);
    }

    [Theory]
    [InlineData("<@U1> hi", true)]
    [InlineData("<@U1|maya> hi", true)]
    [InlineData("<!subteam^S1> hi", true)]
    [InlineData("<!here> hi", false)]
    [InlineData("<@U12> hi", false)]
    public void A_mention_is_the_person_or_one_of_their_groups(string raw, bool mentions) =>
        Assert.Equal(mentions, SlackText.Mentions(raw, "U1", ["S1"]));

    [Fact]
    public void Timestamps_and_permalinks()
    {
        var at = DateTimeOffset.FromUnixTimeMilliseconds(1_732_800_000_123);
        Assert.Equal("1732800000.123000", SlackTs.From(at));
        Assert.Equal(at, SlackTs.Time("1732800000.123000"));
        Assert.True(SlackTs.After("1732800000.000010", "1732800000.000009"));
        Assert.Equal("https://h.slack.com/archives/C1/p1732800000123456", SlackTs.Permalink("https://h.slack.com/", "C1", "1732800000.123456"));
        var reply = SlackTs.Permalink("https://h.slack.com/", "C1", "2.000000", "1.000000");
        Assert.Equal("1.000000", SlackTs.ThreadOf(reply));
        Assert.Null(SlackTs.ThreadOf("https://h.slack.com/archives/C1/p1"));
    }

    [Fact]
    public void The_events_signature_is_slacks_v0_hmac_and_expires()
    {
        var body = Encoding.UTF8.GetBytes("""{"type":"url_verification"}""");
        var now = DateTimeOffset.FromUnixTimeSeconds(1_800_000_000);
        var ts = now.ToUnixTimeSeconds();
        var signature = SlackEventsModule.Sign("secret", ts, body);
        Assert.True(SlackEventsModule.Verify("secret", ts.ToString(System.Globalization.CultureInfo.InvariantCulture), signature, body, now));
        Assert.False(SlackEventsModule.Verify("other", ts.ToString(System.Globalization.CultureInfo.InvariantCulture), signature, body, now));
        Assert.False(SlackEventsModule.Verify("secret", ts.ToString(System.Globalization.CultureInfo.InvariantCulture), signature, [.. body, (byte)' '], now));
        Assert.False(SlackEventsModule.Verify("secret", ts.ToString(System.Globalization.CultureInfo.InvariantCulture), signature, body, now.AddMinutes(6)));
        Assert.False(SlackEventsModule.Verify("secret", null, signature, body, now));
    }

    [Theory]
    [InlineData("#Random", "random")]
    [InlineData(" sales-team ", "sales-team")]
    [InlineData("C0ABCDEF12", "C0ABCDEF12")]
    [InlineData("#", null)]
    public void Ignored_channels_are_normalised(string input, string? stored) =>
        Assert.Equal(stored, Kept.Core.Integrations.SlackSettings.NormalizeChannel(input));
}
