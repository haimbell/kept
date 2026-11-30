using System.Security.Cryptography;
using System.Text;
using Kept.Core.Notifications;

namespace Kept.Api.Desktop;

/// <summary>
/// The Kept desktop app (desktop/ in the repo) as a push device. Web Push doesn't work inside the app's web view
/// (WKWebView on macOS, WebView2 on Windows), so the app is its own push service: it is a <see cref="PushDevice"/> row
/// like any browser, which keeps the notify job, the settings page and "who can be reached" unchanged, but its endpoint
/// is a placeholder that is never called. Sending to it "delivers" at once (the outbox row is marked sent), and the app
/// collects what was sent from <c>GET /api/desktop/inbox</c> with its device token, as a browser's push service holds a
/// message until the browser comes online.
/// <list type="bullet">
/// <item>Endpoint: <c>https://desktop.kept.invalid/{random}</c>. <c>.invalid</c> never resolves (RFC 2606).</item>
/// <item>P256dh: <see cref="Marker"/>. Auth: the SHA-256 of the device token (hex); the token itself is only in the app.</item>
/// </list>
/// </summary>
public static class DesktopDevices
{
    public const string EndpointPrefix = "https://desktop.kept.invalid/";
    public const string Marker = "kept-desktop";

    public static bool Is(PushDevice device) => device.Endpoint.StartsWith(EndpointPrefix, StringComparison.Ordinal) && device.P256dh == Marker;

    public static string NewEndpoint() => EndpointPrefix + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16));

    public static string NewToken() => Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    public static string Hash(string token) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(token)));
}
