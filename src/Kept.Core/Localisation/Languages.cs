namespace Kept.Core.Localisation;

public static class Languages
{
    /// <summary>Languages the UI ships with. Hebrew is here from M0 to prove right-to-left early.</summary>
    public static readonly IReadOnlySet<string> Supported = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "en", "he" };

    public static bool IsSupported(string? code) => code is not null && Supported.Contains(code);
}
