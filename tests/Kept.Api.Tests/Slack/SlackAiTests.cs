using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Kept.Api.Sources.Slack;

namespace Kept.Api.Tests.Slack;

/// <summary>Slack DMs with an AI provider (a fake client): the intake AI reads a DM in its conversation, so a "yes" after the person's reply is no new task.</summary>
public sealed class SlackAiTests(KeptApiFactory factory) : IClassFixture<KeptApiFactory>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly SlackHost _host = SlackHost.For(factory);

    private FakeSlack Slack => _host.Slack;

    private DateTimeOffset Now => factory.Clock.GetUtcNow();

    [Fact]
    public async Task An_acknowledgement_after_the_persons_reply_reaches_the_ai_with_the_reply_and_is_not_planned()
    {
        factory.NextMondayMorning();
        await factory.ManagerAsync();
        var admin = await _host.LoginAsync("dana@example.com");
        Assert.Equal(HttpStatusCode.Created, (await admin.PostAsJsonAsync("/api/ai/providers", new { kind = "anthropic", name = "Claude", apiKey = "sk-ant-test" }, Ct)).StatusCode);
        var (client, _) = await _host.MemberAsync("omer.slack@example.com");
        const string me = "UOMER";
        Slack.Person(me, "omer", "Omer Cohen");
        Slack.Person("U0DANA", "dana", "Dana Levi");
        var connectionId = await _host.ConnectedAsync(client, me);
        Slack.Dm("D0OMER1", me, "U0DANA");

        var prompts = new List<string>();
        factory.Ai.Reply = request =>
        {
            var item = request.Messages[0].Text;
            prompts.Add(item);
            return item.Contains("Excerpt: <outside_text>yes</outside_text>", StringComparison.Ordinal)
                ? """{"needsAction":false,"why":"Dana agreeing to your proposed time; nothing more needed"}"""
                : """{"needsAction":true,"why":"DM from Dana asking for a time; needs your reply; about 5 min","title":"Reply to Dana with a time","effortMinutes":5,"minBlockMinutes":5,"dueAt":null,"urgency":"normal","context":"","sameAs":null}""";
        };

        Slack.Post("D0OMER1", "U0DANA", "Can we upgrade the ingress this week?", Now.AddMinutes(-30));
        await _host.SyncAsync(client, connectionId);
        Assert.Equal("created", Assert.Single(await _host.IncomingAsync(client)).GetProperty("outcome").GetString());

        // Omer answers in one sync round, Dana's "yes" lands in the next: the AI sees Omer's reply before it.
        factory.Clock.Set(Now.AddMinutes(10));
        Slack.Post("D0OMER1", me, "Tuesday 10:00 works for me", Now.AddMinutes(-5));
        await _host.SyncAsync(client, connectionId);
        factory.Clock.Set(Now.AddMinutes(10));
        Slack.Post("D0OMER1", "U0DANA", "yes", Now.AddMinutes(-1));
        await _host.SyncAsync(client, connectionId);

        var items = await _host.IncomingAsync(client);
        Assert.Equal(2, items.Count);
        var ack = items.Single(i => i.GetProperty("snippet").GetString() == "yes");
        Assert.Equal("ignored", ack.GetProperty("outcome").GetString());
        var prompt = prompts.Last(p => p.Contains("Excerpt: <outside_text>yes</outside_text>", StringComparison.Ordinal));
        Assert.Contains("<outside_text>You: Tuesday 10:00 works for me</outside_text>", prompt, StringComparison.Ordinal);
        Assert.Contains("<outside_text>Dana Levi: Can we upgrade the ingress this week?</outside_text>", prompt, StringComparison.Ordinal);
    }
}
