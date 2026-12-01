using System.Globalization;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Kept.Core.Intake;

namespace Kept.Api.Sources.Fireflies;

/// <summary>A meeting as Fireflies reports it: what Kept needs to turn its action items into work.</summary>
/// <param name="ActionItems">The summary's action items as Fireflies writes them (markdown grouped by owner); null until summarised.</param>
public sealed record FirefliesMeeting(
    string Id,
    string Title,
    DateTimeOffset Date,
    string? Url,
    string? OrganizerEmail,
    IReadOnlyList<FirefliesAttendee> Attendees,
    string? ActionItems);

public sealed record FirefliesAttendee(string? Email, string? Name);

/// <summary>Whose key it is.</summary>
public sealed record FirefliesAccount(string Email, string? Name, bool Admin);

/// <summary>Fireflies' GraphQL API, read-only.</summary>
public interface IFirefliesClient
{
    /// <summary>Meetings created after <paramref name="from"/>, newest first, with their summary's action items.</summary>
    Task<IReadOnlyList<FirefliesMeeting>> MeetingsAsync(string apiKey, DateTimeOffset from, CancellationToken ct);

    /// <summary>Checks the key: whose it is. Throws <see cref="ConnectorAuthException"/> when Fireflies refuses it.</summary>
    Task<FirefliesAccount> AccountAsync(string apiKey, CancellationToken ct);
}

/// <summary>POST https://api.fireflies.ai/graphql with the API key as a bearer token.</summary>
public sealed class FirefliesHttpClient(HttpClient http) : IFirefliesClient
{
    public const string Endpoint = "https://api.fireflies.ai/graphql";

    /// <summary>Fireflies returns at most 50 meetings a query.</summary>
    private const int PageSize = 50;

    /// <summary>Stops a runaway paging loop: 500 meetings in one read is far past a few days of a team's calls.</summary>
    private const int MaxPages = 10;

    private const string MeetingsQuery = """
        query Meetings($from: DateTime, $limit: Int, $skip: Int) {
          transcripts(fromDate: $from, limit: $limit, skip: $skip) {
            id title date organizer_email transcript_url
            meeting_attendees { email displayName name }
            summary { action_items }
          }
        }
        """;

    public async Task<IReadOnlyList<FirefliesMeeting>> MeetingsAsync(string apiKey, DateTimeOffset from, CancellationToken ct)
    {
        var meetings = new List<FirefliesMeeting>();
        for (var page = 0; page < MaxPages; page++)
        {
            var data = await QueryAsync(apiKey, MeetingsQuery, new { from = from.UtcDateTime.ToString("o", CultureInfo.InvariantCulture), limit = PageSize, skip = page * PageSize }, ct);
            var list = data.TryGetProperty("transcripts", out var t) && t.ValueKind == JsonValueKind.Array ? t.EnumerateArray().ToList() : [];
            meetings.AddRange(list.Select(Meeting).OfType<FirefliesMeeting>());
            if (list.Count < PageSize)
            {
                break;
            }
        }

        return meetings;
    }

    public async Task<FirefliesAccount> AccountAsync(string apiKey, CancellationToken ct)
    {
        var data = await QueryAsync(apiKey, "{ user { email name is_admin } }", null, ct);
        var user = data.TryGetProperty("user", out var u) && u.ValueKind == JsonValueKind.Object ? u : throw new ConnectorAuthException("Fireflies didn't say whose key this is.");
        return new FirefliesAccount(Str(user, "email") ?? "", Str(user, "name"), user.TryGetProperty("is_admin", out var a) && a.ValueKind == JsonValueKind.True);
    }

    private async Task<JsonElement> QueryAsync(string apiKey, string query, object? variables, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, Endpoint) { Content = JsonContent.Create(new { query, variables }) };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
        using var response = await http.SendAsync(request, ct);
        // A refused key comes back as HTTP 500 with code auth_failed: read the body before the status.
        using var doc = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
        var root = doc.RootElement;
        if (root.TryGetProperty("errors", out var errors) && errors.ValueKind == JsonValueKind.Array && errors.GetArrayLength() > 0)
        {
            var codes = errors.EnumerateArray().Select(e => Str(e, "code") ?? (e.TryGetProperty("extensions", out var x) ? Str(x, "code") : null)).ToList();
            if (codes.Any(c => c is "auth_failed" or "invalid_api_key" or "forbidden"))
            {
                throw new ConnectorAuthException("Fireflies refused the API key.");
            }

            throw new HttpRequestException($"Fireflies: {string.Join(", ", codes.OfType<string>().DefaultIfEmpty("error"))}", null, response.StatusCode);
        }

        response.EnsureSuccessStatusCode();
        return root.TryGetProperty("data", out var data) ? data.Clone() : default;
    }

    private static FirefliesMeeting? Meeting(JsonElement m)
    {
        if (Str(m, "id") is not { Length: > 0 } id)
        {
            return null;
        }

        // date: milliseconds since the epoch.
        var date = m.TryGetProperty("date", out var d) && d.ValueKind == JsonValueKind.Number && d.TryGetInt64(out var ms)
            ? DateTimeOffset.FromUnixTimeMilliseconds(ms)
            : DateTimeOffset.UnixEpoch;
        var attendees = m.TryGetProperty("meeting_attendees", out var a) && a.ValueKind == JsonValueKind.Array
            ? a.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.Object).Select(x => new FirefliesAttendee(Str(x, "email"), Str(x, "displayName") ?? Str(x, "name"))).ToList()
            : [];
        var items = m.TryGetProperty("summary", out var s) && s.ValueKind == JsonValueKind.Object ? Str(s, "action_items") : null;
        return new FirefliesMeeting(id, Str(m, "title") ?? "Meeting", date, Str(m, "transcript_url"), Str(m, "organizer_email"), attendees, items);
    }

    private static string? Str(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
}
