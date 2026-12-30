using System.Text.RegularExpressions;

namespace Kept.Core.Calendar;

/// <summary>
/// Whether an all-day event's title says that the person is away ("OOO", "Annual leave", "חופשה"). Strict on purpose:
/// a wrong yes empties someone's day, while a wrong no is a note they can see and set to block. So any word that isn't
/// about their own time off makes it a no: another name ("Dana OOO"), another subject ("Vacation policy review").
/// </summary>
public static partial class TimeOffTitle
{
    private static readonly string[][] Phrases = [.. new[]
    {
        "out of the office", "out of office", "ooo", "o o o",
        "annual leave", "sick leave", "parental leave", "maternity leave", "paternity leave", "on leave",
        "family vacation", "summer vacation", "winter vacation", "vacation", "pto", "time off", "day off", "days off",
        "מחוץ למשרד", "לא במשרד", "חופשה שנתית", "בחופשה שנתית", "חופשה", "בחופשה", "יום חופש", "ימי חופש", "חופש", "בחופש", "חופשת מחלה", "חופשת לידה",
    }.Select(p => p.Split(' ')).OrderByDescending(p => p.Length)];

    /// <summary>Words that may stand around the phrase without changing whose time off it is.</summary>
    private static readonly HashSet<string> Filler =
    [
        "i", "m", "im", "am", "i'm", "on", "my", "taking", "all", "day", "days", "week", "today", "tomorrow", "and",
        "monday", "tuesday", "wednesday", "thursday", "friday", "saturday", "sunday", "mon", "tue", "wed", "thu", "fri", "sat", "sun",
        "אני", "שלי", "כל", "היום", "מחר", "השבוע",
    ];

    /// <summary>After the phrase, these start a detail about the same time off: "OOO until 4 January", "Vacation in Greece".</summary>
    private static readonly HashSet<string> Detail = ["in", "until", "till", "til", "from", "back", "through", "returning", "with", "עד", "חוזר", "חוזרת"];

    /// <summary>Words that make it less than the whole day, or not settled.</summary>
    private static readonly HashSet<string> Partial =
        ["half", "morning", "afternoon", "evening", "am", "pm", "maybe", "tentative", "חצי", "בוקר", "בבוקר", "צהריים", "בצהריים", "ערב", "בערב", "אולי"];

    /// <param name="title">The event's title.</param>
    /// <param name="person">The name of the person whose calendar it is on.</param>
    /// <param name="organisedByOther">Someone else made the event: then only a title that names the person is theirs.</param>
    /// <param name="colleagues">Names of the others in the company. "Dana OOO" from someone else proves nothing when two people are called Dana.</param>
    public static bool SaysAway(string title, string person, bool organisedByOther, IEnumerable<string> colleagues)
    {
        if (title.Contains('?') || ClockTime().IsMatch(title))
        {
            return false;
        }

        var words = Words(title);
        var (at, length) = Find(words);
        // "I am on leave" is no half day: "am" counts as morning only when it doesn't follow "I".
        if (at < 0 || words.Where((w, i) => Partial.Contains(w) && !(w == "am" && i > 0 && words[i - 1] == "i")).Any())
        {
            return false;
        }

        var own = Words(person).ToHashSet();
        var named = new HashSet<string>();
        for (var i = 0; i < words.Count; i++)
        {
            if (i == at)
            {
                i += length - 1;
            }
            else if (own.Contains(words[i]))
            {
                named.Add(words[i]);
            }
            else if (i > at && Detail.Contains(words[i]))
            {
                break;
            }
            else if (!Filler.Contains(words[i]) && !words[i].All(char.IsDigit))
            {
                return false;
            }
        }

        return !organisedByOther || (named.Count > 0 && !colleagues.Any(c => named.IsSubsetOf(Words(c))));
    }

    private static (int At, int Length) Find(List<string> words)
    {
        foreach (var phrase in Phrases)
        {
            for (var i = 0; i + phrase.Length <= words.Count; i++)
            {
                if (phrase.AsSpan().SequenceEqual(words.GetRange(i, phrase.Length).ToArray()))
                {
                    return (i, phrase.Length);
                }
            }
        }

        return (-1, 0);
    }

    /// <summary>Lower-case words without punctuation; "Dana's" is "dana".</summary>
    private static List<string> Words(string text) =>
        [.. Word().Matches(text.Replace('\u2019', '\'').ToLowerInvariant()).Select(m => m.Value.EndsWith("'s", StringComparison.Ordinal) ? m.Value[..^2] : m.Value)];

    [GeneratedRegex(@"[\p{L}\p{M}\p{N}]+(?:'\p{L}+)*")]
    private static partial Regex Word();

    /// <summary>"14:00", "3pm": the event is about part of the day.</summary>
    [GeneratedRegex(@"\d{1,2}:\d{2}|\d\s*[ap]\.?m\b", RegexOptions.IgnoreCase)]
    private static partial Regex ClockTime();
}
