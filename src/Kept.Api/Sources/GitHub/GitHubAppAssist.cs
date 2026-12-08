using Kept.Api.Sources.ConnectorApps;
using Microsoft.Extensions.Options;

namespace Kept.Api.Sources.GitHub;

/// <summary>
/// The GitHub App card's set-up help: one button that posts Kept's manifest to GitHub (<see cref="AssistKind.ManifestPost"/>),
/// then picking repositories. Once the App exists, <c>url</c> picks more repositories of its owner (a private App
/// installs only on the account that owns it), and the values say where it is installed ("14 repos").
/// </summary>
public static class GitHubAppAssist
{
    public static readonly IReadOnlyList<Localized> Steps =
    [
        new("Create the GitHub app under the organisation whose repositories you track: GitHub opens with everything filled in. The app is private, so it installs only on the account that owns it.",
            "יוצרים את אפליקציית GitHub תחת הארגון שאת המאגרים שלו עוקבים: GitHub נפתח עם הכול ממולא מראש. האפליקציה פרטית, ולכן מותקנת רק על החשבון שבבעלותו."),
        new("Pick the repositories, or all of them, to install it on. Add more repositories any time.",
            "בוחרים את המאגרים, או את כולם, להתקנה. אפשר להוסיף מאגרים בכל זמן."),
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
