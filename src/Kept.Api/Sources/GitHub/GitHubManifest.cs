using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Kept.Api.Sources.GitHub;

/// <summary>
/// The GitHub App manifest Kept hands GitHub (https://docs.github.com/en/apps/sharing-github-apps/registering-a-github-app-from-a-manifest):
/// a private App, read-only permissions, the events Kept turns into work, and Kept's own URLs, so the admin only
/// confirms the name on GitHub and picks repositories. Nothing to copy or paste.
/// </summary>
public static class GitHubManifest
{
    /// <summary>Read-only, and nothing more than the signals need. No contents (code), no members, no write.</summary>
    public static readonly IReadOnlyDictionary<string, string> Permissions = new Dictionary<string, string>
    {
        ["issues"] = "read",
        ["pull_requests"] = "read",
        ["metadata"] = "read",
    };

    /// <summary>installation and installation_repositories always reach an App; these are the ones it subscribes to.</summary>
    public static readonly IReadOnlyList<string> Events = ["issues", "issue_comment", "pull_request", "pull_request_review", "pull_request_review_comment"];

    /// <summary>GitHub caps App names at 34 characters, and they must be unique on GitHub (the admin can edit it there).</summary>
    public const int MaxName = 34;

    public static string Name(string orgName)
    {
        var org = string.Join(' ', (orgName ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        if (org.Length == 0) return "Kept";
        var room = MaxName - "Kept ()".Length;
        return $"Kept ({(org.Length <= room ? org : org[..room].TrimEnd())})";
    }

    /// <summary>
    /// The manifest JSON. Webhooks only when <paramref name="baseUrl"/> is reachable from the internet: GitHub refuses
    /// a localhost hook, and without one Kept polls.
    /// </summary>
    public static string Build(string orgName, string baseUrl)
    {
        var root = baseUrl.TrimEnd('/');
        var manifest = new JsonObject
        {
            ["name"] = Name(orgName),
            ["url"] = root,
            ["description"] = "Kept plans the issues, pull requests and review requests waiting on you into your day. Read-only.",
            ["redirect_url"] = root + GitHubAppModule.ManifestCallbackPath,
            ["callback_urls"] = new JsonArray(root + GitHubOAuthModule.CallbackPath),
            ["setup_url"] = root + GitHubAppModule.SetupPath,
            ["public"] = false,
            ["default_permissions"] = new JsonObject(Permissions.Select(p => KeyValuePair.Create(p.Key, (JsonNode?)p.Value))),
            ["request_oauth_on_install"] = false,
            ["setup_on_update"] = false,
        };
        if (IsPublic(root))
        {
            manifest["hook_attributes"] = new JsonObject { ["url"] = root + GitHubWebhookModule.Path, ["active"] = true };
            manifest["default_events"] = new JsonArray([.. Events.Select(e => (JsonNode?)e)]);
        }

        return manifest.ToJsonString(new JsonSerializerOptions { WriteIndented = false });
    }

    /// <summary>Where the form posts: the admin's own account, or a GitHub organisation they own.</summary>
    public static string NewAppUrl(string? org, string state) =>
        (string.IsNullOrWhiteSpace(org)
            ? "https://github.com/settings/apps/new"
            : $"https://github.com/organizations/{Uri.EscapeDataString(org.Trim())}/settings/apps/new")
        + "?state=" + Uri.EscapeDataString(state);

    /// <summary>A GitHub organisation login: letters, digits and single hyphens, up to 39.</summary>
    public static bool ValidOrg(string? org) =>
        string.IsNullOrEmpty(org) || (org.Length <= 39 && org.All(c => char.IsAsciiLetterOrDigit(c) || c == '-') && !org.StartsWith('-') && !org.EndsWith('-') && !org.Contains("--"));

    /// <summary>Whether GitHub can deliver webhooks here: https or http on a host that isn't loopback, private or .local.</summary>
    public static bool IsPublic(string baseUrl)
    {
        if (!Uri.TryCreate(baseUrl, UriKind.Absolute, out var uri) || uri.Scheme is not ("https" or "http")) return false;
        var host = uri.IdnHost;
        if (uri.IsLoopback || host.Equals("localhost", StringComparison.OrdinalIgnoreCase) || host.EndsWith(".local", StringComparison.OrdinalIgnoreCase)
            || host.EndsWith(".internal", StringComparison.OrdinalIgnoreCase) || !host.Contains('.'))
        {
            return false;
        }

        if (!IPAddress.TryParse(host, out var ip)) return true;
        var b = ip.MapToIPv4().GetAddressBytes();
        return ip.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork
            && !(b[0] == 10 || (b[0] == 172 && b[1] is >= 16 and <= 31) || (b[0] == 192 && b[1] == 168) || (b[0] == 169 && b[1] == 254) || b[0] == 127);
    }

    /// <summary>The page that posts the manifest to GitHub straight away (with a button for browsers without scripts).</summary>
    public static string AutoSubmitPage(string action, string manifest, string nonce) =>
        $$"""
        <!doctype html>
        <html lang="en">
        <head><meta charset="utf-8"><meta name="viewport" content="width=device-width, initial-scale=1"><title>Create the GitHub App</title>
        <style>body{font-family:system-ui,sans-serif;max-width:32rem;margin:4rem auto;padding:0 1rem;color:#1f2a44}button{font:inherit;padding:.6rem 1rem;border-radius:6px;border:1px solid #1f2a44;background:#1f2a44;color:#fff;cursor:pointer}</style>
        </head>
        <body>
        <p>Taking you to GitHub to create Kept's app. Confirm the name there, then pick the repositories.</p>
        <form id="manifest" method="post" action="{{WebUtility.HtmlEncode(action)}}">
        <input type="hidden" name="manifest" value="{{WebUtility.HtmlEncode(manifest)}}">
        <button type="submit">Continue to GitHub</button>
        </form>
        <script nonce="{{nonce}}">document.getElementById('manifest').submit();</script>
        </body>
        </html>
        """;
}
