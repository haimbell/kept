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

    /// <summary>Registers a webhook in the workspace (Twenty's metadata API); its id. Kept's only write to Twenty, a
    /// workspace setting, never a record. Throws when the API key's role may not manage webhooks.</summary>
    Task<string> CreateWebhookAsync(TwentySettings settings, string targetUrl, IReadOnlyList<string> operations, string secret, CancellationToken ct) =>
        throw new NotSupportedException();

    Task DeleteWebhookAsync(TwentySettings settings, string id, CancellationToken ct) => Task.CompletedTask;
}

/// <summary>Links people open in Twenty (not the API). The app address comes from <see cref="TwentySettings.AppUrl"/>.</summary>
public static class TwentyLinks
{
    /// <summary>The link to one record in Twenty's app: {app}/object/{object}/{id} ("task", "company").</summary>
    public static string Record(string appUrl, string objectNameSingular, string id) => $"{appUrl.TrimEnd('/')}/object/{objectNameSingular}/{Uri.EscapeDataString(id)}";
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
/// <param name="LinkUrl">
/// Where people open Twenty, when Kept calls it at another address (an in-cluster service behind a public host). Null:
/// links follow <paramref name="BaseUrl"/>.
/// </param>
/// <param name="IncludeAutoCreated">
/// Companies and people Twenty added from its own email and calendar sync count as clients too. Off unless an admin
/// turns it on: that sync adds everyone anyone wrote to or met (vendors, events, cold outreach), so such a record counts
/// only once it has an account owner or a tier, or a person's company counts.
/// </param>
/// <param name="WebhookSecret">Signs the webhook Twenty sends Kept (<see cref="TwentyWebhooks"/>); kept across reconnects.</param>
/// <param name="WebhookId">The webhook Kept registered in Twenty; null when it couldn't (then an admin adds it by hand).</param>
/// <param name="WebhookError">Why registering it failed, for the admin.</param>
public sealed record TwentySettings(string BaseUrl, string ApiKey, string? TierField, IReadOnlyDictionary<string, string>? TierMap, string? DetectedTierField = null,
    bool TasksEnabled = true, string? LinkUrl = null, bool IncludeAutoCreated = false, string? WebhookSecret = null, string? WebhookId = null, string? WebhookError = null)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>The field the sync reads tiers from: the admin's pick, else the detected one, else none.</summary>
    [JsonIgnore]
    public string? EffectiveTierField => string.IsNullOrWhiteSpace(TierField) ? DetectedTierField : TierField;

    /// <summary>
    /// Where records open in Twenty's app: the link address when one is set. Otherwise, self-hosted, the app and the API
    /// share one address; Twenty Cloud's API at api.twenty.com serves app.twenty.com, which sends a signed-in person on
    /// to their workspace.
    /// </summary>
    [JsonIgnore]
    public string AppUrl =>
        !string.IsNullOrWhiteSpace(LinkUrl) ? LinkUrl.Trim().TrimEnd('/')
        : Uri.TryCreate(BaseUrl, UriKind.Absolute, out var uri) && uri.Host.Equals("api.twenty.com", StringComparison.OrdinalIgnoreCase) ? "https://app.twenty.com"
        : BaseUrl.TrimEnd('/');

    /// <summary>The link to one record in Twenty's app: {app}/object/{object}/{id} ("task", "company").</summary>
    public string RecordUrl(string objectNameSingular, string id) => TwentyLinks.Record(AppUrl, objectNameSingular, id);

    public string ToJson() => JsonSerializer.Serialize(this, Json);

    public static TwentySettings FromJson(string json) => JsonSerializer.Deserialize<TwentySettings>(json, Json)!;
}
