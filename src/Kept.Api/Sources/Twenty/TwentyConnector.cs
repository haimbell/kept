using System.Text.Json;
using Kept.Core.Integrations;

namespace Kept.Api.Sources.Twenty;

/// <summary>
/// Twenty CRM, org-level and read-only: companies (domain, account owner, tier field) and people (emails, company,
/// tier field). A person without a tier of their own takes their company's.
/// </summary>
public sealed class TwentyConnector(ITwentyClient twenty) : IClientDirectory
{
    /// <summary>Stops a runaway paging loop on a broken cursor.</summary>
    private const int MaxPages = 500;

    public string Provider => Providers.Twenty;

    public async Task<ClientDirectory> ReadClientsAsync(ConnectorSession session, CancellationToken ct)
    {
        var settings = TwentySettings.FromJson(session.Credentials);
        var clients = new List<CrmClient>();

        foreach (var company in await AllAsync(settings, "companies", ct))
        {
            clients.Add(new CrmClient(
                CrmRecordKind.Company,
                Str(company, "id")!,
                Str(company, "name") ?? "",
                Domain(company),
                [],
                null,
                Tier(company, settings),
                Str(company, "accountOwnerId")));
        }

        foreach (var person in await AllAsync(settings, "people", ct))
        {
            var emails = new List<string>();
            if (person.TryGetProperty("emails", out var e) && e.ValueKind == JsonValueKind.Object)
            {
                if (Str(e, "primaryEmail") is { Length: > 0 } primary) emails.Add(primary.ToLowerInvariant());
                if (e.TryGetProperty("additionalEmails", out var more) && more.ValueKind == JsonValueKind.Array)
                {
                    emails.AddRange(more.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!.ToLowerInvariant()));
                }
            }

            var name = person.TryGetProperty("name", out var n) && n.ValueKind == JsonValueKind.Object
                ? $"{Str(n, "firstName")} {Str(n, "lastName")}".Trim()
                : Str(person, "name") ?? "";
            clients.Add(new CrmClient(CrmRecordKind.Person, Str(person, "id")!, name, null, emails, Str(person, "companyId"), Tier(person, settings), Str(person, "accountOwnerId")));
        }

        var owners = (await AllAsync(settings, "workspaceMembers", ct))
            .Select(m => new CrmOwner(Str(m, "id")!, (Str(m, "userEmail") ?? "").ToLowerInvariant()))
            .Where(o => o.Email.Length > 0)
            .ToList();
        return new ClientDirectory(clients, owners);
    }

    private async Task<List<JsonElement>> AllAsync(TwentySettings settings, string objectName, CancellationToken ct)
    {
        var all = new List<JsonElement>();
        string? cursor = null;
        for (var i = 0; i < MaxPages; i++)
        {
            var page = await twenty.ListAsync(settings, objectName, cursor, ct);
            all.AddRange(page.Records.Where(r => Str(r, "id") is not null));
            cursor = page.NextCursor;
            if (cursor is null)
            {
                break;
            }
        }

        return all;
    }

    /// <summary>The configured field's value: a text, a select (its value) or a multi-select (the first), mapped if a map is set.</summary>
    private static string? Tier(JsonElement record, TwentySettings settings)
    {
        if (!record.TryGetProperty(settings.TierField, out var v))
        {
            return null;
        }

        var raw = v.ValueKind switch
        {
            JsonValueKind.String => v.GetString(),
            JsonValueKind.Number => v.GetRawText(),
            JsonValueKind.Array => v.EnumerateArray().Select(x => x.ValueKind == JsonValueKind.String ? x.GetString() : null).FirstOrDefault(x => x is not null),
            _ => null,
        };
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        if (settings.TierMap is { Count: > 0 } map)
        {
            var hit = map.FirstOrDefault(kv => string.Equals(kv.Key, raw, StringComparison.OrdinalIgnoreCase));
            return hit.Key is null ? null : hit.Value;
        }

        return raw;
    }

    private static string? Domain(JsonElement company)
    {
        var url = company.TryGetProperty("domainName", out var d)
            ? d.ValueKind == JsonValueKind.Object ? Str(d, "primaryLinkUrl") : d.ValueKind == JsonValueKind.String ? d.GetString() : null
            : null;
        if (string.IsNullOrWhiteSpace(url))
        {
            return null;
        }

        var host = Uri.TryCreate(url.Contains("://", StringComparison.Ordinal) ? url : "https://" + url, UriKind.Absolute, out var uri) ? uri.Host : url;
        host = host.ToLowerInvariant();
        return host.StartsWith("www.", StringComparison.Ordinal) ? host[4..] : host;
    }

    private static string? Str(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
}
