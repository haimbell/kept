using System.Text.Json;
using Kept.Api.Sources.Confluence;
using Kept.Api.Sources.Google;
using Kept.Api.Sources.Slack;
using Microsoft.Extensions.Options;

namespace Kept.Api.Sources.ConnectorApps;

/// <summary>How the admin registers an app with the provider, fastest first.</summary>
public enum AssistKind
{
    /// <summary>One link opens the provider with Kept's settings filled in (Slack's "create app from manifest").</summary>
    ManifestLink,

    /// <summary>A Kept endpoint (<see cref="ConnectorAppAssist.StartPath"/>) returns a form that posts a manifest to the provider (GitHub Apps).</summary>
    ManifestPost,

    /// <summary>Numbered steps with deep links, and the values to paste.</summary>
    Guided,
}

/// <summary>A value the admin pastes into the provider's console exactly as shown.</summary>
public sealed record AssistValue(Localized Label, string Value);

/// <summary>
/// The guided setup for an app: the big primary action (<see cref="Url"/> or <see cref="StartPath"/>), the numbered
/// steps (a step may carry a URL in its text; the web app links it), and the exact values to paste, computed from the
/// address this install is reached at (or the <c>*_REDIRECT_URI</c> override). Tokens never leave the install: each
/// install registers its own app.
/// </summary>
public sealed record ConnectorAppAssist(AssistKind Kind, string? Url, string? StartPath, IReadOnlyList<Localized> Steps, IReadOnlyList<AssistValue> Values);

/// <summary>
/// Builds the assist for one app key. Register one per app in an <c>IServiceModule</c>:
/// <c>services.AddSingleton(new ConnectorAppAssistSource("github", http =&gt; ...))</c>. The last registration for a key wins.
/// </summary>
public sealed record ConnectorAppAssistSource(string Key, Func<HttpContext, ConnectorAppAssist> Build)
{
    /// <summary>The assist for <paramref name="key"/>, or null when no source knows it.</summary>
    public static ConnectorAppAssist? For(string key, HttpContext http, IEnumerable<ConnectorAppAssistSource> sources) =>
        sources.LastOrDefault(s => s.Key == key)?.Build(http);
}

/// <summary>The built-in assists: Slack's manifest link, and the Google and Atlassian guided flows.</summary>
public static class ConnectorAppAssists
{
    public const string AppName = "Kept";

    public const string AppDescription = "Finds the work waiting on you and plans it into your day. Reads only; its bot just DMs you the check-ins and alerts you turn on.";

    /// <summary>The Slack user events that nudge a sync (Settings → Event Subscriptions → Subscribe to events on behalf of users).</summary>
    public static readonly IReadOnlyList<string> SlackUserEvents = ["message.im", "message.mpim", "message.channels", "message.groups"];

    public static readonly IReadOnlyList<ConnectorAppAssistSource> BuiltIn =
    [
        new(ConnectorAppDefinition.Slack.Key, Slack),
        new(ConnectorAppDefinition.Google.Key, Google),
        new(ConnectorAppDefinition.Atlassian.Key, Atlassian),
    ];

    /// <summary>The address this install is reached at, as the OAuth modules derive their redirect URIs.</summary>
    public static string BaseUrl(HttpContext http) => $"{http.Request.Scheme}://{http.Request.Host}{http.Request.PathBase}";

    private static readonly Localized AppNameLabel = new("App name", "שם האפליקציה");
    private static readonly Localized RedirectLabel = new("Redirect URL", "כתובת הפניה (Redirect URL)");

    // ---- Slack ----

    /// <summary>
    /// Slack's app manifest (https://api.slack.com/reference/manifests) for Kept: a user token with the exact read-only
    /// scopes Kept requests, and a bot with chat:write and im:write only, which DMs each person the check-ins and alerts
    /// they turned on (never in channels, never as the person; its Messages tab is read-only). Interactivity (the
    /// buttons) is filled in only when Kept is on a public https address, which Slack requires. The Events API block
    /// is left out on purpose: Slack verifies the request URL while it creates the app, and Kept can't answer until
    /// the signing secret (shown only after creation) is saved. A step adds it afterwards.
    /// </summary>
    public static string SlackManifest(string redirectUri, string? interactivityUrl = null) => JsonSerializer.Serialize(new
    {
        display_information = new { name = AppName, description = AppDescription, background_color = "#1f2a44" },
        features = new
        {
            app_home = new { home_tab_enabled = false, messages_tab_enabled = true, messages_tab_read_only_enabled = true },
            bot_user = new { display_name = AppName, always_online = false },
        },
        oauth_config = new
        {
            redirect_urls = new[] { redirectUri },
            // Reads only with each person's own user token; the bot only DMs.
            scopes = new { user = SlackScopes.All, bot = SlackBotScopes.All },
        },
        settings = interactivityUrl is null
            ? (object)new { org_deploy_enabled = false, socket_mode_enabled = false, token_rotation_enabled = false }
            : new { interactivity = new { is_enabled = true, request_url = interactivityUrl }, org_deploy_enabled = false, socket_mode_enabled = false, token_rotation_enabled = false },
    });

    /// <summary>Slack's "Create New App → From a manifest", with the manifest filled in.</summary>
    public static string SlackManifestLink(string redirectUri, string? interactivityUrl = null) =>
        "https://api.slack.com/apps?new_app=1&manifest_json=" + Uri.EscapeDataString(SlackManifest(redirectUri, interactivityUrl));

    public static ConnectorAppAssist Slack(HttpContext http)
    {
        var redirect = SlackOAuthModule.RedirectUri(http, http.RequestServices.GetRequiredService<IOptions<SlackOptions>>().Value);
        var events = BaseUrl(http) + SlackEventsModule.Path;
        var publicUrl = http.RequestServices.GetRequiredService<SlackDm>().PublicUrlFor(http);
        var interactivity = publicUrl + SlackInteractivityModule.Path;
        var reachable = PublicAddress.LooksPublic(publicUrl);
        return new ConnectorAppAssist(AssistKind.ManifestLink, SlackManifestLink(redirect, reachable ? interactivity : null), null,
            [
                new("Open Slack with Kept's settings filled in, pick your workspace, check the summary and click Create.",
                    "פתחו את Slack עם ההגדרות של Kept כבר ממולאות, בחרו את סביבת העבודה, בדקו את הסיכום ולחצו Create."),
                new("On Basic Information → App Credentials, copy the Client ID, Client Secret and Signing Secret into the form below and save.",
                    "בעמוד Basic Information → App Credentials, העתיקו את ה-Client ID, ה-Client Secret וה-Signing Secret לטופס למטה ושמרו."),
                new("Optional, for near-real-time updates once saved: Event Subscriptions → turn on, paste the events request URL, and under \"Subscribe to events on behalf of users\" add the user events below. Kept needs to be reachable over https.",
                    "אופציונלי, לעדכונים כמעט בזמן אמת אחרי השמירה: Event Subscriptions → הפעילו, הדביקו את כתובת האירועים, ותחת \"Subscribe to events on behalf of users\" הוסיפו את האירועים למטה. Kept צריך להיות נגיש ב-https."),
                new("Each person connects their own Slack from Kept, and Kept reads with their token only. A workspace that requires app approval approves Kept once.",
                    "כל אחד מחבר את ה-Slack שלו מ-Kept, ו-Kept קורא רק עם הטוקן שלו. סביבת עבודה שדורשת אישור אפליקציות מאשרת את Kept פעם אחת."),
                new("Optional, for check-ins and alerts in Slack: Install App → Install to Workspace, then copy the Bot User OAuth Token (xoxb-…) from OAuth & Permissions into the Bot token field below. The bot has chat:write and im:write only: it DMs each person just the check-ins and alerts they turned on, and never posts in channels or as anyone.",
                    "אופציונלי, לבדיקות והתראות ב-Slack: Install App → Install to Workspace, ואז העתיקו את ה-Bot User OAuth Token ‏(xoxb-…) מ-OAuth & Permissions לשדה טוקן הבוט למטה. לבוט יש רק chat:write ו-im:write: הוא שולח לכל אחד הודעה פרטית רק עם הבדיקות וההתראות שהפעיל, ולעולם לא כותב בערוצים או בשם מישהו."),
                reachable
                    ? new("For the answer buttons: Interactivity & Shortcuts → turn on, with the interactivity request URL below (the manifest already has it).",
                        "לכפתורי התשובה: Interactivity & Shortcuts → הפעילו, עם כתובת האינטראקטיביות למטה (היא כבר במניפסט).")
                    : new($"The answer buttons need Kept on a public https address, and this one ({publicUrl}) isn't. Until it is, Slack DMs carry a link to answer in Kept instead of buttons. Once it is, add the interactivity request URL under Interactivity & Shortcuts.",
                        $"כפתורי התשובה דורשים ש-Kept יהיה בכתובת https ציבורית, והכתובת הזו ({publicUrl}) לא כזו. עד אז, ההודעות ב-Slack יכילו קישור לענות ב-Kept במקום כפתורים. כשהיא תהיה, הוסיפו את כתובת האינטראקטיביות תחת Interactivity & Shortcuts."),
            ],
            [
                new(AppNameLabel, AppName),
                new(RedirectLabel, redirect),
                new(new("User token scopes", "הרשאות טוקן משתמש (User token scopes)"), string.Join(", ", SlackScopes.All)),
                new(new("Events request URL", "כתובת האירועים (Request URL)"), events),
                new(new("User events", "אירועי משתמש"), string.Join(", ", SlackUserEvents)),
                new(new("Bot token scopes", "הרשאות טוקן בוט (Bot token scopes)"), string.Join(", ", SlackBotScopes.All)),
                new(new("Interactivity request URL", "כתובת אינטראקטיביות (Request URL)"), interactivity),
            ]);
    }

    // ---- Google ----

    public const string GoogleProjectCreate = "https://console.cloud.google.com/projectcreate";
    public const string GoogleCalendarApi = "https://console.cloud.google.com/apis/library/calendar-json.googleapis.com";
    public const string GoogleGmailApi = "https://console.cloud.google.com/apis/library/gmail.googleapis.com";
    public const string GoogleConsentScreen = "https://console.cloud.google.com/apis/credentials/consent";
    public const string GoogleOAuthClient = "https://console.cloud.google.com/apis/credentials/oauthclient";

    public static ConnectorAppAssist Google(HttpContext http)
    {
        var redirect = GoogleOAuthModule.RedirectUri(http, http.RequestServices.GetRequiredService<IOptions<GoogleOptions>>().Value);
        return new ConnectorAppAssist(AssistKind.Guided, GoogleProjectCreate, null,
            [
                new($"Create a project for Kept (or pick one): {GoogleProjectCreate}",
                    $"צרו פרויקט בשביל Kept (או בחרו קיים): {GoogleProjectCreate}"),
                new($"Enable the Google Calendar API: {GoogleCalendarApi}",
                    $"הפעילו את Google Calendar API: {GoogleCalendarApi}"),
                new($"Enable the Gmail API: {GoogleGmailApi}",
                    $"הפעילו את Gmail API: {GoogleGmailApi}"),
                new($"Set up the OAuth consent screen with the app name below: {GoogleConsentScreen}, and add the scopes below. Then pick the user type.",
                    $"הגדירו את מסך ההסכמה של OAuth עם שם האפליקציה למטה: {GoogleConsentScreen}, והוסיפו את ההרשאות למטה. אחר כך בחרו את סוג המשתמשים."),
                new("Internal (Google Workspace only): only accounts in your Workspace can connect, Google reviews nothing, and grants last. A personal @gmail.com account can't connect to an Internal app.",
                    "Internal (רק ב-Google Workspace): רק חשבונות ב-Workspace שלכם יכולים להתחבר, Google לא בודקת דבר, וההרשאות נשארות. חשבון אישי ‎@gmail.com לא יכול להתחבר לאפליקציה Internal."),
                new("External, left in Testing: any Google account you add under Test users can connect, work or personal (up to 100). But Google ends a Testing app's grants every 7 days: Kept then shows \"Reconnect\" on that account, and the person signs in again. Publishing the app ends that limit, but Gmail's read-only scope then needs Google's verification.",
                    "External, במצב Testing: כל חשבון Google שתוסיפו תחת Test users יכול להתחבר, של עבודה או אישי (עד 100). אבל Google מסיימת את ההרשאות של אפליקציה ב-Testing כל 7 ימים: Kept מציג אז \"התחברות מחדש\" על החשבון, והאדם מתחבר שוב. פרסום האפליקציה מבטל את המגבלה, אבל אז הרשאת הקריאה של Gmail דורשת אימות של Google."),
                new($"Create OAuth client ID → Web application: {GoogleOAuthClient}. Under Authorized redirect URIs, paste the redirect URL below.",
                    $"Create OAuth client ID → Web application: {GoogleOAuthClient}. תחת Authorized redirect URIs, הדביקו את כתובת ההפניה למטה."),
                new("Copy the client ID and client secret Google shows into the form below and save.",
                    "העתיקו את ה-client ID וה-client secret ש-Google מציגה לטופס למטה ושמרו."),
            ],
            [
                new(AppNameLabel, AppName),
                new(new("Authorized redirect URI", "Authorized redirect URI"), redirect),
                new(new("Scopes", "הרשאות (Scopes)"), string.Join(" ", ConnectorAppDefinition.Google.Scopes)),
            ]);
    }

    // ---- Atlassian ----

    public const string AtlassianConsole = "https://developer.atlassian.com/console/myapps/";

    public static ConnectorAppAssist Atlassian(HttpContext http)
    {
        var redirect = ConfluenceOAuthModule.RedirectUri(http, http.RequestServices.GetRequiredService<IOptions<AtlassianOptions>>().Value);
        var confluence = ConnectorAppDefinition.Atlassian.Scopes.Where(s => s != AtlassianScopes.Me);
        return new ConnectorAppAssist(AssistKind.Guided, AtlassianConsole, null,
            [
                new($"Open the Atlassian developer console: {AtlassianConsole}. Create → OAuth 2.0 integration, named with the app name below.",
                    $"פתחו את קונסולת המפתחים של Atlassian: {AtlassianConsole}. Create → OAuth 2.0 integration, עם שם האפליקציה למטה."),
                new("Permissions: next to User identity API click Add, then Configure, and tick read:me.",
                    "Permissions: ליד User identity API לחצו Add ואז Configure, וסמנו read:me."),
                new("Next to Confluence API click Add, then Configure → Granular scopes, and tick exactly the Confluence scopes below. Nothing that writes.",
                    "ליד Confluence API לחצו Add ואז Configure → Granular scopes, וסמנו בדיוק את הרשאות Confluence למטה. שום דבר שכותב."),
                new("Authorization → OAuth 2.0 (3LO) → Configure: paste the callback URL below.",
                    "Authorization → OAuth 2.0 (3LO) → Configure: הדביקו את כתובת ה-callback למטה."),
                new("Distribution → Edit → Sharing, so people other than you can connect.",
                    "Distribution → Edit → Sharing, כדי שגם אחרים יוכלו להתחבר."),
                new("Settings: copy the Client ID and Secret into the form below and save.",
                    "Settings: העתיקו את ה-Client ID וה-Secret לטופס למטה ושמרו."),
            ],
            [
                new(AppNameLabel, AppName),
                new(new("Callback URL", "כתובת Callback"), redirect),
                new(new("User identity scope", "הרשאת זהות משתמש"), AtlassianScopes.Me),
                new(new("Confluence scopes", "הרשאות Confluence"), string.Join(" ", confluence)),
            ]);
    }
}
