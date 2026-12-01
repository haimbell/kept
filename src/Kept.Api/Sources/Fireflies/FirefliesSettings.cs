using System.Text.Json;

namespace Kept.Api.Sources.Fireflies;

/// <summary>The org's Fireflies connection: an admin's API key, which reads every meeting on the team.</summary>
/// <param name="Account">The email the key belongs to, shown to admins so they know whose key it is.</param>
public sealed record FirefliesSettings(string ApiKey, string? Account = null)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public string ToJson() => JsonSerializer.Serialize(this, Json);

    public static FirefliesSettings FromJson(string json) =>
        JsonSerializer.Deserialize<FirefliesSettings>(json, Json) ?? throw new InvalidOperationException("Fireflies settings are empty.");
}

/// <summary>
/// What the Fireflies connection's cursor keeps between runs: when meetings were last read, and what that read found,
/// for the Connections screen.
/// </summary>
/// <param name="ReadAt">The last read; the next one goes back <see cref="FirefliesConnector.Revisit"/> before it.</param>
/// <param name="Meetings">Meetings the last read looked at.</param>
/// <param name="Items">Action items in them, for anyone.</param>
/// <param name="Assigned">Of those, the ones whose owner is someone in Kept (each became that person's work to accept).</param>
public sealed record FirefliesSyncState(DateTimeOffset? ReadAt = null, int? Meetings = null, int? Items = null, int? Assigned = null)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public string ToJson() => JsonSerializer.Serialize(this, Json);

    /// <summary>The stored cursor; anything unreadable means "read from the lookback".</summary>
    public static FirefliesSyncState Parse(string? cursor)
    {
        if (string.IsNullOrWhiteSpace(cursor) || !cursor.TrimStart().StartsWith('{'))
        {
            return new FirefliesSyncState();
        }

        try
        {
            return JsonSerializer.Deserialize<FirefliesSyncState>(cursor, Json) ?? new FirefliesSyncState();
        }
        catch (JsonException)
        {
            return new FirefliesSyncState();
        }
    }
}
