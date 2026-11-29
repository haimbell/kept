namespace Kept.Api.Sources;

/// <summary>
/// Where a connector's OAuth callback sends the browser back to. The web app passes <c>returnTo</c> to
/// <c>/api/connections/*/start</c>; it is kept in the signed state and used by the callback. Only the exact
/// paths below are honoured, so the callback can never become an open redirect; anything else is Connections.
/// </summary>
public static class OAuthReturn
{
    public const string Default = "/settings/connections";

    /// <summary>Settings → Connections, and the setup wizard's Connect step.</summary>
    public static readonly IReadOnlyList<string> Allowed = [Default, "/setup/connect"];

    /// <summary>The path itself when it is on the allow-list, else <see cref="Default"/>.</summary>
    public static string Resolve(string? returnTo) =>
        returnTo is not null && Allowed.Contains(returnTo, StringComparer.Ordinal) ? returnTo : Default;

    /// <summary>The redirect for a callback outcome: the allowed path plus the outcome's query ("connected=slack").</summary>
    public static string To(string? returnTo, string query) => $"{Resolve(returnTo)}?{query}";
}
