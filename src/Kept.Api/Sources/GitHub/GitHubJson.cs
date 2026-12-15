using System.Globalization;
using System.Text.Json;

namespace Kept.Api.Sources.GitHub;

/// <summary>Reads GitHub's REST and webhook JSON (the same shapes in both) into Kept's records.</summary>
public static class GitHubJson
{
    public static string? Str(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    public static long? Long(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out var n) ? n : null;

    public static JsonElement? Obj(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Object ? v : null;

    public static IEnumerable<JsonElement> Arr(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Array ? v.EnumerateArray() : [];

    public static DateTimeOffset? Time(JsonElement e, string name) =>
        Str(e, name) is { } s && DateTimeOffset.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var t) ? t : null;

    public static GitHubUser? User(JsonElement? e)
    {
        if (e is not { ValueKind: JsonValueKind.Object } u || Str(u, "login") is not { Length: > 0 } login) return null;
        return new GitHubUser(Long(u, "id") ?? 0, login, Str(u, "name"), Str(u, "type") == "Bot" || login.EndsWith("[bot]", StringComparison.Ordinal));
    }

    /// <summary>"owner/repo" from a repository object, else from an issue's repository_url (search results).</summary>
    public static string? Repo(JsonElement issue, JsonElement? repository = null)
    {
        if (repository is { } r && Str(r, "full_name") is { Length: > 0 } full) return full.ToLowerInvariant();
        if (Str(issue, "repository_url") is { } url && url.Split('/') is { Length: >= 2 } parts) return $"{parts[^2]}/{parts[^1]}".ToLowerInvariant();
        return null;
    }

    /// <summary>An issue or a pull request object (REST, search, or a webhook's issue / pull_request).</summary>
    public static GitHubIssue? Issue(JsonElement e, JsonElement? repository = null, bool? pullRequest = null)
    {
        if (e.ValueKind != JsonValueKind.Object || Repo(e, repository) is not { } repo || Long(e, "number") is not { } number) return null;
        var isPr = pullRequest ?? (Obj(e, "pull_request") is not null || Str(e, "html_url")?.Contains("/pull/", StringComparison.Ordinal) == true);
        var merged = Time(e, "merged_at") ?? (Obj(e, "pull_request") is { } pr ? Time(pr, "merged_at") : null);
        return new GitHubIssue(
            repo,
            (int)number,
            Str(e, "title") ?? "",
            Str(e, "html_url") ?? $"https://github.com/{repo}/{(isPr ? "pull" : "issues")}/{number}",
            isPr,
            Str(e, "state") == "closed",
            merged,
            Time(e, "created_at") ?? DateTimeOffset.UnixEpoch,
            Time(e, "updated_at") ?? Time(e, "created_at") ?? DateTimeOffset.UnixEpoch,
            Time(e, "closed_at"),
            User(Obj(e, "user")),
            [.. Arr(e, "assignees").Select(a => User(a)).OfType<GitHubUser>()],
            [.. Arr(e, "requested_reviewers").Select(a => User(a)).OfType<GitHubUser>()],
            Str(e, "body"),
            User(Obj(e, "closed_by")),
            [.. Arr(e, "labels").Select(l => l.ValueKind == JsonValueKind.String ? l.GetString() : Str(l, "name")).OfType<string>()],
            Str(e, "state_reason"));
    }

    public static GitHubComment? Comment(JsonElement e)
    {
        if (e.ValueKind != JsonValueKind.Object || Long(e, "id") is not { } id) return null;
        return new GitHubComment(id, Str(e, "html_url") ?? "", User(Obj(e, "user")), Str(e, "body"), Time(e, "submitted_at") ?? Time(e, "created_at") ?? DateTimeOffset.UnixEpoch);
    }

    public static GitHubInstallationInfo? Installation(JsonElement e)
    {
        if (e.ValueKind != JsonValueKind.Object || Long(e, "id") is not { } id) return null;
        var account = Obj(e, "account");
        return new GitHubInstallationInfo(
            id,
            account is { } a ? Str(a, "login") ?? "" : "",
            account is { } b ? Str(b, "type") ?? "Organization" : "Organization",
            Str(e, "repository_selection") ?? "selected",
            Str(e, "suspended_at") is not null);
    }
}
