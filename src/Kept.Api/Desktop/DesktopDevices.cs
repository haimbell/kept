using System.Security.Cryptography;
using System.Text;
using Kept.Core.Notifications;

namespace Kept.Api.Desktop;

/// <summary>
/// The Kept desktop app (desktop/ in the repo) as a push device. Web Push doesn't work inside the app's web view
/// (WKWebView on macOS, WebView2 on Windows), so the app is its own push service: it is a <see cref="PushDevice"/> row
/// like any browser, which keeps the notify job, the settings page and "who can be reached" unchanged, but its endpoint
/// is a placeholder that is never called. The app collects what was sent from <c>GET /api/desktop/inbox</c> with its
/// device token every few seconds, as a browser's push service holds a message until the browser comes online.
/// <list type="bullet">
/// <item>Endpoint: <c>https://desktop.kept.invalid/{random}</c>. <c>.invalid</c> never resolves (RFC 2606).</item>
/// <item>P256dh: <c>kept-desktop:{unix seconds}</c>, <see cref="Marker"/> and when the app last collected (no extra column).
/// Auth: the SHA-256 of the device token (hex); the token itself is only in the app.</item>
/// </list>
/// Sending to it delivers when the app collected in the last <see cref="Stale"/> (it is running and will show it), and
/// fails otherwise, so the notify job counts failures as for a browser whose push service refuses: a few sends during
/// working hours while the app is closed or the computer asleep make it "not arriving" (Team, the push blocker), and
/// the app's next collection makes it reachable again. What failed is still collected when the app comes back.
/// </summary>
public static class DesktopDevices
{
    public const string EndpointPrefix = "https://desktop.kept.invalid/";
    public const string Marker = "kept-desktop";

    /// <summary>The app collects every 15 seconds; this long without means it isn't running (or the computer sleeps).</summary>
    public static readonly TimeSpan Stale = TimeSpan.FromMinutes(10);

    /// <summary>Last-collected is written at most this often, not on every collection.</summary>
    private static readonly TimeSpan SeenEvery = TimeSpan.FromMinutes(1);

    public static bool Is(PushDevice device) =>
        device.Endpoint.StartsWith(EndpointPrefix, StringComparison.Ordinal) && device.P256dh.StartsWith(Marker, StringComparison.Ordinal);

    /// <summary>When the app last collected, or null when it never did.</summary>
    public static DateTimeOffset? LastSeen(PushDevice device) =>
        device.P256dh.Length > Marker.Length + 1 && long.TryParse(device.P256dh.AsSpan(Marker.Length + 1), out var seconds)
            ? DateTimeOffset.FromUnixTimeSeconds(seconds) : null;

    /// <summary>The P256dh value that records a collection at <paramref name="at"/>.</summary>
    public static string Seen(DateTimeOffset at) => $"{Marker}:{at.ToUnixTimeSeconds()}";

    /// <summary>Records a collection (at most once a minute) and that the app is reachable again.</summary>
    public static void Collected(PushDevice device, DateTimeOffset now)
    {
        if (LastSeen(device) is not { } seen || now - seen >= SeenEvery)
        {
            device.P256dh = Seen(now);
        }

        device.Failures = 0;
    }

    /// <summary>What a send to the app comes to: delivered while it is collecting, failed while it isn't.</summary>
    public static Notifications.PushResult Send(PushDevice device, DateTimeOffset now) =>
        LastSeen(device) is { } seen && now - seen <= Stale ? Notifications.PushResult.Delivered : Notifications.PushResult.Failed;

    public static string NewEndpoint() => EndpointPrefix + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16));

    public static string NewToken() => Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    public static string Hash(string token) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(token)));
}
