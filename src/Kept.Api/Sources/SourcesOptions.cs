namespace Kept.Api.Sources;

/// <summary>Google OAuth client for per-user Calendar and Gmail (Google__ClientId, Google__ClientSecret, Google__RedirectUri).</summary>
public sealed class GoogleOptions
{
    public const string Section = "Google";

    public string? ClientId { get; set; }
    public string? ClientSecret { get; set; }

    /// <summary>Override when the public URL differs from what the app sees; default {scheme}://{host}/api/connections/google/callback.</summary>
    public string? RedirectUri { get; set; }

    public bool Enabled => !string.IsNullOrWhiteSpace(ClientId) && !string.IsNullOrWhiteSpace(ClientSecret);
}

/// <summary>The background sync runner (Sources__RunnerEnabled, Sources__SyncIntervalMinutes, …).</summary>
public sealed class SourcesOptions
{
    public const string Section = "Sources";

    /// <summary>Off in tests and on replicas that should only serve requests.</summary>
    public bool RunnerEnabled { get; set; } = true;

    /// <summary>How often the runner looks for due jobs.</summary>
    public int PollSeconds { get; set; } = 30;

    public int SyncIntervalMinutes { get; set; } = 5;

    /// <summary>
    /// How often the CRM's clients are re-read into Kept's local client→tier cache. Slower than mail: each pass reads
    /// every company and person, and client lists change slowly. "Sync now" runs it at once.
    /// </summary>
    public int CrmSyncIntervalMinutes { get; set; } = 30;

    /// <summary>How often each org's policy clocks (targets, escalation, misses) are checked.</summary>
    public int PolicyTickSeconds { get; set; } = 60;

    /// <summary>On first connect, how far back a mailbox is read for threads already waiting (they arrive with their real age).</summary>
    public int MailLookbackDays { get; set; } = 14;

    /// <summary>A lease longer than any sync; a crashed replica's job is picked up after it.</summary>
    public int LeaseMinutes { get; set; } = 10;
}

/// <summary>Connection.Provider values used by this slice.</summary>
public static class Providers
{
    public const string GoogleCalendar = "google-calendar";
    public const string Gmail = "gmail";
    public const string SharedGmail = "gmail-shared";
    public const string Twenty = "twenty";

    public static bool IsMailbox(string provider) => provider is Gmail or SharedGmail;
}
