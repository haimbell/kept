using Kept.Api.Platform;
using Kept.Core.Integrations;
using Kept.Core.Intake;

namespace Kept.Api.Sources.Fireflies;

/// <summary>Fireflies: the GraphQL client, the signal connector and its Sources entry (an admin connects it for the org).</summary>
public sealed class FirefliesServicesModule : IServiceModule
{
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddHttpClient<IFirefliesClient, FirefliesHttpClient>(c => c.Timeout = TimeSpan.FromSeconds(30));
        services.AddScoped<ISignalConnector, FirefliesConnector>();
        services.AddSingleton(new SourceDescriptor(SignalProviders.Fireflies, "Fireflies", ConnectionScope.Org));
        services.AddSingleton(new ProviderInfo(SignalProviders.Fireflies, new("Fireflies", "Fireflies"), "speaker",
            new("Meeting action items, for each person to accept", "משימות מפגישות, שכל אחד מאשר"),
            [
                new("Each meeting's title, date, attendees and the action items in its summary", "הכותרת, התאריך והמשתתפים של כל פגישה, והמשימות שבסיכום שלה"),
                new("An item becomes a task for the teammate it names, waiting for their Accept", "משימה עוברת לחבר הצוות שהיא נוקבת בשמו, ומחכה שיאשר"),
            ],
            [
                new("Read or store transcripts or recordings", "קורא או שומר תמלולים או הקלטות"),
                new("Change anything in Fireflies", "משנה משהו ב-Fireflies"),
                new("Give tasks to clients or outside people", "נותן משימות ללקוחות או לאנשים מבחוץ"),
            ],
            [ProviderCatalog.ReadOnly], null));
    }
}
