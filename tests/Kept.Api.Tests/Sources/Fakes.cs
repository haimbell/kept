using System.Collections.Concurrent;
using System.Text.Json;
using Kept.Api.Sources.Fireflies;
using Kept.Api.Sources.Google;
using Kept.Api.Sources.Twenty;

namespace Kept.Api.Tests.Sources;

/// <summary>
/// Google in memory: an account per email, access tokens "at-{email}". It records every mailbox read, so tests
/// can prove what Kept never looked at. Gmail search honours the <c>from:(…)</c> list like Gmail does.
/// </summary>
internal sealed class FakeGoogle : IGoogleClient
{
    public ConcurrentDictionary<string, List<GoogleThread>> Threads { get; } = new();
    public ConcurrentDictionary<string, List<GoogleEvent>> Events { get; } = new();

    /// <summary>What an incremental (sync token) calendar read returns, per account.</summary>
    public ConcurrentDictionary<string, List<GoogleEvent>> Changes { get; } = new();

    /// <summary>Accounts whose consent screen had the permission unticked.</summary>
    public HashSet<string> DeclinedScopes { get; } = [];

    /// <summary>Accounts whose grant Google ended (revoked, or a Testing app's 7 days): refreshing answers invalid_grant.</summary>
    public HashSet<string> EndedGrants { get; } = [];

    /// <summary>The login hint of every sign-in started, null when Google's account chooser opens without one.</summary>
    public ConcurrentQueue<string?> LoginHints { get; } = new();

    public ConcurrentQueue<string> Reads { get; } = new();
    public ConcurrentQueue<string> Queries { get; } = new();
    public ConcurrentQueue<string> TokensUsed { get; } = new();

    /// <summary>Message texts by message id, for the task panel's live read; every read is recorded.</summary>
    public ConcurrentDictionary<string, string> Texts { get; } = new();
    public ConcurrentQueue<string> TextReads { get; } = new();

    public static string StateOf(string url)
    {
        var query = new Uri(url).Query.TrimStart('?').Split('&').Select(p => p.Split('=', 2)).ToDictionary(p => p[0], p => Uri.UnescapeDataString(p[1]));
        return query["state"];
    }

    public string AuthorizeUrl(string state, IReadOnlyCollection<string> scopes, string redirectUri, string? loginHint)
    {
        LoginHints.Enqueue(loginHint);
        return $"https://accounts.example/auth?state={Uri.EscapeDataString(state)}&scope={Uri.EscapeDataString(string.Join(' ', scopes))}&redirect_uri={Uri.EscapeDataString(redirectUri)}";
    }

    public Task<GoogleToken> ExchangeCodeAsync(string code, string redirectUri, CancellationToken ct)
    {
        var email = code["code:".Length..];
        var scopes = DeclinedScopes.Contains(email)
            ? "openid email"
            : $"openid email {GoogleScopes.CalendarEvents} {GoogleScopes.GmailRead}";
        return Task.FromResult(new GoogleToken("at-" + email, "rt-" + email, 3600, scopes));
    }

    public Task<GoogleToken> RefreshAsync(string refreshToken, CancellationToken ct) =>
        EndedGrants.Contains(refreshToken["rt-".Length..])
            ? throw new GoogleAuthException("Google token endpoint answered 400.", grantEnded: true)
            : Task.FromResult(new GoogleToken("at-" + refreshToken["rt-".Length..], null, 3600, ""));

    public Task<string> AccountEmailAsync(string accessToken, CancellationToken ct) => Task.FromResult(Account(accessToken));

    public Task<GoogleEventsPage> ListEventsAsync(string accessToken, DateTimeOffset? from, DateTimeOffset? to, string? syncToken, string? pageToken, CancellationToken ct)
    {
        var account = Account(accessToken);
        var items = syncToken is null ? Events.GetValueOrDefault(account, []) : Changes.GetValueOrDefault(account, []);
        return Task.FromResult(new GoogleEventsPage(items, null, $"sync-{account}-{(syncToken is null ? 1 : 2)}"));
    }

    public Task<GoogleThreadsPage> SearchThreadsAsync(string accessToken, string query, string? pageToken, CancellationToken ct)
    {
        var account = Account(accessToken);
        Queries.Enqueue(query);
        var start = query.IndexOf("from:(", StringComparison.Ordinal) + "from:(".Length;
        var senders = query[start..query.LastIndexOf(')')].Split(" OR ", StringSplitOptions.TrimEntries);
        var matches = Threads.GetValueOrDefault(account, [])
            .Where(t => t.Messages.Any(m => senders.Any(s => From(m).EndsWith(s.Contains('@') ? s : "@" + s, StringComparison.OrdinalIgnoreCase) || From(m).EndsWith("." + s, StringComparison.OrdinalIgnoreCase))))
            .Select(t => t.Id)
            .ToList();
        return Task.FromResult(new GoogleThreadsPage(matches, null));
    }

    public Task<GoogleThread> GetThreadAsync(string accessToken, string threadId, CancellationToken ct)
    {
        var account = Account(accessToken);
        Reads.Enqueue($"{account}:{threadId}");
        return Task.FromResult(Threads.GetValueOrDefault(account, []).Single(t => t.Id == threadId));
    }

    public Task<string?> GetMessageTextAsync(string accessToken, string messageId, int maxChars, CancellationToken ct)
    {
        Account(accessToken);
        TextReads.Enqueue(messageId);
        return Task.FromResult(Texts.TryGetValue(messageId, out var text) ? (text.Length > maxChars ? text[..maxChars] : text) : null);
    }

    public void AddMessage(string account, string threadId, string from, string to, DateTimeOffset at, string subject = "Renewal", string? messageId = null)
    {
        var list = Threads.GetOrAdd(account, _ => []);
        var thread = list.FirstOrDefault(t => t.Id == threadId);
        var message = new GoogleMessage($"{threadId}-{at.ToUnixTimeSeconds()}", at.ToUnixTimeMilliseconds(), ["INBOX"], "Could you send the updated quote?",
            new Dictionary<string, string> { ["From"] = from, ["To"] = to, ["Subject"] = subject, ["Message-ID"] = messageId ?? $"<{threadId}-{at.ToUnixTimeSeconds()}@mail.example>" });
        if (thread is null)
        {
            list.Add(new GoogleThread(threadId, [message]));
        }
        else
        {
            list[list.IndexOf(thread)] = thread with { Messages = [.. thread.Messages, message] };
        }
    }

    private string Account(string accessToken)
    {
        TokensUsed.Enqueue(accessToken);
        return accessToken["at-".Length..];
    }

    private static string From(GoogleMessage m) => Kept.Core.Integrations.MailAddress.Parse(m.Headers.GetValueOrDefault("From")).Email;
}

/// <summary>Twenty in memory: records by object name, one page each.</summary>
internal sealed class FakeTwenty : ITwentyClient
{
    public Dictionary<string, List<string>> Records { get; } = [];
    public List<string> ApiKeysUsed { get; } = [];

    /// <summary>The API address each call went to.</summary>
    public ConcurrentQueue<string> BaseUrlsUsed { get; } = new();

    public Task<JsonElement?> GetAsync(TwentySettings settings, string objectName, string id, CancellationToken ct)
    {
        ApiKeysUsed.Add(settings.ApiKey);
        BaseUrlsUsed.Enqueue(settings.BaseUrl);
        var hit = Records.GetValueOrDefault(objectName, []).Select(json => JsonDocument.Parse(json).RootElement.Clone())
            .FirstOrDefault(r => r.TryGetProperty("id", out var v) && v.GetString() == id);
        return Task.FromResult<JsonElement?>(hit.ValueKind == JsonValueKind.Undefined ? null : hit);
    }

    /// <summary>Every list call: the object and its extra query.</summary>
    public ConcurrentQueue<(string Object, string? Query)> Calls { get; } = new();

    /// <summary>Webhooks registered in the fake workspace: id → (url, operations, secret). <see cref="RefuseWebhooks"/>
    /// plays an API key whose role may not manage webhooks.</summary>
    public ConcurrentDictionary<string, (string Url, IReadOnlyList<string> Operations, string Secret)> Webhooks { get; } = new();

    public bool RefuseWebhooks { get; set; }

    public Task<string> CreateWebhookAsync(TwentySettings settings, string targetUrl, IReadOnlyList<string> operations, string secret, CancellationToken ct)
    {
        if (RefuseWebhooks) throw new HttpRequestException("Forbidden resource", null, System.Net.HttpStatusCode.Forbidden);
        var id = Guid.NewGuid().ToString();
        Webhooks[id] = (targetUrl, operations, secret);
        return Task.FromResult(id);
    }

    public Task DeleteWebhookAsync(TwentySettings settings, string id, CancellationToken ct)
    {
        Webhooks.TryRemove(id, out _);
        return Task.CompletedTask;
    }

    public Task<TwentyPage> ListAsync(TwentySettings settings, string objectName, string? cursor, CancellationToken ct, string? query = null)
    {
        ApiKeysUsed.Add(settings.ApiKey);
        BaseUrlsUsed.Enqueue(settings.BaseUrl);
        Calls.Enqueue((objectName, query));
        var records = Records.GetValueOrDefault(objectName, []).Select(json => JsonDocument.Parse(json).RootElement.Clone()).ToList();
        return Task.FromResult(new TwentyPage(records, null));
    }
}

/// <summary>Fireflies in memory: the team's meetings, and the one key it accepts.</summary>
internal sealed class FakeFireflies : IFirefliesClient
{
    public const string GoodKey = "ff-good";

    public List<FirefliesMeeting> Meetings { get; } = [];

    /// <summary>The fromDate of every meetings read.</summary>
    public ConcurrentQueue<DateTimeOffset> Reads { get; } = new();

    /// <summary>Thrown by the next meetings reads: a server that doesn't answer in time.</summary>
    public Exception? Fails { get; set; }

    public Task<IReadOnlyList<FirefliesMeeting>> MeetingsAsync(string apiKey, DateTimeOffset from, CancellationToken ct)
    {
        Check(apiKey);
        if (Fails is { } failure) throw failure;
        Reads.Enqueue(from);
        return Task.FromResult<IReadOnlyList<FirefliesMeeting>>([.. Meetings.Where(m => m.Date > from).OrderByDescending(m => m.Date)]);
    }

    public Task<FirefliesAccount> AccountAsync(string apiKey, CancellationToken ct)
    {
        Check(apiKey);
        return Task.FromResult(new FirefliesAccount("dana@example.com", "Dana Levi", true));
    }

    private static void Check(string apiKey)
    {
        if (apiKey != GoodKey) throw new Kept.Core.Intake.ConnectorAuthException("Fireflies refused the API key.");
    }
}
