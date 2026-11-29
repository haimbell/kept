namespace Kept.Api.Sample;

/// <summary>A sample client company in the sample CRM, with the people who write from it.</summary>
public sealed record SampleCompany(string Id, string Name, string Domain, string Tier, IReadOnlyList<SampleContact> Contacts, bool OwnedByColleague = false);

public sealed record SampleContact(string Id, string Name, string Email);

/// <summary>A sample colleague: writes on Slack, opens pull requests, sits in meetings. Never a Kept user.</summary>
public sealed record SampleColleague(string Name, string Handle, string Email);

/// <summary>
/// The fictional world sample sources draw from: client companies with tiers, their contacts, colleagues, Slack
/// channels and GitHub repositories. Every domain is under <c>.example</c> and every link under
/// <see cref="LinkHost"/>, so nothing here can reach a real person or a real site.
/// </summary>
public static class SampleCast
{
    /// <summary>Every sample link points here: well-formed, clearly sample, and never resolvable (.invalid).</summary>
    public const string LinkHost = "sample.kept.invalid";

    public static string Link(string path) => $"https://{LinkHost}/{path.TrimStart('/')}";

    /// <summary>Colleagues' addresses: not a client domain, so meetings with them are internal.</summary>
    public const string TeamDomain = "team.sample.example";

    public static readonly SampleCompany[] Companies =
    [
        new("co-brightpath", "Brightpath Logistics", "brightpath.example", "Key",
            [new("pe-adele", "Adèle Martin", "adele@brightpath.example"), new("pe-omar", "Omar Haddad", "omar@brightpath.example")]),
        new("co-northwind", "Northwind Health", "northwind-health.example", "Key",
            [new("pe-ruth", "Ruth Cohen", "ruth.cohen@northwind-health.example"), new("pe-james", "James Okafor", "james@northwind-health.example")]),
        new("co-orchid", "Orchid Bank", "orchidbank.example", "Key",
            [new("pe-mei", "Mei Tanaka", "mei.tanaka@orchidbank.example")]),
        new("co-lumen", "Lumen Retail", "lumenretail.example", "Standard",
            [new("pe-sofia", "Sofia Rossi", "sofia@lumenretail.example"), new("pe-daniel", "Daniel Weiss", "daniel@lumenretail.example")]),
        new("co-cedar", "Cedar & Stone Architects", "cedarstone.example", "Standard",
            [new("pe-yael", "Yael Ben-David", "yael@cedarstone.example")]),
        new("co-pixelmint", "Pixelmint Studio", "pixelmint.example", "Standard",
            [new("pe-lucas", "Lucas Moreau", "lucas@pixelmint.example")]),
        new("co-tamar", "Tamar Analytics", "tamar-analytics.example", "Standard",
            [new("pe-avi", "Avi Mizrahi", "avi@tamar-analytics.example")], OwnedByColleague: true),
        new("co-harbor", "Harbor Co-op", "harborcoop.example", "Other",
            [new("pe-grace", "Grace Lin", "grace@harborcoop.example")], OwnedByColleague: true),
    ];

    public static readonly SampleColleague[] Colleagues =
    [
        new("Noa Shapiro", "noa", $"noa@{TeamDomain}"),
        new("Ido Levi", "ido", $"ido@{TeamDomain}"),
        new("Priya Raman", "priya", $"priya@{TeamDomain}"),
        new("Tom Becker", "tom", $"tom@{TeamDomain}"),
        new("Lior Katz", "lior", $"lior@{TeamDomain}"),
    ];

    /// <summary>The sample CRM's account owner for companies a colleague owns (not a Kept user, so it matches nobody).</summary>
    public static readonly SampleColleague AccountOwnerColleague = Colleagues[0];

    public static readonly string[] Channels = ["#sales", "#support", "#product", "#eng"];

    public static readonly string[] Repos = ["kept-sample/web", "kept-sample/api", "kept-sample/mobile"];

    /// <summary>What clients write about. {company} is the client's name.</summary>
    public static readonly (string Subject, string Snippet, int Minutes)[] ClientThreads =
    [
        ("Q3 shipment forecast: can you confirm by Thursday?", "Could you confirm the Q3 forecast numbers before our board call?", 20),
        ("Invoice #4471 looks off", "The invoice has the old rate on lines 3 and 4. Can you take a look?", 15),
        ("Renewal terms for next year", "Before we sign, can we go over the renewal terms and the new seat count?", 30),
        ("Access for two new team members", "We have two new people starting Monday; can you set up their access?", 10),
        ("Follow-up from yesterday's call", "Thanks for the call. Sending over the questions we didn't get to.", 20),
        ("Urgent: export failing since this morning", "Our nightly export failed twice since this morning. Can someone look today?", 30),
        ("Proposal draft for the pilot", "Attached is our draft for the pilot. Would love your comments by Friday.", 45),
        ("Quick question about the API limits", "Are the API limits per workspace or per user? Our team keeps hitting them.", 10),
        ("Meeting notes and next steps", "Here are the notes from today. Can you confirm the owners for each next step?", 15),
        ("Security questionnaire", "Our security team sent the yearly questionnaire. Can you fill in section B?", 45),
        ("Change to the delivery address", "We're moving offices at the end of the month. Here is the new address.", 10),
        ("Pricing for the extra region", "We're expanding to a second region. What would pricing look like?", 20),
    ];

    /// <summary>Slack DMs and mentions from colleagues. {client} is a client's name.</summary>
    public static readonly (string Text, bool Mention)[] SlackMessages =
    [
        ("Can you look at the {client} renewal deck before 3? Just the pricing slide.", false),
        ("Do you have 10 minutes today to go over the {client} escalation?", false),
        ("Who owns the {client} onboarding call next week? I can't find it on the calendar.", false),
        ("Quick one: is the {client} contract signed or still with legal?", false),
        ("@you can you confirm the numbers for {client} in the weekly report?", true),
        ("@you {client} asked about the API limits again, do we have a doc for that?", true),
        ("@you could you review the support macro for {client} before we ship it?", true),
        ("@you heads up, {client} is on the 4pm call, can you join for the first 15 minutes?", true),
    ];

    public static readonly string[] PullRequests =
    [
        "Fix timezone handling in the weekly report",
        "Add retry to the nightly export job",
        "Paginate the clients list",
        "Show the renewal date on the account page",
        "Speed up the search index rebuild",
        "Handle empty CRM tiers gracefully",
        "Move invoice PDFs to background rendering",
    ];

    public static readonly string[] Issues =
    [
        "Export fails for workspaces with more than 10k rows",
        "Wrong currency symbol on Orchid invoices",
        "Login link expires too quickly on mobile",
        "Calendar sync misses all-day events",
        "Add a CSV download to the usage page",
        "Slow dashboard for accounts with many users",
    ];

    /// <summary>Internal meetings: title and minutes.</summary>
    public static readonly (string Title, int Minutes)[] InternalMeetings =
    [
        ("Product sync", 30),
        ("Pipeline review", 45),
        ("Design review: account page", 30),
        ("Support triage", 30),
        ("Planning for next sprint", 60),
        ("Hiring debrief", 30),
    ];

    public static readonly (string Title, int Minutes)[] ClientMeetings =
    [
        ("Quarterly business review · {client}", 60),
        ("Onboarding check-in · {client}", 30),
        ("Renewal call · {client}", 45),
        ("Pilot kickoff · {client}", 45),
    ];
}
