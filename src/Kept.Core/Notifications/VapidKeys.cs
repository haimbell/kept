namespace Kept.Core.Notifications;

/// <summary>
/// The install's VAPID key pair (RFC 8292): generated once, the private key encrypted with Data Protection. Push
/// services tie every subscription to this public key, so replacing it silently orphans every device. Not org-scoped:
/// one per install.
/// </summary>
public sealed class VapidKeys
{
    public const int SingletonId = 1;

    public int Id { get; init; } = SingletonId;

    /// <summary>The uncompressed P-256 point, base64url: the browser's applicationServerKey.</summary>
    public required string PublicKey { get; init; }
    public required string PrivateKeyCiphertext { get; init; }
    public DateTimeOffset CreatedAt { get; init; } = DateTimeOffset.UtcNow;
}
