using System.Text.Json;
using System.Text.Json.Serialization;

namespace Kept.Api.Sources.Twenty;

/// <summary>Twenty's REST API, read-only. The HTTP implementation calls the workspace; tests use a fake.</summary>
public interface ITwentyClient
{
    /// <summary>One page of an object ("companies", "people", "workspaceMembers"): its records and the next cursor.</summary>
    Task<TwentyPage> ListAsync(TwentySettings settings, string objectName, string? cursor, CancellationToken ct);
}

/// <summary>Each record is raw JSON, so the configured tier field can be any field, custom ones included.</summary>
public sealed record TwentyPage(IReadOnlyList<JsonElement> Records, string? NextCursor);

/// <summary>What a Twenty connection stores, encrypted.</summary>
/// <param name="BaseUrl">The workspace's API root, e.g. https://api.twenty.com or https://crm.example.com.</param>
/// <param name="TierField">
/// The company or person field an admin chose for the client tier ("tier", "plan"). Null: detect it — and when the CRM
/// has none, tiers are optional and every client counts the same until some are marked in Kept.
/// </param>
/// <param name="TierMap">Optional mapping from the field's raw values to Kept tier names ("KEY_ACCOUNT" → "Key account").</param>
/// <param name="DetectedTierField">What the last sync found when <paramref name="TierField"/> is null; null when nothing looked like a tier.</param>
public sealed record TwentySettings(string BaseUrl, string ApiKey, string? TierField, IReadOnlyDictionary<string, string>? TierMap, string? DetectedTierField = null)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>The field the sync reads tiers from: the admin's pick, else the detected one, else none.</summary>
    [JsonIgnore]
    public string? EffectiveTierField => string.IsNullOrWhiteSpace(TierField) ? DetectedTierField : TierField;

    public string ToJson() => JsonSerializer.Serialize(this, Json);

    public static TwentySettings FromJson(string json) => JsonSerializer.Deserialize<TwentySettings>(json, Json)!;
}
