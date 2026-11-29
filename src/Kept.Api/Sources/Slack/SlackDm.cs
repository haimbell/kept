using System.Text.Json.Nodes;
using Kept.Core.Intake;
using Kept.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Kept.Api.Sources.Slack;

/// <summary>
/// Whether a person can get Kept's DMs in Slack. <paramref name="BotReady"/>: the admin added the bot token.
/// <paramref name="Connected"/>: the person connected their Slack, so Kept knows who they are there.
/// <paramref name="Interactive"/>: Kept is on a public https address and has the signing secret, so Slack can deliver
/// button clicks; otherwise DMs carry a link to Kept instead of buttons.
/// </summary>
public sealed record SlackDmStatus(bool BotReady, bool Connected, bool Interactive, string? PublicUrl)
{
    public bool Available => BotReady && Connected;
}

/// <summary>A DM Kept posted: where, so it can be updated after an answer.</summary>
public sealed record SlackPosted(string Channel, string Ts);

/// <summary>
/// Kept's DMs to a person in Slack, through the org's Kept bot (<see cref="ISlackBot"/>): who they are in Slack (their
/// own connection's identity), posting and updating. A failure is logged and reported as not delivered; it never
/// throws into the notify job.
/// </summary>
public sealed class SlackDm(KeptDbContext db, IOptions<SlackOptions> options, ISlackBot bot, IConfiguration configuration, ILogger<SlackDm> log)
{
    private SlackOptions Options => options.Value;

    /// <summary>
    /// The address to show in setup, for this request: Slack__PublicUrl or the base of Slack__RedirectUri when set,
    /// else the address the admin is using now (saved with the app, it becomes <see cref="PublicUrl"/>).
    /// </summary>
    public string PublicUrlFor(HttpContext http)
    {
        if (configuration["Slack:PublicUrl"] is { } env && !string.IsNullOrWhiteSpace(env))
        {
            return env.Trim().TrimEnd('/');
        }

        return FromRedirect() ?? Kept.Api.Sources.ConnectorApps.ConnectorAppAssists.BaseUrl(http);
    }

    private string? FromRedirect() =>
        Options.RedirectUri is { Length: > 0 } redirect && redirect.EndsWith(SlackOAuthModule.CallbackPath, StringComparison.Ordinal)
            ? redirect[..^SlackOAuthModule.CallbackPath.Length].TrimEnd('/')
            : null;

    /// <summary>Where DMs link to: Slack__PublicUrl, else the base of Slack__RedirectUri, else where the admin saved the app from.</summary>
    public string? PublicUrl
    {
        get
        {
            if (configuration["Slack:PublicUrl"] is { } env && !string.IsNullOrWhiteSpace(env))
            {
                return env.Trim().TrimEnd('/');
            }

            return FromRedirect() ?? (string.IsNullOrWhiteSpace(Options.PublicUrl) ? null : Options.PublicUrl.Trim().TrimEnd('/'));
        }
    }

    public bool BotReady => !string.IsNullOrWhiteSpace(Options.BotToken);

    public bool Interactive => BotReady && !string.IsNullOrWhiteSpace(Options.SigningSecret) && PublicAddress.LooksPublic(PublicUrl);

    /// <summary>An absolute link into Kept for a DM, when the public address is known.</summary>
    public string? Link(string path) => PublicUrl is { } b ? b + path : null;

    public async Task<SlackDmStatus> StatusAsync(Guid userId, CancellationToken ct) =>
        new(BotReady, await SlackUserAsync(userId, ct) is not null, Interactive, PublicUrl);

    /// <summary>The person's Slack user id, from the identity their own Slack connection recorded ("T0123:U0456").</summary>
    public async Task<string?> SlackUserAsync(Guid userId, CancellationToken ct)
    {
        var key = await db.ExternalIdentities.AsNoTracking()
            .Where(i => i.UserId == userId && i.Provider == SignalProviders.Slack)
            .Select(i => i.ExternalUserId).FirstOrDefaultAsync(ct);
        var colon = key?.IndexOf(':') ?? -1;
        return colon > 0 && colon < key!.Length - 1 ? key[(colon + 1)..] : null;
    }

    /// <summary>Posts a DM to the person; null when it couldn't (no bot, not connected, Slack refused).</summary>
    public async Task<SlackPosted?> SendAsync(Guid userId, string text, JsonArray blocks, CancellationToken ct)
    {
        if (!BotReady || await SlackUserAsync(userId, ct) is not { } slackUser)
        {
            return null;
        }

        try
        {
            var channel = await bot.OpenDmAsync(Options.BotToken!, slackUser, ct);
            var ts = await bot.PostAsync(Options.BotToken!, channel, text, blocks, ct);
            return new SlackPosted(channel, ts);
        }
        catch (Exception e) when (e is SlackAuthException or SlackApiException or SlackRateLimitedException or HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            log.LogWarning(e, "Slack DM to {User} failed", userId);
            return null;
        }
    }

    public async Task<bool> UpdateAsync(SlackPosted message, string text, JsonArray blocks, CancellationToken ct)
    {
        if (!BotReady)
        {
            return false;
        }

        try
        {
            await bot.UpdateAsync(Options.BotToken!, message.Channel, message.Ts, text, blocks, ct);
            return true;
        }
        catch (Exception e) when (e is SlackAuthException or SlackApiException or SlackRateLimitedException or HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            log.LogWarning(e, "Updating a Slack DM failed");
            return false;
        }
    }

    // ---- Block Kit. Task titles come from outside: always plain_text, never mrkdwn. ----

    public static JsonObject Plain(string text) => new() { ["type"] = "plain_text", ["text"] = Clip(text, 2900), ["emoji"] = true };

    public static JsonObject Section(string text) => new() { ["type"] = "section", ["text"] = Plain(text) };

    public static JsonObject Context(string text) => new() { ["type"] = "context", ["elements"] = new JsonArray(Plain(text)) };

    /// <summary>A context line with a link into Kept; the URL is Kept's own, the label Kept's words.</summary>
    public static JsonObject LinkContext(string url, string label) =>
        new() { ["type"] = "context", ["elements"] = new JsonArray(new JsonObject { ["type"] = "mrkdwn", ["text"] = $"<{url}|{Escape(label)}>" }) };

    public static JsonObject Button(string actionId, string label, string? value = null, string? url = null, bool primary = false)
    {
        var b = new JsonObject { ["type"] = "button", ["action_id"] = actionId, ["text"] = Plain(Clip(label, 70)) };
        if (value is not null) b["value"] = value;
        if (url is not null) b["url"] = url;
        if (primary) b["style"] = "primary";
        return b;
    }

    public static string Escape(string text) => text.Replace("&", "&amp;", StringComparison.Ordinal).Replace("<", "&lt;", StringComparison.Ordinal).Replace(">", "&gt;", StringComparison.Ordinal);

    private static string Clip(string text, int max) => text.Length <= max ? text : text[..(max - 1)] + "…";
}
