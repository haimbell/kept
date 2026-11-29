using System.Security.Cryptography;
using Kept.Core.Integrations;
using Kept.Core.Organisations;
using Kept.Core.Security;
using Kept.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Kept.Api.Sources.ConnectorApps;

/// <summary>Where a credential's value came from: the server's environment/config (wins, read-only in the UI) or the admin's saved app.</summary>
public static class AppSource
{
    public const string Environment = "environment";
    public const string Database = "database";
}

/// <summary>One credential of an app: its value (server side only) and where it came from; null when unset.</summary>
public sealed record AppValue(string? Value, string? Source)
{
    public static readonly AppValue None = new(null, null);

    public bool IsSet => !string.IsNullOrWhiteSpace(Value);
}

/// <summary>An app's effective credentials for one org: per field, the environment value if set, else the saved one.</summary>
public sealed record ResolvedApp(string Key, AppValue ClientId, AppValue ClientSecret, AppValue SigningSecret, DateTimeOffset? UpdatedAt)
{
    /// <summary>GitHub only: the App id, slug and private key (PEM).</summary>
    public AppValue AppId { get; init; } = AppValue.None;

    public AppValue Slug { get; init; } = AppValue.None;
    public AppValue PrivateKey { get; init; } = AppValue.None;

    /// <summary>Slack only: the Kept bot's token (DMs check-ins and alerts) and the public address saved with the app.</summary>
    public AppValue BotToken { get; init; } = AppValue.None;

    public AppValue PublicUrl { get; init; } = AppValue.None;

    /// <summary>People can connect. A GitHub App also needs its id and key, to list where it is installed.</summary>
    public bool Configured => ClientId.IsSet && ClientSecret.IsSet && (Key != ConnectorAppDefinition.GitHub.Key || (AppId.IsSet && PrivateKey.IsSet));
}

/// <summary>
/// Resolves the Slack, Google, Atlassian and GitHub app credentials an org uses: each field from the environment/config
/// when it is set there (Slack__ClientId, Google__ClientSecret…), otherwise from the app the admin saved in
/// Settings → Connections (<see cref="ConnectorAppCredentials"/>, secrets decrypted here and nowhere else).
/// Scoped and cached per org for the scope (one request or one sync), so a saved app applies from the next request,
/// with no restart.
/// </summary>
public sealed class ConnectorAppStore(IConfiguration configuration, IServiceScopeFactory scopes, ICurrentOrg currentOrg, ISecretProtector secrets,
    ILogger<ConnectorAppStore> log)
{
    private readonly Dictionary<(Guid?, string), ResolvedApp> _cache = [];

    /// <summary>The configuration value for a field, or null when unset (compose passes empty strings for blank .env lines).</summary>
    public string? Environment(ConnectorAppDefinition app, string field) =>
        configuration[$"{app.Section}:{field}"] is { } v && !string.IsNullOrWhiteSpace(v) ? v.Trim() : null;

    /// <summary>The current org's app (environment only when no org is in scope).</summary>
    public ResolvedApp Get(string key)
    {
        var org = currentOrg.OrgId;
        if (_cache.TryGetValue((org, key), out var hit)) return hit;
        var row = org is { } id ? Load(id, key) : null;
        return _cache[(org, key)] = Resolve(key, row);
    }

    public async Task<ResolvedApp> GetAsync(string key, CancellationToken ct)
    {
        var org = currentOrg.OrgId;
        if (_cache.TryGetValue((org, key), out var hit)) return hit;
        var row = org is { } id ? await LoadAsync(id, key, ct) : null;
        return _cache[(org, key)] = Resolve(key, row);
    }

    /// <summary>After a save or delete in this scope.</summary>
    public void Forget() => _cache.Clear();

    /// <summary>
    /// The Slack signing secrets that may have signed an Events API request, which arrives without an org: the
    /// environment's when set (it wins for every org: <c>OrgId</c> null), otherwise each org's saved one, so a
    /// request verified with one org's secret only ever touches that org.
    /// </summary>
    public async Task<IReadOnlyList<(Guid? OrgId, string Secret)>> SlackSigningSecretsAsync(CancellationToken ct)
    {
        if (Environment(ConnectorAppDefinition.Slack, "SigningSecret") is { } env) return [(null, env)];
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<KeptDbContext>();
        var rows = await db.ConnectorApps.IgnoreQueryFilters([KeptDbContext.OrgFilter]).AsNoTracking()
            .Where(a => a.Key == ConnectorAppDefinition.Slack.Key && a.SigningSecretCiphertext != null)
            .Select(a => new { a.OrgId, a.SigningSecretCiphertext }).ToListAsync(ct);
        return rows.Select(r => (OrgId: (Guid?)r.OrgId, Secret: Decrypt(r.SigningSecretCiphertext)))
            .Where(r => r.Secret is not null).Select(r => (r.OrgId, r.Secret!)).ToList();
    }

    /// <summary>
    /// The GitHub webhook secrets that may have signed a delivery, which arrives without an org: the environment's when
    /// set (any org: <c>OrgId</c> null), otherwise each org's saved App, narrowed to the App the delivery names
    /// (<c>X-GitHub-Hook-Installation-Target-ID</c>) when it names one.
    /// </summary>
    public async Task<IReadOnlyList<(Guid? OrgId, string Secret)>> GitHubWebhookSecretsAsync(string? appId, CancellationToken ct)
    {
        var def = ConnectorAppDefinition.GitHub;
        if (Environment(def, def.SigningSecretField) is { } env) return [(null, env)];
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<KeptDbContext>();
        var query = db.ConnectorApps.IgnoreQueryFilters([KeptDbContext.OrgFilter]).AsNoTracking()
            .Where(a => a.Key == def.Key && a.SigningSecretCiphertext != null);
        if (!string.IsNullOrWhiteSpace(appId)) query = query.Where(a => a.AppId == appId);
        var rows = await query.Select(a => new { a.OrgId, a.SigningSecretCiphertext }).ToListAsync(ct);
        return rows.Select(r => (OrgId: (Guid?)r.OrgId, Secret: Decrypt(r.SigningSecretCiphertext)))
            .Where(r => r.Secret is not null).Select(r => (r.OrgId, r.Secret!)).ToList();
    }

    /// <summary>The orgs with a GitHub App saved here (the environment's App, when set, serves every org).</summary>
    public async Task<IReadOnlyList<Guid>> GitHubOrgsAsync(CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<KeptDbContext>();
        if (Environment(ConnectorAppDefinition.GitHub, "AppId") is not null)
        {
            return await db.Organisations.AsNoTracking().Select(o => o.Id).ToListAsync(ct);
        }

        return await db.ConnectorApps.IgnoreQueryFilters([KeptDbContext.OrgFilter]).AsNoTracking()
            .Where(a => a.Key == ConnectorAppDefinition.GitHub.Key && a.AppId != null).Select(a => a.OrgId).ToListAsync(ct);
    }

    private ResolvedApp Resolve(string key, ConnectorAppCredentials? row)
    {
        var app = ConnectorAppDefinition.Find(key);
        if (app is null) return new ResolvedApp(key, AppValue.None, AppValue.None, AppValue.None, null);

        AppValue Field(string field, string? stored) =>
            Environment(app, field) is { } env ? new AppValue(env, AppSource.Environment)
            : !string.IsNullOrWhiteSpace(stored) ? new AppValue(stored, AppSource.Database)
            : AppValue.None;

        var resolved = new ResolvedApp(key,
            Field("ClientId", row?.ClientId),
            Field("ClientSecret", Decrypt(row?.ClientSecretCiphertext)),
            app.HasSigningSecret ? Field(app.SigningSecretField, Decrypt(row?.SigningSecretCiphertext)) : AppValue.None,
            row?.UpdatedAt);
        if (key == ConnectorAppDefinition.Slack.Key)
        {
            return resolved with { BotToken = Field("BotToken", Decrypt(row?.BotTokenCiphertext)), PublicUrl = Field("PublicUrl", row?.PublicUrl) };
        }

        return key != ConnectorAppDefinition.GitHub.Key ? resolved : resolved with
        {
            AppId = Field("AppId", row?.AppId),
            Slug = Field("Slug", row?.Slug),
            PrivateKey = Field("PrivateKey", Decrypt(row?.PrivateKeyCiphertext)),
        };
    }

    private string? Decrypt(string? cipher)
    {
        if (cipher is null) return null;
        try
        {
            return secrets.Unprotect(cipher);
        }
        catch (CryptographicException e)
        {
            // Data Protection keys lost or replaced: the admin saves the secret again.
            log.LogWarning(e, "A saved connector app secret can't be decrypted; it counts as unset.");
            return null;
        }
    }

    // A fresh context: the sync path may run while the caller's context is busy.
    private ConnectorAppCredentials? Load(Guid org, string key)
    {
        using var scope = scopes.CreateScope();
        return scope.ServiceProvider.GetRequiredService<KeptDbContext>().ConnectorApps.IgnoreQueryFilters([KeptDbContext.OrgFilter]).AsNoTracking()
            .FirstOrDefault(a => a.OrgId == org && a.Key == key);
    }

    private async Task<ConnectorAppCredentials?> LoadAsync(Guid org, string key, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<KeptDbContext>().ConnectorApps.IgnoreQueryFilters([KeptDbContext.OrgFilter]).AsNoTracking()
            .FirstOrDefaultAsync(a => a.OrgId == org && a.Key == key, ct);
    }
}
