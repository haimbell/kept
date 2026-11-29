namespace Kept.Core.Integrations;

/// <summary>The default label and privacy of a person's own Google account, guessed from its address.</summary>
public static class AccountLabels
{
    public const string Work = "Work";
    public const string Personal = "Personal";
    public const int MaxLength = 60;

    /// <summary>Consumer Google addresses: a personal account, not the organisation's Workspace.</summary>
    public static bool IsPersonalDomain(string email)
    {
        var domain = email[(email.LastIndexOf('@') + 1)..].Trim().ToLowerInvariant();
        return domain is "gmail.com" or "googlemail.com";
    }

    /// <summary>"Personal" for gmail.com and googlemail.com, else "Work".</summary>
    public static string Guess(string email) => IsPersonalDomain(email) ? Personal : Work;

    /// <summary>A label the person typed: trimmed, at most <see cref="MaxLength"/> characters; null when empty.</summary>
    public static string? Clean(string? label)
    {
        var trimmed = label?.Trim();
        return string.IsNullOrEmpty(trimmed) ? null : trimmed.Length > MaxLength ? trimmed[..MaxLength] : trimmed;
    }
}
