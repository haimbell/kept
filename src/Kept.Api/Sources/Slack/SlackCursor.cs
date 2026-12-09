using System.Text.Json;

namespace Kept.Api.Sources.Slack;

/// <summary>
/// Where the next Slack pull starts (as Slack ts strings). Every pull goes round the busy DMs and group DMs (a recent
/// message, an open signal, or inside the wait) in id order; a round interrupted by a rate limit resumes after
/// <see cref="DmAfter"/>. The quiet ones are read by a slower sweep, which resumes after <see cref="SweepAfter"/>.
/// Mentions advance only when a search pass finished.
/// </summary>
/// <param name="DmOldest">Messages after this are new in this DM round.</param>
/// <param name="DmRoundStart">When the current round started: the next round's <see cref="DmOldest"/>.</param>
/// <param name="DmAfter">The last DM done in the current round.</param>
/// <param name="MentionsOldest">Mentions after this are new.</param>
/// <param name="Waiting">DMs whose unanswered messages are still inside the wait: DM id → the first one's ts, re-read until they count or get answered.</param>
/// <param name="Active">Busy DMs: DM id → the latest message's ts Kept saw in it, within the lookback (only the most recent ones, so the cursor stays small).</param>
/// <param name="SweptAt">When the last finished sweep of the quiet DMs started: the next sweep reads what came after it.</param>
/// <param name="SweepStart">When the current sweep started (null: none running).</param>
/// <param name="SweepAfter">The last quiet DM done in the current sweep.</param>
public sealed record SlackCursor(string? DmOldest = null, string? DmRoundStart = null, string? DmAfter = null, string? MentionsOldest = null,
    IReadOnlyDictionary<string, string>? Waiting = null, IReadOnlyDictionary<string, string>? Active = null,
    string? SweptAt = null, string? SweepStart = null, string? SweepAfter = null)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull };

    public string ToJson() => JsonSerializer.Serialize(this, Json);

    public static SlackCursor Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return new();
        }

        try
        {
            return JsonSerializer.Deserialize<SlackCursor>(json, Json) ?? new();
        }
        catch (JsonException)
        {
            return new();
        }
    }
}
