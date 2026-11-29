using Kept.Api.Sources.ConnectorApps;
using Microsoft.Extensions.Options;

namespace Kept.Api.Sources.GitHub;

/// <summary>
/// The GitHub App card's set-up help: one button that posts Kept's manifest to GitHub (<c>manifestPost</c>), then
/// picking repositories. Once the App exists, <c>url</c> installs it on another org or more repositories, and the
/// values say where it is installed ("2 orgs, 14 repos").
/// </summary>
public sealed class GitHubAppAssist(GitHubInstallations installations, IOptions<GitHubOptions> options, ConnectorAppStore store) : IConnectorAppAssist
{
    public string Key => ConnectorAppDefinition.GitHub.Key;

    public static readonly IReadOnlyList<Localized> Steps =
    [
        new("Create the GitHub app: GitHub opens with everything filled in. Confirm the name (and pick an organisation if it should own the app).",
            "יוצרים את אפליקציית GitHub: GitHub נפתח עם הכול ממולא מראש. מאשרים את השם (ובוחרים ארגון אם הוא צריך להיות הבעלים)."),
        new("Pick the repositories, or a whole organisation, to install it on. Add another org or more repositories any time.",
            "בוחרים את המאגרים, או ארגון שלם, להתקנה. אפשר להוסיף ארגון או מאגרים בכל זמן."),
        new("Each person then connects their own GitHub account under Your connections.",
            "אחר כך כל אחד מחבר את חשבון ה-GitHub שלו תחת החיבורים שלך."),
    ];

    public async Task<ConnectorAppAssist> AssistAsync(HttpContext http, CancellationToken ct)
    {
        var o = options.Value;
        var app = await store.GetAsync(Key, ct);
        var values = new List<ConnectorAppAssistValue>();
        if (app.Configured)
        {
            values.Add(new("App", o.Slug ?? o.AppId ?? ""));
            values.Add(new("Installed on", (await installations.CoverageAsync(ct)).Summary));
        }

        var publicBase = GitHubOAuthModule.PublicBase(http, o);
        values.Add(GitHubManifest.IsPublic(publicBase)
            ? new("Webhook URL", publicBase + GitHubWebhookModule.Path)
            : new("Webhooks", "Off: Kept isn't reachable from the internet, so it checks GitHub every few minutes"));
        return new ConnectorAppAssist("manifestPost", app.Configured ? o.InstallUrl : null, GitHubAppModule.StartPath, Steps, values);
    }
}
