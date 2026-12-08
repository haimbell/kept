using System.Security.Claims;
using Kept.Api.Platform;
using Kept.Core.Integrations;
using Kept.Core.Intake;
using Kept.Infrastructure.Identity;
using Kept.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Kept.Api.Sources.ConnectorApps;

namespace Kept.Api.Sources;

/// <summary>A text in every UI language. The web app picks the one for the person's language.</summary>
public sealed record Localized(string En, string He)
{
    /// <summary>The text in <paramref name="language"/>; English for any language without one.</summary>
    public string In(string? language) => language == "he" ? He : En;
}

/// <summary>One fact on the consent screen ("Access: Read-only").</summary>
public sealed record ProviderFact(Localized Label, Localized Value);

/// <summary>
/// How the web app connects a provider: <c>POST {Path}</c> with <c>Body</c> plus <c>consent: true</c>; the reply is
/// <c>{ url }</c>, the provider's sign-in page. The callback redirects to <c>/settings/connections?connected=…</c>.
/// </summary>
public sealed record ProviderConnect(string Path, IReadOnlyDictionary<string, string>? Body = null);

/// <summary>
/// What the Connections and Consent screens show for a provider: its name, icon, the one line under it, exactly what
/// Kept reads and never does, and how to connect it. Register one per provider in an <c>IServiceModule</c>:
/// <c>services.AddSingleton(new ProviderInfo(...))</c>. The last registration for a provider wins, so a connector's
/// own module can replace the defaults below.
/// </summary>
/// <param name="Icon">A web icon name: calendar, email, chat, docs, crm, webhook, inbox, code, ticket, link.</param>
/// <param name="App">The OAuth app the admin sets up for it (google, slack, atlassian); null when none is needed.</param>
/// <param name="Multiple">Several connections of it can exist side by side (shared inboxes; soon Slack workspaces, GitHub repos), so Connections offers "Add another".</param>
public sealed record ProviderInfo(
    string Provider,
    Localized Name,
    string Icon,
    Localized Summary,
    IReadOnlyList<Localized> Reads,
    IReadOnlyList<Localized> Never,
    IReadOnlyList<ProviderFact> Facts,
    ProviderConnect? Connect,
    string? App = null,
    bool Multiple = false);

/// <summary>An OAuth app an admin registers once so people can connect (Google Cloud client, Slack app, Atlassian app).</summary>
/// <param name="ConfigSections">Configuration sections whose ClientId means the app is set up (e.g. <c>Slack__ClientId</c>).</param>
public sealed record ConnectorApp(string Key, Localized Name, IReadOnlyList<string> ConfigSections, string Docs);

public sealed record ProviderDto(
    string Provider,
    Localized Name,
    string Icon,
    ConnectionScope Scope,
    bool NeedsConsent,
    Localized Summary,
    IReadOnlyList<Localized> Reads,
    IReadOnlyList<Localized> Never,
    IReadOnlyList<ProviderFact> Facts,
    ProviderConnect? Connect,
    string? App,
    bool? AppConfigured,
    bool Multiple);

/// <param name="Assist">The fastest way to register the app with the provider, with the values to paste; null when none is known.</param>
public sealed record ConnectorAppDto(string Key, Localized Name, bool Configured, string Docs, IReadOnlyList<string> Providers, ConnectorAppAssist? Assist = null);

/// <param name="Apps">For admins only: which OAuth apps are set up.</param>
public sealed record ProvidersDto(IReadOnlyList<ProviderDto> Providers, IReadOnlyList<ConnectorAppDto> Apps);

/// <summary>
/// <c>GET /api/sources/providers</c>: every source this install can connect (one per registered
/// <see cref="SourceDescriptor"/>), with the metadata the web app needs to draw it, so a new connector shows up on
/// Connections, Consent and Today without UI changes.
/// </summary>
public sealed class ProviderCatalogModule : IEndpointModule
{
    public void Map(IEndpointRouteBuilder app) =>
        app.MapGet("/api/sources/providers", async (ClaimsPrincipal p, UserManager<KeptUser> users, KeptDbContext db, IEnumerable<SourceDescriptor> descriptors,
            IEnumerable<ProviderInfo> infos, IEnumerable<ConnectorApp> apps, IConfiguration configuration, ConnectorAppStore store,
            IEnumerable<ConnectorAppAssistSource> assists, HttpContext http, CancellationToken ct) =>
        {
            var me = await Actor.LoadAsync(p, users, db);
            var byProvider = infos.GroupBy(i => i.Provider).ToDictionary(g => g.Key, g => g.Last());
            var appList = apps.GroupBy(a => a.Key).Select(g => g.Last()).ToList();

            // Built-in apps: the environment or the app the admin saved (Settings → Connections), read per request.
            var resolved = new Dictionary<string, bool>();
            foreach (var a in appList.Where(a => ConnectorAppDefinition.Find(a.Key) is not null))
            {
                resolved[a.Key] = (await store.GetAsync(a.Key, ct)).Configured;
            }

            bool Configured(ConnectorApp a) => resolved.TryGetValue(a.Key, out var ok)
                ? ok
                : a.ConfigSections.Any(s => !string.IsNullOrWhiteSpace(configuration[$"{s}:ClientId"]));

            var providers = descriptors.GroupBy(d => d.Provider).Select(g => g.First()).Select(d =>
            {
                var info = byProvider.GetValueOrDefault(d.Provider) ?? Generic(d);
                var appInfo = info.App is { } key ? appList.FirstOrDefault(a => a.Key == key) : null;
                return new ProviderDto(d.Provider, info.Name, info.Icon, d.Scope, d.NeedsConsent, info.Summary, info.Reads, info.Never, info.Facts,
                    info.Connect, info.App, appInfo is null ? null : Configured(appInfo), info.Multiple);
            }).ToList();

            var used = providers.Where(x => x.App != null).GroupBy(x => x.App!).ToDictionary(g => g.Key, g => g.Select(x => x.Provider).ToList());
            var appDtos = me.IsAdmin
                ? appList.Where(a => used.ContainsKey(a.Key)).Select(a => new ConnectorAppDto(a.Key, a.Name, Configured(a), a.Docs, used[a.Key], ConnectorAppAssistSource.For(a.Key, http, assists))).ToList()
                : [];
            return Results.Ok(new ProvidersDto(providers, appDtos));
        }).RequireAuthorization();

    /// <summary>A connector registered without its own <see cref="ProviderInfo"/>: its descriptor's name, a link icon, no claims.</summary>
    public static ProviderInfo Generic(SourceDescriptor d) =>
        new(d.Provider, new Localized(d.Name, d.Name), "link", new Localized("", ""), [], [], [ProviderCatalog.ReadOnly], null);
}

/// <summary>The built-in providers' metadata, plus defaults for Slack, Confluence and GitHub that their connectors may replace.</summary>
public sealed class ProviderCatalog : IServiceModule
{
    public static readonly ProviderFact ReadOnly = new(new("Access", "גישה"), new("Read-only", "קריאה בלבד"));

    private static readonly ProviderFact Stored = new(new("Kept stores", "Kept שומר"),
        new("The link back, the sender, the time and a line of up to 280 characters", "את הקישור למקור, השולח, השעה ושורה של עד 280 תווים"));

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        foreach (var app in Apps) services.AddSingleton(app);
        foreach (var info in Defaults) services.AddSingleton(info);
    }

    public static readonly ConnectorApp[] Apps =
    [
        new("google", new("Google Cloud OAuth client", "לקוח OAuth של Google Cloud"), ["Google"], "docs/connectors/google.md"),
        new("slack", new("Slack app", "אפליקציית Slack"), ["Slack"], "docs/connectors/slack.md"),
        new("atlassian", new("Atlassian app", "אפליקציית Atlassian"), ["Atlassian"], "docs/connectors/confluence.md"),
        new("github", new("GitHub App", "אפליקציית GitHub"), ["GitHub"], "docs/connectors/github.md"),
    ];

    public static readonly ProviderInfo[] Defaults =
    [
        new(Providers.GoogleCalendar, new("Google Calendar", "יומן Google"), "calendar",
            new("Busy time, leave, holidays", "זמן תפוס, חופשות וחגים"),
            [
                new("When your events start and end, and whether they're busy, out of office or all day", "מתי האירועים שלך מתחילים ונגמרים, והאם הם תפוסים, מחוץ למשרד או לכל היום"),
                new("Each event's title and whether others attend, to plan around meetings", "כותרת כל אירוע והאם משתתפים בו אחרים, כדי לתכנן סביב פגישות"),
            ],
            [
                new("Create, change or answer any event", "יוצר, משנה או עונה על אירוע"),
                new("Read descriptions or attachments", "קורא תיאורים או קבצים מצורפים"),
            ],
            [ReadOnly], new ProviderConnect("/api/connections/google/start", new Dictionary<string, string> { ["product"] = "calendar" }), "google", Multiple: true),
        new(Providers.Gmail, new("Gmail", "Gmail"), "email",
            new("Read-only · client threads only", "קריאה בלבד · רק שרשורים מלקוחות"),
            [
                new("Sender, subject and time of threads from clients", "שולח, נושא ושעה של שרשורים מלקוחות"),
                new("Whether you replied, and when", "האם ענית, ומתי"),
                new("The latest message of a client thread, only to check it needs a reply, and never stored", "ההודעה האחרונה בשרשור מלקוח, רק כדי לבדוק אם צריך לענות, ואף פעם לא נשמרת"),
                new("When you open a task that came from a thread, the start of its latest message, shown only to you and never stored", "כשפותחים משימה שהגיעה משרשור, תחילת ההודעה האחרונה בו, מוצגת רק לך ואף פעם לא נשמרת"),
            ],
            [
                new("Read personal or internal mail: threads without a client sender are skipped", "קורא דואר אישי או פנימי: שרשורים בלי שולח מלקוח מדולגים"),
                new("Store message bodies", "שומר את תוכן ההודעות"),
                new("Send, delete or change any email", "שולח, מוחק או משנה דואר כלשהו"),
            ],
            [ReadOnly, new(new("Who is a client", "מי לקוח"), new("Contacts and company domains in the CRM", "אנשי קשר ודומיינים של חברות ב-CRM"))],
            new ProviderConnect("/api/connections/google/start", new Dictionary<string, string> { ["product"] = "gmail" }), "google", Multiple: true),
        new(Providers.SharedGmail, new("Shared inbox", "תיבה משותפת"), "inbox",
            new("Team assignment by response policy", "שיוך לצוות לפי מדיניות תגובה"),
            [
                new("Sender, subject and time of threads, and whether the team replied", "שולח, נושא ושעה של שרשורים, והאם הצוות ענה"),
                new("When the person a thread is assigned to opens it, the start of its latest message, shown only to them and never stored", "כשמי ששרשור שויך אליו פותח אותו, תחילת ההודעה האחרונה בו, מוצגת רק לו ואף פעם לא נשמרת"),
            ],
            [new("Store message bodies", "שומר את תוכן ההודעות"), new("Send, delete or change any email", "שולח, מוחק או משנה דואר כלשהו")],
            [ReadOnly], new ProviderConnect("/api/connections/google/start", new Dictionary<string, string> { ["product"] = "sharedInbox" }), "google", Multiple: true),
        new(Providers.Twenty, new("Twenty CRM", "Twenty CRM"), "crm",
            new("Clients, account owners, tier field", "לקוחות, בעלי תיקים, שדה דרגה"),
            [
                new("Companies and people, their tier and account owner", "חברות ואנשים, הדרגה ובעל התיק שלהם"),
                new("A company's record when someone opens a task about it, never stored", "הרשומה של חברה כשמישהו פותח משימה עליה, ואף פעם לא נשמרת"),
            ],
            [new("Change your records in the CRM; it only adds a webhook, so changes reach Kept as they happen", "משנה את הרשומות שלכם ב-CRM; הוא רק מוסיף webhook, כדי ששינויים יגיעו ל-Kept ברגע שהם קורים")],
            [ReadOnly], null),
        new(SignalProviders.Webhook, new("Inbound webhooks", "Webhooks נכנסים"), "webhook",
            new("Signed with a shared secret", "חתומים בסוד משותף"),
            [new("What the sending system posts: a signup, a form", "מה שהמערכת השולחת מעבירה: הרשמה, טופס")],
            [], [], null),
        new(SignalProviders.Slack, new("Slack", "Slack"), "chat",
            new("Mentions, direct messages and threads waiting for you", "אזכורים, הודעות ישירות ושרשורים שמחכים לך"),
            [
                new("Messages that mention you, and direct messages to you", "הודעות שמזכירות אותך, והודעות ישירות אליך"),
                new("Whether a thread you're in still waits for your reply", "האם שרשור שאתה בו עדיין מחכה לתשובה שלך"),
                new("The channel, sender and time of each one", "הערוץ, השולח והשעה של כל אחת"),
                new("When you open a task that came from Slack, the message and how many replies it has, shown only to you and never stored", "כשפותחים משימה שהגיעה מ-Slack, ההודעה וכמה תשובות יש לה, מוצגות רק לך ואף פעם לא נשמרות"),
            ],
            [
                new("Read channels you're not in", "קורא ערוצים שאינך חבר בהם"),
                new("Store whole messages or files", "שומר הודעות שלמות או קבצים"),
                new("Post, react or change anything in Slack", "מפרסם, מגיב או משנה משהו ב-Slack"),
            ],
            [ReadOnly, Stored], new ProviderConnect("/api/connections/slack/start"), "slack"),
        new(SignalProviders.Confluence, new("Confluence", "Confluence"), "docs",
            new("Mentions, tasks and comments for you", "אזכורים, משימות ותגובות בשבילך"),
            [
                new("Pages and comments that mention you", "דפים ותגובות שמזכירים אותך"),
                new("Tasks assigned to you on pages, and their due dates", "משימות שהוקצו לך בדפים, ותאריכי היעד שלהן"),
                new("The page title, space, author and time", "כותרת הדף, המרחב, הכותב והשעה"),
                new("When you open a task from a Confluence task, its text, status and due date, shown only to you and never stored", "כשפותחים משימה שהגיעה ממשימת Confluence, הטקסט, הסטטוס ותאריך היעד שלה, מוצגים רק לך ואף פעם לא נשמרים"),
            ],
            [
                new("Read spaces or pages you can't see", "קורא מרחבים או דפים שאין לך גישה אליהם"),
                new("Store page bodies or attachments", "שומר תוכן דפים או קבצים מצורפים"),
                new("Edit, comment or change anything in Confluence", "עורך, מגיב או משנה משהו ב-Confluence"),
            ],
            [ReadOnly, Stored], new ProviderConnect("/api/connections/confluence/start"), "atlassian"),
        new(SignalProviders.GitHub, new("GitHub", "GitHub"), "github",
            new("Issues, PRs and review requests · read-only", "Issues, בקשות משיכה ובקשות סקירה · קריאה בלבד"),
            [
                new("Issues and pull requests assigned to you, in the repositories the GitHub App is installed on", "Issues ובקשות משיכה שהוקצו לך, במאגרים שאפליקציית GitHub מותקנת בהם"),
                new("Pull requests that ask for your review", "בקשות משיכה שמבקשות את הסקירה שלך"),
                new("Issues, pull requests and comments that @mention you", "Issues, בקשות משיכה ותגובות שמזכירות אותך ב-@"),
                new("Whether each one was closed, merged or reviewed, to suggest it's done", "האם כל אחד נסגר, מוזג או נסקר, כדי להציע שזה בוצע"),
                new("The repository, title, sender and time of each one", "המאגר, הכותרת, השולח והשעה של כל אחד"),
                new("When you open a task from GitHub, the issue or pull request's state, labels, assignees, reviews and the start of its description, shown only to you and never stored", "כשפותחים משימה מ-GitHub, הסטטוס, התוויות, המוקצים, הסקירות ותחילת התיאור של ה-Issue או בקשת המשיכה, מוצגים רק לך ואף פעם לא נשמרים"),
            ],
            [
                new("Read code, commits or repositories the app isn't installed on", "קורא קוד, קומיטים או מאגרים שהאפליקציה לא מותקנת בהם"),
                new("Store issue or pull request descriptions, comments or code", "שומר תיאורים של Issues או בקשות משיכה, תגובות או קוד"),
                new("Comment, review, close, merge or change anything on GitHub", "מגיב, סוקר, סוגר, ממזג או משנה משהו ב-GitHub"),
            ],
            [ReadOnly, Stored], new ProviderConnect("/api/connections/github/start"), "github"),
    ];
}
