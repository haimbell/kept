namespace Kept.Api.Notifications;

/// <summary>Web Push (Push__Subject, Push__DebounceSeconds, …). Nothing to set for it to work: the VAPID keys are generated per install.</summary>
public sealed class PushOptions
{
    public const string Section = "Push";

    /// <summary>
    /// The VAPID contact push services may use about this install (RFC 8292 "sub"): "mailto:ops@example.com" or an
    /// https URL. Unset: the first admin's email.
    /// </summary>
    public string? Subject { get; set; }

    /// <summary>How often each org's notify job runs (it is also bounded by Sources__PollSeconds).</summary>
    public int TickSeconds { get; set; } = 15;

    /// <summary>A burst becomes one push: wait until nothing new arrived for this long…</summary>
    public int DebounceSeconds { get; set; } = 20;

    /// <summary>…but never hold a pending push longer than this while the person is working.</summary>
    public int MaxWaitSeconds { get; set; } = 120;

    /// <summary>Only things from this far back are pushed, so turning push on doesn't replay old work.</summary>
    public int LookbackHours { get; set; } = 24;
}
