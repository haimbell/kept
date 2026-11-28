using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Kept.Core.Intake;

/// <summary>
/// The AI's decision on one signal, parsed defensively: unknown or out-of-range values fall back to safe defaults and a
/// dedup target must be one of the candidates offered (an alias like "t3"), so the model can't point at other work.
/// </summary>
public sealed partial record IntakeAiReply(
    bool NeedsAction,
    string? Why,
    string? Title,
    int? EffortMinutes,
    int? MinBlockMinutes,
    DateTimeOffset? DueAt,
    SignalUrgency? Urgency,
    string? Context,
    Guid? SameAsWorkItemId)
{
    /// <summary>The reply's JSON, or null when there is none (the caller falls back to the rules).</summary>
    public static IntakeAiReply? Parse(string? text, IReadOnlyDictionary<string, Guid> candidates)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        var match = JsonObject().Match(text);
        if (!match.Success)
        {
            return null;
        }

        JsonElement root;
        try
        {
            using var doc = JsonDocument.Parse(match.Value);
            root = doc.RootElement.Clone();
        }
        catch (JsonException)
        {
            return null;
        }

        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("needsAction", out var needs) || needs.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
        {
            return null;
        }

        string? Str(string name, int max) =>
            root.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String && v.GetString() is { } s && !string.IsNullOrWhiteSpace(s)
                ? IntakeRules.Clip(s.ReplaceLineEndings(" "), max)
                : null;

        int? Minutes(string name, int min, int max) =>
            root.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetDouble(out var d) && d > 0
                ? Math.Clamp((int)Math.Round(d), min, max)
                : null;

        DateTimeOffset? due = null;
        if (Str("dueAt", 40) is { } dueText && DateTimeOffset.TryParse(dueText, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var parsed))
        {
            due = parsed.ToUniversalTime();
        }

        SignalUrgency? urgency = Str("urgency", 10)?.ToLowerInvariant() switch
        {
            "high" => SignalUrgency.High,
            "low" => SignalUrgency.Low,
            "normal" => SignalUrgency.Normal,
            _ => null,
        };

        Guid? same = Str("sameAs", 20) is { } alias && candidates.TryGetValue(alias.Trim(), out var id) ? id : null;

        return new IntakeAiReply(
            needs.GetBoolean(),
            Str("why", IncomingSignal.MaxReason),
            Str("title", 200),
            Minutes("effortMinutes", 1, 7 * 24 * 60),
            Minutes("minBlockMinutes", 1, 480),
            due,
            urgency,
            Str("context", 100),
            same);
    }

    [GeneratedRegex(@"\{[\s\S]*\}")]
    private static partial Regex JsonObject();
}
