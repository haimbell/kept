using System.Text.Json;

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
/// <param name="TierField">The company or person field that holds the client tier ("tier", "plan").</param>
/// <param name="TierMap">Optional mapping from the field's raw values to Kept tier names ("KEY_ACCOUNT" → "Key account").</param>
public sealed record TwentySettings(string BaseUrl, string ApiKey, string TierField, IReadOnlyDictionary<string, string>? TierMap)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public string ToJson() => JsonSerializer.Serialize(this, Json);

    public static TwentySettings FromJson(string json) => JsonSerializer.Deserialize<TwentySettings>(json, Json)!;
}
