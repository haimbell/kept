using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Kept.Api.Sources.Fireflies;

/// <summary>One action item from a meeting's summary: who Fireflies says does it, and what.</summary>
public sealed record ActionItem(string Owner, string Text);

/// <summary>
/// Reads the action items Fireflies writes in a meeting's summary. Both layouts it has used: the owner as a heading
/// (<c>##### **Dana Levi**</c>) followed by <c>- item (12:31)</c> bullets, and the owner in bold on its own line followed
/// by plain lines. The timestamp in brackets is where it was said in the recording, and is dropped.
/// </summary>
public static partial class FirefliesActionItems
{
    public const int MaxText = 300;

    public static IReadOnlyList<ActionItem> Parse(string? markdown)
    {
        var items = new List<ActionItem>();
        if (string.IsNullOrWhiteSpace(markdown))
        {
            return items;
        }

        string? owner = null;
        foreach (var raw in markdown.ReplaceLineEndings("\n").Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0)
            {
                continue;
            }

            if (Heading().Match(line) is { Success: true } h)
            {
                owner = h.Groups["name"].Value.Trim();
                continue;
            }

            // A bare markdown heading without bold is an owner too.
            if (line.StartsWith('#'))
            {
                owner = line.TrimStart('#').Trim().Trim('*').Trim();
                continue;
            }

            if (owner is not { Length: > 0 })
            {
                continue; // Text before any owner: nobody to give it to.
            }

            var text = Timestamp().Replace(Bullet().Replace(line, ""), "").Trim();
            if (text.Length > 0)
            {
                items.Add(new ActionItem(owner, text.Length <= MaxText ? text : text[..(MaxText - 1)].TrimEnd() + "…"));
            }
        }

        return items;
    }

    /// <summary>Lower case, accents off, one space between words: how two spellings of a name compare.</summary>
    public static string Normalise(string text)
    {
        var decomposed = text.Trim().ToLowerInvariant().Normalize(NormalizationForm.FormD);
        var plain = new StringBuilder(decomposed.Length);
        foreach (var c in decomposed.Where(c => CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark))
        {
            plain.Append(char.IsLetterOrDigit(c) ? c : ' ');
        }

        return Spaces().Replace(plain.ToString(), " ").Trim();
    }

    [GeneratedRegex(@"^(?:#{1,6}\s*)?\*\*(?<name>[^*]+?)\*\*\s*:?$")]
    private static partial Regex Heading();

    [GeneratedRegex(@"^(?:[-*•]\s+|\d+[.)]\s+)")]
    private static partial Regex Bullet();

    [GeneratedRegex(@"\s*\((?:\d{1,2}:)?\d{1,2}:\d{2}\)\s*$")]
    private static partial Regex Timestamp();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();
}

/// <summary>
/// Who in Kept an action item's owner is. Fireflies names owners as it heard them ("Brendon Spiteri", "Dave", "Blexr
/// Team"), and attendees often join from another address, so emails can't decide it:
/// <list type="number">
/// <item>the owner's full name is someone's name in Kept;</item>
/// <item>else their first name is one person's first name (or the start of their email), and nothing says otherwise:
/// a last name that differs, or for a first name alone, that person not being in the meeting.</item>
/// </list>
/// Anyone else (a client, "Blexr Team") is nobody in Kept: their items are skipped. Each match still waits for Accept.
/// </summary>
public sealed class TeamNames
{
    private readonly List<Person> _people;

    public TeamNames(IEnumerable<(Guid Id, string? Name, string? Email)> users) =>
        // A name that is only an email (nobody set one) says nothing beyond the email.
        _people = [.. users.Select(u => new Person(u.Id, u.Name is { } n && !n.Contains('@', StringComparison.Ordinal) ? FirefliesActionItems.Normalise(n) : "",
            u.Email?.Trim().ToLowerInvariant()))];

    /// <param name="inMeeting">The meeting's attendee and organizer emails, lower case.</param>
    public Guid? Match(string owner, IReadOnlySet<string> inMeeting)
    {
        var name = FirefliesActionItems.Normalise(owner);
        if (name.Length == 0)
        {
            return null;
        }

        var exact = _people.Where(p => p.Name == name).ToList();
        if (exact.Count == 1)
        {
            return exact[0].Id;
        }

        if (exact.Count > 1)
        {
            return null; // Two people with that name: Kept can't tell.
        }

        var words = name.Split(' ');
        var first = words[0];
        var last = words.Length > 1 ? words[^1] : null;
        var candidates = _people.Where(p => p.First == first || p.EmailFirst == first)
            // A last name that differs is someone else (Dave Long is not Dave Cohen).
            .Where(p => last is null || p.Last is null || p.Last == last)
            // A first name alone is only trusted for someone who was there.
            .Where(p => last is not null || (p.Email is { } e && inMeeting.Contains(e)))
            .ToList();
        return candidates.Count == 1 ? candidates[0].Id : null;
    }

    private sealed record Person(Guid Id, string Name, string? Email)
    {
        public string? First => Name.Length > 0 ? Name.Split(' ')[0] : null;

        public string? Last => Name.Contains(' ', StringComparison.Ordinal) ? Name.Split(' ')[^1] : null;

        /// <summary>"brendon" from brendon@… or brendon.spiteri@…</summary>
        public string? EmailFirst => Email is { } e && e.IndexOf('@') is > 0 and var at ? FirefliesActionItems.Normalise(e[..at]).Split(' ')[0] : null;
    }
}
