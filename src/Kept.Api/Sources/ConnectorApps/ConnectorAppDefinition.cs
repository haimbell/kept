using System.Text.RegularExpressions;
using Kept.Api.Sources.Confluence;
using Kept.Api.Sources.Google;
using Kept.Api.Sources.Slack;

namespace Kept.Api.Sources.ConnectorApps;

/// <summary>
/// One OAuth app an admin registers once so people can connect: which configuration section overrides it, where the
/// provider sends people back, the scopes to tick, and what a valid client id looks like.
/// </summary>
/// <param name="Section">Configuration section of the environment override (<c>Slack__ClientId</c> → "Slack").</param>
/// <param name="ConsoleUrl">Where the admin creates the app.</param>
/// <param name="ClientIdPattern">A loose shape check that catches a secret pasted into the id box.</param>
public sealed record ConnectorAppDefinition(
    string Key,
    string Section,
    string CallbackPath,
    string? EventsPath,
    string ConsoleUrl,
    IReadOnlyList<string> Scopes,
    Regex ClientIdPattern,
    string ClientIdHint)
{
    public bool HasSigningSecret => EventsPath is not null;

    public static readonly ConnectorAppDefinition Slack = new(
        "slack", SlackOptions.Section, SlackOAuthModule.CallbackPath, SlackEventsModule.Path, "https://api.slack.com/apps", SlackScopes.All,
        new Regex(@"^\d+\.\d+$", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1)), "A Slack client ID looks like 1234567890.1234567890.");

    public static readonly ConnectorAppDefinition Google = new(
        "google", GoogleOptions.Section, GoogleOAuthModule.CallbackPath, null, "https://console.cloud.google.com/apis/credentials",
        [GoogleScopes.OpenId, GoogleScopes.Email, GoogleScopes.CalendarEvents, GoogleScopes.GmailRead],
        new Regex(@"^[A-Za-z0-9\-_.]+\.apps\.googleusercontent\.com$", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1)),
        "A Google client ID ends with .apps.googleusercontent.com.");

    public static readonly ConnectorAppDefinition Atlassian = new(
        "atlassian", AtlassianOptions.Section, ConfluenceOAuthModule.CallbackPath, null, "https://developer.atlassian.com/console/myapps/",
        AtlassianScopes.All.Where(s => s != AtlassianScopes.Offline).ToList(),
        new Regex(@"^[A-Za-z0-9\-_]+$", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1)), "An Atlassian client ID is letters and digits.");

    public static readonly IReadOnlyList<ConnectorAppDefinition> All = [Google, Slack, Atlassian];

    public static ConnectorAppDefinition? Find(string? key) => All.FirstOrDefault(a => a.Key == key);
}
