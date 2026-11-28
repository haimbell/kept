using System.Collections.Concurrent;

namespace Kept.Api.Sources.Slack;

/// <summary>
/// Slack's per-method rate tiers, paced on our side so Kept rarely meets a 429: Tier 2 about 20 calls a minute,
/// Tier 3 about 50, Tier 4 about 100, per workspace and method. Slack's own Retry-After still wins when it comes.
/// One per process; replicas share the budget loosely, and Retry-After catches the rest.
/// </summary>
public sealed class SlackRateGate(TimeProvider clock)
{
    private static readonly TimeSpan Window = TimeSpan.FromMinutes(1);
    private readonly ConcurrentDictionary<string, Queue<DateTimeOffset>> _calls = new();
    private readonly ConcurrentDictionary<string, DateTimeOffset> _blocked = new();

    /// <summary>Calls a minute for a method (Slack's documented tier).</summary>
    public static int PerMinute(string method) => method switch
    {
        "search.messages" or "usergroups.list" or "reminders.list" => 20,
        "users.conversations" or "conversations.history" or "conversations.replies" => 50,
        _ => 100,
    };

    /// <summary>
    /// Takes a slot for one call, with how long to wait before making it (zero when there is room). False, and no slot
    /// taken, when the wait would be longer than <paramref name="maxWait"/>.
    /// </summary>
    public bool TryReserve(string teamId, string method, TimeSpan maxWait, out TimeSpan wait)
    {
        var queue = _calls.GetOrAdd(teamId + "/" + method, _ => new Queue<DateTimeOffset>());
        lock (queue)
        {
            var now = clock.GetUtcNow();
            while (queue.Count > 0 && queue.Peek() <= now - Window)
            {
                queue.Dequeue();
            }

            var at = now;
            if (queue.Count >= PerMinute(method))
            {
                // The slot frees when the oldest call in the window ages out.
                at = queue.ElementAt(queue.Count - PerMinute(method)) + Window;
            }

            if (_blocked.TryGetValue(teamId + "/" + method, out var until) && until > at)
            {
                at = until;
            }

            wait = at - now;
            if (wait > maxWait)
            {
                return false;
            }

            queue.Enqueue(at);
            return true;
        }
    }

    /// <summary>Slack said wait: nothing more for that method and workspace until then.</summary>
    public void Block(string teamId, string method, TimeSpan retryAfter) =>
        _blocked[teamId + "/" + method] = clock.GetUtcNow() + retryAfter;
}

/// <summary>How the client waits (a test replaces it so nothing sleeps).</summary>
public class SlackPacing
{
    public virtual Task DelayAsync(TimeSpan delay, CancellationToken ct) => delay <= TimeSpan.Zero ? Task.CompletedTask : Task.Delay(delay, ct);
}
