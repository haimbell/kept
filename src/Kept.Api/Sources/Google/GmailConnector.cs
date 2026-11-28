using System.Globalization;
using Kept.Core.Integrations;

namespace Kept.Api.Sources.Google;

/// <summary>
/// Gmail, per person or a shared inbox: finds threads from client senders only (the search itself is limited to
/// them, so other mail is never fetched) and reads their metadata. Read-only; never a body.
/// </summary>
public sealed class GmailConnector(IGoogleClient google, TimeProvider clock) : ITriggerSource
{
    /// <summary>Gmail's search has a length limit; senders go in batches.</summary>
    private const int SendersPerQuery = 25;

    public string Provider => Providers.Gmail;

    public async Task<IReadOnlyList<MailThreadRef>> FindThreadsAsync(ConnectorSession session, IReadOnlyCollection<string> senders, DateTimeOffset since, CancellationToken ct)
    {
        if (senders.Count == 0)
        {
            return [];
        }

        var (_, token) = await GoogleCredentials.AccessAsync(session, google, clock, ct);
        var after = since.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);
        var found = new List<MailThreadRef>();
        foreach (var batch in senders.Chunk(SendersPerQuery))
        {
            var query = $"in:inbox after:{after} from:({string.Join(" OR ", batch.Select(Quote))})";
            string? page = null;
            do
            {
                var result = await google.SearchThreadsAsync(token, query, page, ct);
                found.AddRange(result.ThreadIds.Select(id => new MailThreadRef(id)));
                page = result.NextPageToken;
            }
            while (page is not null);
        }

        return [.. found.DistinctBy(t => t.ThreadId)];
    }

    public async Task<IReadOnlyList<MailMessage>> ReadThreadAsync(ConnectorSession session, string threadId, CancellationToken ct)
    {
        var (_, token) = await GoogleCredentials.AccessAsync(session, google, clock, ct);
        var thread = await google.GetThreadAsync(token, threadId, ct);
        return [.. thread.Messages.Select(ToMessage)];
    }

    public static MailMessage ToMessage(GoogleMessage m)
    {
        string? H(string name) => m.Headers.TryGetValue(name, out var v) ? v : null;
        var from = MailAddress.Parse(H("From"));
        return new MailMessage(
            m.Id,
            DateTimeOffset.FromUnixTimeMilliseconds(m.InternalDateMs),
            from,
            MailAddress.ParseList(H("To")),
            MailAddress.ParseList(H("Cc")),
            H("Subject"),
            H("Message-ID")?.Trim(),
            MailThreads.LooksAutomated(from.Email, H("Precedence"), H("List-Unsubscribe"), H("Auto-Submitted")),
            m.Snippet);
    }

    private static string Quote(string sender) => sender.Trim().TrimStart('*').TrimStart('@').Replace("\"", "");
}
