using Kept.Api.Sources.ConnectorApps;
using Microsoft.Extensions.Options;

namespace Kept.Api.Sources.GitHub;

/// <summary>
/// The GitHub App card's set-up help: one button that posts Kept's manifest to GitHub (<see cref="AssistKind.ManifestPost"/>),
/// then picking repositories. Once the App exists, <c>url</c> installs it on another org or more repositories ("Add
/// another"), and the values say where it is installed ("2 orgs, 14 repos").
/// </summary>
public static class GitHubAppAssist
{
    public static readonly IReadOnlyList<Localized> Steps =
    [
        new("Create the GitHub app: GitHub opens with everything filled in. Confirm the name (and pick an organisation if it should own the app).",
            "יוצרים את אפליקציית GitHub: GitHub נפתח עם הכול ממולא מראש. מאשרים את השם (ובוחרים ארגון אם הוא צריך להיות הבעלים)."),
        new("Pick the repositories, or a whole organisation, to install it on. Add another org or more repositories any time.",
            "בוחרים את המאגרים, או ארגון שלם, להתקנה. אפשר להוסיף ארגון או מאגרים בכל זמן."),
        new("Each person then connects their own GitHub account under Your connections.",
            "אחר כך כל אחד מחבר את חשבון ה-GitHub שלו תחת החיבורים שלך."),
    ];

    public static readonly ConnectorAppAssistSource Source = new(ConnectorAppDefinition.GitHub.Key, Build);

    public static ConnectorAppAssist Build(HttpContext http)
    {
        var services = http.RequestServices;
        var o = services.GetRequiredService<IOptions<GitHubOptions>>().Value;
        var configured = services.GetRequiredService<ConnectorAppStore>().Get(ConnectorAppDefinition.GitHub.Key).Configured;
        var values = new List<AssistValue>();
        if (configured)
        {
            var coverage = services.GetRequiredService<GitHubInstallations>().Coverage();
            values.Add(new(new("App", "אפליקציה"), o.Slug ?? o.AppId ?? ""));
            values.Add(new(new("Installed on", "מותקנת על"), coverage.Summary));
        }

        var publicBase = GitHubOAuthModule.PublicBase(http, o);
        values.Add(GitHubManifest.IsPublic(publicBase)
            ? new(new("Webhook URL", "כתובת Webhook"), publicBase + GitHubWebhookModule.Path)
            : new(new("Webhooks", "Webhooks"), "Off: Kept isn't reachable from the internet, so it checks GitHub every few minutes"));
        return new ConnectorAppAssist(AssistKind.ManifestPost, configured ? o.InstallUrl : null, GitHubAppModule.StartPath, Steps, values);
    }
}
