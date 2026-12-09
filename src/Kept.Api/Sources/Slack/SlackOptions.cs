namespace Kept.Api.Sources.Slack;

/// <summary>The org's Slack app (Slack__ClientId, Slack__ClientSecret, Slack__SigningSecret, Slack__RedirectUri).</summary>
public sealed class SlackOptions
{
    public const string Section = "Slack";

    public string? ClientId { get; set; }
    public string? ClientSecret { get; set; }

    /// <summary>Verifies Events API requests (near-real-time sync nudges). Without it the events endpoint refuses everything and polling alone runs.</summary>
    public string? SigningSecret { get; set; }

    /// <summary>
    /// Optional: the Kept bot's token (xoxb-…, bot scopes chat:write and im:write only). With it, people who choose
    /// Slack get their check-ins and alerts as a DM from Kept. Kept still reads with each person's own token and never
    /// posts in channels or as a person.
    /// </summary>
    public string? BotToken { get; set; }

    /// <summary>The https address Slack and people reach Kept at (links and buttons in DMs); default: where the admin saved the app from.</summary>
    public string? PublicUrl { get; set; }

    /// <summary>Override when the public URL differs from what the app sees; default {scheme}://{host}/api/connections/slack/callback.</summary>
    public string? RedirectUri { get; set; }

    /// <summary>The longest Kept waits inside one sync for Slack's rate limit before it stops and resumes on the next pass.</summary>
    public int MaxWaitSeconds { get; set; } = 30;

    /// <summary>How far back the first sync looks for DMs and mentions; a DM with nothing newer is read only by the hourly sweep (or an event).</summary>
    public int LookbackDays { get; set; } = 7;

    public bool Enabled => !string.IsNullOrWhiteSpace(ClientId) && !string.IsNullOrWhiteSpace(ClientSecret);
}
