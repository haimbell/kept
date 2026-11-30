using System.Text.Json;
using Kept.Core.Integrations;

namespace Kept.Api.Sources.Twenty;

/// <summary>
/// Twenty CRM, org-level and read-only: companies (domain, account owner, tier field) and people (emails, company,
/// tier field). A person without a tier of their own takes their company's. With no tier field chosen, the sync looks
/// for one that is likely ("tier", "clientTier", "segment"…); with none found, clients come through untiered.
/// Records Twenty's own email and calendar sync added are marked, unless the admin counts them
/// (<see cref="TwentySettings.IncludeAutoCreated"/>).
/// </summary>
public sealed class TwentyConnector(ITwentyClient twenty) : IClientDirectory
{
    /// <summary>Stops a runaway paging loop on a broken cursor.</summary>
    private const int MaxPages = 500;

    /// <summary>Field names that usually hold a client's tier, best first, matched in any case.</summary>
    private static readonly string[] LikelyTierFields =
        ["tier", "clientTier", "customerTier", "accountTier", "tierLevel", "segment", "clientSegment", "customerSegment", "accountSegment", "accountType", "customerType", "plan"];

    /// <summary>createdBy.source for records Twenty's email and calendar sync added on its own.</summary>
    private static readonly HashSet<string> AutoSources = new(["EMAIL", "CALENDAR"], StringComparer.OrdinalIgnoreCase);

    public string Provider => Providers.Twenty;

    public async Task<ClientDirectory> ReadClientsAsync(ConnectorSession session, CancellationToken ct)
    {
        var settings = TwentySettings.FromJson(session.Credentials);
        var companies = await AllAsync(settings, "companies", ct);
        var people = await AllAsync(settings, "people", ct);
        if (string.IsNullOrWhiteSpace(settings.TierField))
        {
            var detected = DetectTierField(companies, people);
            if (detected != settings.DetectedTierField)
            {
                settings = settings with { DetectedTierField = detected };
                session.UpdateCredentials(settings.ToJson());
            }
        }

        var field = settings.EffectiveTierField;
        var clients = new List<CrmClient>();

        foreach (var company in companies)
        {
            clients.Add(new CrmClient(
                CrmRecordKind.Company,
                Str(company, "id")!,
                Str(company, "name") ?? "",
                Domain(company),
                [],
                null,
                Tier(company, field, settings.TierMap),
                Str(company, "accountOwnerId"),
                !settings.IncludeAutoCreated && AutoCreated(company)));
        }

        foreach (var person in people)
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
            clients.Add(new CrmClient(CrmRecordKind.Person, Str(person, "id")!, name, null, emails, Str(person, "companyId"), Tier(person, field, settings.TierMap), Str(person, "accountOwnerId"),
                !settings.IncludeAutoCreated && AutoCreated(person)));
        }

        var owners = (await AllAsync(settings, "workspaceMembers", ct))
            .Select(m => new CrmOwner(Str(m, "id")!, (Str(m, "userEmail") ?? "").ToLowerInvariant()))
            .Where(o => o.Email.Length > 0)
            .ToList();
        return new ClientDirectory(clients, owners);
    }

    private async Task<List<JsonElement>> AllAsync(TwentySettings settings, string objectName, CancellationToken ct) =>
        (await AllAsync(twenty, settings, objectName, ct)).Records;

    /// <summary>Every record of an object, page by page. Complete: false when the page cap cut the read short.</summary>
    public static async Task<(List<JsonElement> Records, bool Complete)> AllAsync(ITwentyClient twenty, TwentySettings settings, string objectName, CancellationToken ct,
        string? query = null, int maxPages = MaxPages)
    {
        var all = new List<JsonElement>();
        string? cursor = null;
        for (var i = 0; i < maxPages; i++)
        {
            var page = await twenty.ListAsync(settings, objectName, cursor, ct, query);
            all.AddRange(page.Records.Where(r => Str(r, "id") is not null));
            cursor = page.NextCursor;
            if (cursor is null)
            {
                return (all, true);
            }
        }

        return (all, false);
    }

    /// <summary>
    /// The likely tier field: a known name (companies first, then people), else any field with "tier" in its name.
    /// Only fields some record has a value in count. Null when the CRM has nothing like a tier.
    /// </summary>
    public static string? DetectTierField(IReadOnlyList<JsonElement> companies, IReadOnlyList<JsonElement> people)
    {
        foreach (var records in new[] { companies, people })
        {
            var names = records.Where(r => r.ValueKind == JsonValueKind.Object)
                .SelectMany(r => r.EnumerateObject().Where(p => Raw(p.Value) is not null).Select(p => p.Name))
                .Distinct(StringComparer.Ordinal).ToList();
            foreach (var likely in LikelyTierFields)
            {
                if (names.FirstOrDefault(n => string.Equals(n, likely, StringComparison.OrdinalIgnoreCase)) is { } hit)
                {
                    return hit;
                }
            }

            if (names.Where(n => n.Contains("tier", StringComparison.OrdinalIgnoreCase)).Order(StringComparer.Ordinal).FirstOrDefault() is { } partial)
            {
                return partial;
            }
        }

        return null;
    }

    /// <summary>The field's value: a text, a select (its value) or a multi-select (the first), mapped if a map is set.</summary>
    private static string? Tier(JsonElement record, string? field, IReadOnlyDictionary<string, string>? tierMap)
    {
        if (field is null || !record.TryGetProperty(field, out var v))
        {
            return null;
        }

        var raw = Raw(v);
        if (raw is null)
        {
            return null;
        }

        if (tierMap is { Count: > 0 } map)
        {
            var hit = map.FirstOrDefault(kv => string.Equals(kv.Key, raw, StringComparison.OrdinalIgnoreCase));
            return hit.Key is null ? null : hit.Value;
        }

        return raw;
    }

    private static string? Raw(JsonElement v)
    {
        var raw = v.ValueKind switch
        {
            JsonValueKind.String => v.GetString(),
            JsonValueKind.Number => v.GetRawText(),
            JsonValueKind.Array => v.EnumerateArray().Select(x => x.ValueKind == JsonValueKind.String ? x.GetString() : null).FirstOrDefault(x => !string.IsNullOrWhiteSpace(x)),
            _ => null,
        };
        return string.IsNullOrWhiteSpace(raw) ? null : raw;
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

    /// <summary>Twenty's email or calendar sync added the record, not a person, an import or the API.</summary>
    private static bool AutoCreated(JsonElement record) =>
        record.TryGetProperty("createdBy", out var by) && by.ValueKind == JsonValueKind.Object && Str(by, "source") is { } source && AutoSources.Contains(source);

    private static string? Str(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
}
