using Kept.Core.Integrations;
using Kept.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Kept.Api.Sources.GitHub;

/// <summary>Where the App is installed, in Kept's words: "2 orgs, 14 repos".</summary>
public sealed record GitHubCoverage(int Accounts, int Repositories, bool AllRepositories, IReadOnlyList<GitHubInstallationView> Installations)
{
    public string Summary =>
        Accounts == 0 ? "Not installed yet"
        : $"{Accounts} {(Accounts == 1 ? "org" : "orgs")}, {(AllRepositories ? "all repos" : $"{Repositories} {(Repositories == 1 ? "repo" : "repos")}")}";

    public string SummaryHe =>
        Accounts == 0 ? "עדיין לא הותקנה"
        : $"{(Accounts == 1 ? "ארגון אחד" : $"{Accounts} ארגונים")}, {(AllRepositories ? "כל המאגרים" : Repositories == 1 ? "מאגר אחד" : $"{Repositories} מאגרים")}";
}

public sealed record GitHubInstallationView(long Id, string Account, string AccountType, string RepositorySelection, int Repositories, bool Suspended, DateTimeOffset UpdatedAt);

/// <summary>
/// Keeps <see cref="GitHubInstallation"/> rows for the current org: from the installation and
/// installation_repositories webhooks, and from listing the App's installations with its JWT (after the admin
/// installs, or on demand), which works without a public URL.
/// </summary>
public sealed class GitHubInstallations(KeptDbContext db, IGitHubClient github, TimeProvider clock)
{
    public async Task UpsertAsync(GitHubInstallationInfo info, IReadOnlyList<string>? repositories, CancellationToken ct)
    {
        var row = await db.GitHubInstallations.FirstOrDefaultAsync(i => i.InstallationId == info.Id, ct);
        if (row is null)
        {
            // An id belongs to one App, so to one org: a row another org holds is never touched.
            if (await db.GitHubInstallations.IgnoreQueryFilters([KeptDbContext.OrgFilter]).AnyAsync(i => i.InstallationId == info.Id, ct)) return;
            row = new GitHubInstallation { InstallationId = info.Id, AccountLogin = info.AccountLogin };
            db.GitHubInstallations.Add(row);
        }

        row.AccountLogin = Clip(info.AccountLogin, 100);
        row.AccountType = Clip(info.AccountType, 20);
        row.RepositorySelection = info.RepositorySelection == "all" ? "all" : "selected";
        row.Suspended = info.Suspended;
        if (repositories is not null) row.Repositories = Normalize(repositories);
        row.UpdatedAt = clock.GetUtcNow();
        await db.SaveChangesAsync(ct);
    }

    public async Task RemoveAsync(long installationId, CancellationToken ct) =>
        await db.GitHubInstallations.Where(i => i.InstallationId == installationId).ExecuteDeleteAsync(ct);

    public async Task SuspendAsync(long installationId, bool suspended, CancellationToken ct) =>
        await db.GitHubInstallations.Where(i => i.InstallationId == installationId)
            .ExecuteUpdateAsync(s => s.SetProperty(i => i.Suspended, suspended).SetProperty(i => i.UpdatedAt, clock.GetUtcNow()), ct);

    /// <summary>installation_repositories: repositories added or removed, and the selection now.</summary>
    public async Task RepositoriesChangedAsync(GitHubInstallationInfo info, IReadOnlyList<string> added, IReadOnlyList<string> removed, CancellationToken ct)
    {
        var row = await db.GitHubInstallations.FirstOrDefaultAsync(i => i.InstallationId == info.Id, ct);
        if (row is null)
        {
            await UpsertAsync(info, added, ct);
            return;
        }

        var gone = removed.Select(r => r.ToLowerInvariant()).ToHashSet(StringComparer.Ordinal);
        row.Repositories = Normalize(row.Repositories.Where(r => !gone.Contains(r)).Concat(added));
        row.RepositorySelection = info.RepositorySelection == "all" ? "all" : "selected";
        row.UpdatedAt = clock.GetUtcNow();
        await db.SaveChangesAsync(ct);
    }

    /// <summary>Lists every installation of the App with its JWT and replaces the org's rows with what GitHub says.</summary>
    public async Task<GitHubCoverage> RefreshAsync(GitHubOptions app, CancellationToken ct)
    {
        if (!app.CanSignJwt) throw new GitHubAuthException("The GitHub App has no id or private key yet.");
        var jwt = GitHubAppJwt.Create(app.AppId!, app.PrivateKey!, clock.GetUtcNow());
        var installations = await github.InstallationsAsync(jwt, ct);
        foreach (var info in installations)
        {
            var repos = info.Suspended ? null : await github.InstallationRepositoriesAsync(jwt, info.Id, ct);
            await UpsertAsync(info, repos, ct);
        }

        var keep = installations.Select(i => i.Id).ToList();
        await db.GitHubInstallations.Where(i => !keep.Contains(i.InstallationId)).ExecuteDeleteAsync(ct);
        return await CoverageAsync(ct);
    }

    /// <summary>One installation (after GitHub's setup redirect names it): stored if it is this App's.</summary>
    public async Task<bool> RefreshOneAsync(GitHubOptions app, long installationId, CancellationToken ct)
    {
        if (!app.CanSignJwt) return false;
        var jwt = GitHubAppJwt.Create(app.AppId!, app.PrivateKey!, clock.GetUtcNow());
        if (await github.InstallationAsync(jwt, installationId, ct) is not { } info) return false;
        await UpsertAsync(info, info.Suspended ? null : await github.InstallationRepositoriesAsync(jwt, info.Id, ct), ct);
        return true;
    }

    public async Task<GitHubCoverage> CoverageAsync(CancellationToken ct) =>
        Coverage(await db.GitHubInstallations.AsNoTracking().OrderBy(i => i.AccountLogin).ToListAsync(ct));

    /// <summary>For the catalog's assist, which is built synchronously.</summary>
    public GitHubCoverage Coverage() => Coverage([.. db.GitHubInstallations.AsNoTracking().OrderBy(i => i.AccountLogin)]);

    private static GitHubCoverage Coverage(List<GitHubInstallation> rows)
    {
        var active = rows.Where(r => !r.Suspended).ToList();
        return new GitHubCoverage(
            active.Select(r => r.AccountLogin.ToLowerInvariant()).Distinct().Count(),
            active.SelectMany(r => r.Repositories).Distinct().Count(),
            active.Any(r => r.RepositorySelection == "all"),
            [.. rows.Select(r => new GitHubInstallationView(r.InstallationId, r.AccountLogin, r.AccountType, r.RepositorySelection, r.Repositories.Count, r.Suspended, r.UpdatedAt))]);
    }

    private static List<string> Normalize(IEnumerable<string> repos) =>
        [.. repos.Select(r => r.Trim().ToLowerInvariant()).Where(r => r.Length is > 2 and <= 200 && r.Contains('/')).Distinct().Order(StringComparer.Ordinal).Take(GitHubInstallation.MaxRepositories)];

    private static string Clip(string s, int max) => s.Length <= max ? s : s[..max];
}
