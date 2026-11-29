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
}
