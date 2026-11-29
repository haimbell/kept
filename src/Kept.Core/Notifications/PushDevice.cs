using Kept.Core.Organisations;

namespace Kept.Core.Notifications;

/// <summary>
/// One browser or installed app that receives Web Push for a person: the push service's endpoint and the keys that
/// encrypt messages to it (RFC 8291). Removed when the push service answers 404 or 410 (the subscription is gone).
/// </summary>
public sealed class PushDevice : IOrgScoped
{
    public const int MaxEndpointLength = 2048;
    public const int MaxLabelLength = 80;

    public Guid Id { get; init; } = Guid.CreateVersion7();
    public Guid OrgId { get; init; }
    public Guid UserId { get; set; }

    /// <summary>The push service URL (fcm.googleapis.com, updates.push.services.mozilla.com, web.push.apple.com…). Unique per install.</summary>
    public required string Endpoint { get; init; }

    /// <summary>The browser's P-256 public key and auth secret, base64url as the browser gave them.</summary>
    public required string P256dh { get; set; }
    public required string Auth { get; set; }

    /// <summary>What the person sees in the device list ("Chrome on macOS"), from the browser.</summary>
    public required string Label { get; set; }

    public DateTimeOffset CreatedAt { get; init; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? LastSuccessAt { get; set; }
    public DateTimeOffset? LastFailureAt { get; set; }

    /// <summary>Failed deliveries since the last success.</summary>
    public int Failures { get; set; }
}
