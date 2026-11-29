namespace Kept.Api.Sources.Slack;

/// <summary>The org's Slack app (Slack__ClientId, Slack__ClientSecret, Slack__SigningSecret, Slack__RedirectUri).</summary>
public sealed class SlackOptions
{
    public const string Section = "Slack";

    public string? ClientId { get; set; }
    public string? ClientSecret { get; set; }

    /// <summary>Verifies Events API requests (near-real-time sync nudges). Without it the events endpoint refuses everything and polling alone runs.</summary>
    public string? SigningSecret { get; set; }

    /// <summary>Override when the public URL differs from what the app sees; default {scheme}://{host}/api/connections/slack/callback.</summary>
    public string? RedirectUri { get; set; }

    /// <summary>The longest Kept waits inside one sync for Slack's rate limit before it stops and resumes on the next pass.</summary>
    public int MaxWaitSeconds { get; set; } = 30;

    /// <summary>How far back the first sync looks for DMs and mentions.</summary>
    public int LookbackDays { get; set; } = 7;

    public bool Enabled => !string.IsNullOrWhiteSpace(ClientId) && !string.IsNullOrWhiteSpace(ClientSecret);
}
