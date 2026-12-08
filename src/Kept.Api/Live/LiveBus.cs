using System.Collections.Concurrent;
using System.Text.Json;
using System.Threading.Channels;
using Npgsql;

namespace Kept.Api.Live;

/// <summary>Says that something changed, for every open page in the org on every API instance.</summary>
public interface ILiveNotifier
{
    void Changed(LiveChange change);
}

public static class LiveNotifierExtensions
{
    /// <summary>For bulk updates, which the interceptor doesn't see. Null people: anyone in the org.</summary>
    public static void Changed(this ILiveNotifier notifier, Guid orgId, string topic, params Guid[] users) =>
        notifier.Changed(new LiveChange(orgId, [topic], users.Length == 0 ? null : users));
}

/// <summary>The open pages on this instance, by org. Each page has its own small queue; a slow page loses old news, never
/// blocks the others (it reloads everything it follows anyway).</summary>
public sealed class LiveHub
{
    private readonly ConcurrentDictionary<Guid, ConcurrentDictionary<Channel<LiveChange>, byte>> _orgs = new();

    public int Count => _orgs.Values.Sum(o => o.Count);

    public Subscription Subscribe(Guid orgId)
    {
        var channel = Channel.CreateBounded<LiveChange>(new BoundedChannelOptions(16) { FullMode = BoundedChannelFullMode.DropOldest, SingleReader = true });
        _orgs.GetOrAdd(orgId, _ => new())[channel] = 0;
        return new Subscription(channel.Reader, () =>
        {
            if (_orgs.TryGetValue(orgId, out var pages)) pages.TryRemove(channel, out _);
        });
    }

    public void Deliver(LiveChange change)
    {
        if (_orgs.TryGetValue(change.OrgId, out var pages))
        {
            foreach (var page in pages.Keys) page.Writer.TryWrite(change);
        }
    }

    public sealed class Subscription(ChannelReader<LiveChange> reader, Action dispose) : IDisposable
    {
        public ChannelReader<LiveChange> Reader { get; } = reader;

        public void Dispose() => dispose();
    }
}

/// <summary>
/// Carries changes between API instances with Postgres NOTIFY on <see cref="Channel"/>: saves are queued, merged per org
/// for a moment (a sync saving 40 rows is one note), and sent; a dedicated connection LISTENs and hands every note,
/// this instance's own included, to the <see cref="LiveHub"/>. A lost connection is reopened; notes sent meanwhile are
/// lost, and the pages catch up when their stream reconnects (they reload on reconnect).
/// </summary>
public sealed class PostgresLiveBus(NpgsqlDataSource dataSource, LiveHub hub, ILogger<PostgresLiveBus> log) : BackgroundService, ILiveNotifier
{
    public const string Channel = "kept_live";

    private static readonly TimeSpan Gather = TimeSpan.FromMilliseconds(100);
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private readonly Channel<LiveChange> _outbox = System.Threading.Channels.Channel.CreateUnbounded<LiveChange>(new UnboundedChannelOptions { SingleReader = true });

    public void Changed(LiveChange change) => _outbox.Writer.TryWrite(change);

    internal sealed record Note(Guid Org, IReadOnlyCollection<string> Topics, IReadOnlyCollection<Guid>? Users);

    protected override Task ExecuteAsync(CancellationToken stoppingToken) => Task.WhenAll(SendAsync(stoppingToken), ListenAsync(stoppingToken));

    private async Task SendAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await _outbox.Reader.WaitToReadAsync(ct);
                await Task.Delay(Gather, ct);
                var batch = new List<LiveChange>();
                while (_outbox.Reader.TryRead(out var change)) batch.Add(change);
                await using var connection = await dataSource.OpenConnectionAsync(ct);
                foreach (var change in LiveChange.Merge(batch))
                {
                    await using var notify = new NpgsqlCommand("SELECT pg_notify(@channel, @payload)", connection);
                    notify.Parameters.AddWithValue("channel", Channel);
                    notify.Parameters.AddWithValue("payload", JsonSerializer.Serialize(new Note(change.OrgId, change.Topics, change.Users), Json));
                    await notify.ExecuteNonQueryAsync(ct);
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return;
            }
            catch (Exception e)
            {
                log.LogWarning(e, "Couldn't send live changes; open pages catch up when they reconnect");
                await Pause(ct);
            }
        }
    }

    private async Task ListenAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await using var connection = await dataSource.OpenConnectionAsync(ct);
                connection.Notification += (_, e) => Receive(e.Payload);
                await using (var listen = new NpgsqlCommand($"LISTEN {Channel}", connection))
                {
                    await listen.ExecuteNonQueryAsync(ct);
                }

                while (!ct.IsCancellationRequested) await connection.WaitAsync(ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return;
            }
            catch (Exception e)
            {
                log.LogWarning(e, "Lost the live changes connection; reconnecting");
                await Pause(ct);
            }
        }
    }

    private void Receive(string payload)
    {
        try
        {
            if (JsonSerializer.Deserialize<Note>(payload, Json) is { } note)
            {
                hub.Deliver(new LiveChange(note.Org, note.Topics, note.Users));
            }
        }
        catch (JsonException e)
        {
            log.LogWarning(e, "Ignored a live change that isn't ours");
        }
    }

    private static async Task Pause(CancellationToken ct)
    {
        try { await Task.Delay(TimeSpan.FromSeconds(2), ct); }
        catch (OperationCanceledException) { }
    }
}
