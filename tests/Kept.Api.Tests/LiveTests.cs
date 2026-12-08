using System.Net;
using System.Text.Json;
using Kept.Api.Live;
using Kept.Core.Planning;
using Microsoft.EntityFrameworkCore;

namespace Kept.Api.Tests;

/// <summary>
/// Open pages hear about changes (GET /api/live): a save in the org reaches every open page there, through Postgres
/// NOTIFY, as topics and people only; never another org's pages; and nothing for a transaction that rolled back.
/// </summary>
public sealed class LiveTests(KeptApiFactory factory) : IClassFixture<KeptApiFactory>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>A plan change the person's page follows: theirs, or anyone's (changes saved close together merge, and
    /// "anyone" wins).</summary>
    private static Func<LiveStream.Event, bool> PlanFor(Guid person) =>
        c => c.Topics.Contains(LiveTopics.Plan) && (c.Users is null || c.Users.Contains(person));

    [Fact]
    public async Task A_task_added_by_one_person_reaches_a_teammates_open_page()
    {
        var (dana, danaId) = await factory.MemberAsync("live.dana@example.com");
        var (brendon, _) = await factory.MemberAsync("live.brendon@example.com");
        await using var page = await LiveStream.OpenAsync(brendon);

        await dana.CreateTaskAsync(new { title = "Send the Q4 deal sheet", effortSeconds = 1800 });

        await page.NextAsync(PlanFor(danaId));
    }

    [Fact]
    public async Task Another_orgs_page_hears_nothing()
    {
        var (dana, danaId) = await factory.MemberAsync("live.scoped@example.com");
        var (other, _, _) = await factory.OtherOrgMemberAsync("live.other@example.com");
        await using var mine = await LiveStream.OpenAsync(dana);
        await using var theirs = await LiveStream.OpenAsync(other);

        await dana.CreateTaskAsync(new { title = "Only for Halden", effortSeconds = 900 });

        await mine.NextAsync(PlanFor(danaId));
        // Their own sign-in may still be on its way (team); Halden's task never is.
        Assert.Null(await theirs.NextOrNullAsync(c => c.Topics.Contains(LiveTopics.Plan), TimeSpan.FromSeconds(1)));
    }

    [Fact]
    public async Task A_rolled_back_transaction_says_nothing_and_a_committed_one_says_it_once_committed()
    {
        var (client, id) = await factory.MemberAsync("live.tx@example.com");
        await using var page = await LiveStream.OpenAsync(client);

        await factory.AsOrgAsync(async (db, org) =>
        {
            await using var tx = await db.Database.BeginTransactionAsync(Ct);
            db.WorkItems.Add(new WorkItem { OrgId = org, OwnerId = id, CreatedById = id, Title = "Never happened" });
            await db.SaveChangesAsync(Ct);
            await tx.RollbackAsync(Ct);
            db.ChangeTracker.Clear();
        });
        Assert.Null(await page.NextOrNullAsync(c => c.Users?.Contains(id) == true, TimeSpan.FromSeconds(1)));

        await factory.AsOrgAsync(async (db, org) =>
        {
            await using var tx = await db.Database.BeginTransactionAsync(Ct);
            db.WorkItems.Add(new WorkItem { OrgId = org, OwnerId = id, CreatedById = id, Title = "Did happen" });
            await db.SaveChangesAsync(Ct);
            await tx.CommitAsync(Ct);
        });
        await page.NextAsync(PlanFor(id));
    }

    [Fact]
    public void A_reassigned_task_is_news_to_both_owners_and_merging_keeps_anyone()
    {
        var org = Guid.NewGuid();
        var (a, b) = (Guid.NewGuid(), Guid.NewGuid());
        var merged = Assert.Single(LiveChange.Merge([new(org, [LiveTopics.Plan], [a]), new(org, [LiveTopics.Agents], [b])]));
        Assert.Equal([LiveTopics.Agents, LiveTopics.Plan], merged.Topics);
        Assert.Equal(new[] { a, b }.Order(), merged.Users!.Order());

        var anyone = Assert.Single(LiveChange.Merge([new(org, [LiveTopics.Plan], [a]), new(org, [LiveTopics.Team], null)]));
        Assert.Null(anyone.Users);
    }

    [Fact]
    public async Task Signed_out_gets_401()
    {
        using var anonymous = factory.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync(LiveModule.Path, Ct)).StatusCode);
    }

    /// <summary>The page's side of /api/live: the data events, as the web app reads them.</summary>
    private sealed class LiveStream : IAsyncDisposable
    {
        public sealed record Event(string[] Topics, Guid[]? Users);

        private readonly HttpResponseMessage _response;
        private readonly StreamReader _reader;
        private Task<string?>? _pendingLine;

        private LiveStream(HttpResponseMessage response, StreamReader reader) => (_response, _reader) = (response, reader);

        public static async Task<LiveStream> OpenAsync(HttpClient client)
        {
            var response = await client.SendAsync(new HttpRequestMessage(HttpMethod.Get, LiveModule.Path), HttpCompletionOption.ResponseHeadersRead, Ct);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal("text/event-stream", response.Content.Headers.ContentType?.MediaType);
            var stream = new LiveStream(response, new StreamReader(await response.Content.ReadAsStreamAsync(Ct)));
            // Subscribed once the first comment arrives.
            while (await stream.ReadLineAsync(TimeSpan.FromSeconds(10)) is { } line && line != ": connected") { }
            return stream;
        }

        public async Task<Event> NextAsync(Func<Event, bool> match) =>
            await NextOrNullAsync(match, TimeSpan.FromSeconds(10)) ?? throw new TimeoutException("No matching live event");

        public async Task<Event?> NextOrNullAsync(Func<Event, bool> match, TimeSpan wait)
        {
            var until = DateTime.UtcNow + wait;
            while (DateTime.UtcNow < until && await ReadLineAsync(until - DateTime.UtcNow) is { } line)
            {
                if (line.StartsWith("data: ", StringComparison.Ordinal)
                    && JsonSerializer.Deserialize<Event>(line[6..], new JsonSerializerOptions(JsonSerializerDefaults.Web)) is { } e && match(e))
                {
                    return e;
                }
            }

            return null;
        }

        /// <summary>The next line, or null when none comes in time (the read carries on for the next call).</summary>
        private async Task<string?> ReadLineAsync(TimeSpan wait)
        {
            _pendingLine ??= _reader.ReadLineAsync(Ct).AsTask();
            if (await Task.WhenAny(_pendingLine, Task.Delay(wait, Ct)) != _pendingLine)
            {
                return null;
            }

            var line = await _pendingLine;
            _pendingLine = null;
            return line;
        }

        public ValueTask DisposeAsync()
        {
            _response.Dispose();
            _reader.Dispose();
            return ValueTask.CompletedTask;
        }
    }
}
