using System.Net.Http.Headers;
using System.Text.Json;

namespace Kept.Api.Sources.Twenty;

/// <summary>GET {base}/rest/{object}?limit=60[&amp;{query}]&amp;starting_after={cursor} with the workspace API key.</summary>
public sealed class TwentyHttpClient(HttpClient http) : ITwentyClient
{
    public async Task<TwentyPage> ListAsync(TwentySettings settings, string objectName, string? cursor, CancellationToken ct, string? query = null)
    {
        var url = $"{settings.BaseUrl.TrimEnd('/')}/rest/{objectName}?limit=60" + (query is null ? "" : "&" + query) + (cursor is null ? "" : "&starting_after=" + Uri.EscapeDataString(cursor));
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", settings.ApiKey);
        using var response = await http.SendAsync(request, ct);
        response.EnsureSuccessStatusCode();
        using var doc = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
        var root = doc.RootElement;
        var records = root.TryGetProperty("data", out var data) && data.TryGetProperty(objectName, out var list)
            ? list.EnumerateArray().Select(r => r.Clone()).ToList()
            : [];
        string? next = null;
        if (root.TryGetProperty("pageInfo", out var info) && info.TryGetProperty("hasNextPage", out var more) && more.ValueKind == JsonValueKind.True)
        {
            next = info.TryGetProperty("endCursor", out var end) ? end.GetString() : null;
        }

        return new TwentyPage(records, next);
    }

    public async Task<JsonElement?> GetAsync(TwentySettings settings, string objectName, string id, CancellationToken ct)
    {
        var url = $"{settings.BaseUrl.TrimEnd('/')}/rest/{objectName}/{Uri.EscapeDataString(id)}";
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", settings.ApiKey);
        using var response = await http.SendAsync(request, ct);
        if (response.StatusCode == System.Net.HttpStatusCode.NotFound) return null;
        response.EnsureSuccessStatusCode();
        using var doc = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
        // { "data": { "company": { … } } }
        if (doc.RootElement.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Object)
        {
            foreach (var p in data.EnumerateObject())
            {
                if (p.Value.ValueKind == JsonValueKind.Object) return p.Value.Clone();
            }
        }

        return null;
    }

    public async Task<string> CreateWebhookAsync(TwentySettings settings, string targetUrl, IReadOnlyList<string> operations, string secret, CancellationToken ct)
    {
        const string mutation = "mutation($input: CreateWebhookInput!) { createWebhook(input: $input) { id } }";
        var data = await MetadataAsync(settings, mutation, new { input = new { targetUrl, operations, secret, description = "Kept: work changes as they happen" } }, ct);
        return data.GetProperty("createWebhook").GetProperty("id").GetString()!;
    }

    public async Task DeleteWebhookAsync(TwentySettings settings, string id, CancellationToken ct) =>
        await MetadataAsync(settings, "mutation($id: UUID!) { deleteWebhook(id: $id) { id } }", new { id }, ct);

    /// <summary>POST {base}/metadata: Twenty's GraphQL API for workspace settings. Its data, or an error with Twenty's message.</summary>
    private async Task<JsonElement> MetadataAsync(TwentySettings settings, string query, object variables, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, $"{settings.BaseUrl.TrimEnd('/')}/metadata")
        {
            Content = System.Net.Http.Json.JsonContent.Create(new { query, variables }),
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", settings.ApiKey);
        using var response = await http.SendAsync(request, ct);
        using var doc = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
        var root = doc.RootElement;
        if (root.TryGetProperty("errors", out var errors) && errors.ValueKind == JsonValueKind.Array && errors.GetArrayLength() > 0)
        {
            throw new HttpRequestException(errors[0].TryGetProperty("message", out var m) ? m.GetString() : "Twenty refused it", null, response.StatusCode);
        }

        response.EnsureSuccessStatusCode();
        return root.GetProperty("data").Clone();
    }
}
