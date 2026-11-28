using Kept.Core.Organisations;

namespace Kept.Core.Integrations;

/// <summary>
/// The org admin's Slack settings, one row per org (none = the defaults). Per-person ignore rules come from intake
/// feedback; these apply to everyone's Slack connection.
/// </summary>
public sealed class SlackSettings : IOrgScoped
{
    public const int MaxIgnoredChannels = 100;

    public Guid OrgId { get; init; }

    /// <summary>Channels whose mentions never become signals: names without "#", lower case ("random"), or channel ids ("C0123").</summary>
    public List<string> IgnoredChannels { get; set; } = [];

    /// <summary>Whether messages from bots and integrations count. Off by default: a bot is never waiting on anyone.</summary>
    public bool CountBots { get; set; }

    /// <summary>Whether a person's own Slack reminders ("/remind me…") become signals.</summary>
    public bool Reminders { get; set; } = true;

    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
    public Guid? UpdatedById { get; set; }

    /// <summary>"#Random " → "random"; ids stay as they are, upper case.</summary>
    public static string? NormalizeChannel(string? value)
    {
        var v = value?.Trim().TrimStart('#').Trim();
        if (string.IsNullOrEmpty(v) || v.Length > 80)
        {
            return null;
        }

        return IsChannelId(v) ? v : v.ToLowerInvariant();
    }

    /// <summary>Channel ids: C… (public) or G… (private), upper case letters and digits.</summary>
    public static bool IsChannelId(string v) =>
        v.Length >= 9 && v[0] is 'C' or 'G' && v.All(c => char.IsAsciiDigit(c) || char.IsAsciiLetterUpper(c)) && v.Any(char.IsAsciiDigit);

    public bool Ignores(string channelId, string? channelName) =>
        IgnoredChannels.Contains(channelId) || (channelName is { Length: > 0 } name && IgnoredChannels.Contains(name.TrimStart('#').ToLowerInvariant()));
}
