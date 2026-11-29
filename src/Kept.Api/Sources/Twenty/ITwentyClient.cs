using System.Text.Json;
using System.Text.Json.Serialization;

namespace Kept.Api.Sources.Twenty;

/// <summary>Twenty's REST API, read-only. The HTTP implementation calls the workspace; tests use a fake.</summary>
public interface ITwentyClient
{
    /// <summary>One page of an object ("companies", "people", "workspaceMembers", "tasks"): its records and the next cursor.</summary>
    /// <param name="query">Extra query parameters, already encoded ("depth=1&amp;filter=…"); null for none.</param>
    Task<TwentyPage> ListAsync(TwentySettings settings, string objectName, string? cursor, CancellationToken ct, string? query = null);

    /// <summary>One record ("companies", id) for the task panel, read live; null when it is gone.</summary>
    Task<JsonElement?> GetAsync(TwentySettings settings, string objectName, string id, CancellationToken ct) => Task.FromResult<JsonElement?>(null);
}

/// <summary>Links people open in Twenty (not the API).</summary>
public static class TwentyLinks
{
    /// <summary>
    /// The app address for a workspace's API root: Twenty Cloud's API (api.twenty.com) is served from app.twenty.com;
    /// a self-hosted workspace serves both from the same address.
    /// </summary>
    public static string AppBase(string apiBase)
    {
        var trimmed = apiBase.TrimEnd('/');
        if (!Uri.TryCreate(trimmed, UriKind.Absolute, out var uri)) return trimmed;
        var host = uri.Host.StartsWith("api.", StringComparison.OrdinalIgnoreCase) && uri.Host.EndsWith("twenty.com", StringComparison.OrdinalIgnoreCase)
            ? "app." + uri.Host[4..]
            : uri.Host;
        return new UriBuilder(uri.Scheme, host, uri.IsDefaultPort ? -1 : uri.Port).Uri.ToString().TrimEnd('/');
    }

    /// <summary>"https://app.twenty.com/object/company/{id}".</summary>
    public static string Company(string apiBase, string id) => $"{AppBase(apiBase)}/object/company/{Uri.EscapeDataString(id)}";

    public static string Person(string apiBase, string id) => $"{AppBase(apiBase)}/object/person/{Uri.EscapeDataString(id)}";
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
/// <param name="TasksEnabled">Twenty tasks assigned to people in Kept become their work. On unless an admin turns it off.</param>
public sealed record TwentySettings(string BaseUrl, string ApiKey, string? TierField, IReadOnlyDictionary<string, string>? TierMap, string? DetectedTierField = null,
    bool TasksEnabled = true)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>The field the sync reads tiers from: the admin's pick, else the detected one, else none.</summary>
    [JsonIgnore]
    public string? EffectiveTierField => string.IsNullOrWhiteSpace(TierField) ? DetectedTierField : TierField;

    /// <summary>
    /// Where records open in Twenty's app. Self-hosted, the app and the API share one address; Twenty Cloud's API at
    /// api.twenty.com serves app.twenty.com, which sends a signed-in person on to their workspace.
    /// </summary>
    [JsonIgnore]
    public string AppUrl =>
        Uri.TryCreate(BaseUrl, UriKind.Absolute, out var uri) && uri.Host.Equals("api.twenty.com", StringComparison.OrdinalIgnoreCase)
            ? "https://app.twenty.com"
            : BaseUrl.TrimEnd('/');

    /// <summary>The link to one record in Twenty's app: {app}/object/{object}/{id} ("task", "company").</summary>
    public string RecordUrl(string objectNameSingular, string id) => $"{AppUrl}/object/{objectNameSingular}/{Uri.EscapeDataString(id)}";

    public string ToJson() => JsonSerializer.Serialize(this, Json);

    public static TwentySettings FromJson(string json) => JsonSerializer.Deserialize<TwentySettings>(json, Json)!;
}
