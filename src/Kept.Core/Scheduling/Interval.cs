namespace Kept.Core.Scheduling;

/// <summary>A half-open stretch of time [Start, End).</summary>
public readonly record struct Interval(DateTimeOffset Start, DateTimeOffset End)
{
    public TimeSpan Length => End - Start;
    public int Minutes => (int)Math.Round((End - Start).TotalMinutes);
    public bool IsEmpty => End <= Start;
    public bool Overlaps(Interval other) => Start < other.End && other.Start < End;
    public bool Contains(Interval other) => Start <= other.Start && other.End <= End;
    public bool Contains(DateTimeOffset t) => Start <= t && t < End;

    public Interval? Intersect(Interval other)
    {
        var start = Start > other.Start ? Start : other.Start;
        var end = End < other.End ? End : other.End;
        return end > start ? new Interval(start, end) : null;
    }

    public static Interval Of(DateTimeOffset start, int minutes) => new(start, start.AddMinutes(minutes));

    public override string ToString() => $"{Start:O}–{End:O}";
}

public static class IntervalMath
{
    /// <summary>Sorts and merges overlapping or touching intervals.</summary>
    public static List<Interval> Normalise(IEnumerable<Interval> intervals)
    {
        var result = new List<Interval>();
        foreach (var i in intervals.Where(i => !i.IsEmpty).OrderBy(i => i.Start).ThenBy(i => i.End))
        {
            if (result.Count > 0 && i.Start <= result[^1].End)
            {
                var last = result[^1];
                result[^1] = new Interval(last.Start, i.End > last.End ? i.End : last.End);
            }
            else
            {
                result.Add(i);
            }
        }

        return result;
    }

    /// <summary><paramref name="from"/> minus <paramref name="remove"/>, sorted.</summary>
    public static List<Interval> Subtract(IEnumerable<Interval> from, IEnumerable<Interval> remove)
    {
        var cuts = Normalise(remove);
        var result = new List<Interval>();
        foreach (var piece in Normalise(from))
        {
            var cursor = piece.Start;
            foreach (var cut in cuts)
            {
                if (cut.End <= cursor || cut.Start >= piece.End)
                {
                    continue;
                }

                if (cut.Start > cursor)
                {
                    result.Add(new Interval(cursor, cut.Start));
                }

                cursor = cut.End > cursor ? cut.End : cursor;
                if (cursor >= piece.End)
                {
                    break;
                }
            }

            if (cursor < piece.End)
            {
                result.Add(new Interval(cursor, piece.End));
            }
        }

        return result;
    }

    public static List<Interval> Intersect(IEnumerable<Interval> a, IEnumerable<Interval> b)
    {
        var right = Normalise(b);
        var result = new List<Interval>();
        foreach (var x in Normalise(a))
        {
            foreach (var y in right)
            {
                if (x.Intersect(y) is { } overlap)
                {
                    result.Add(overlap);
                }
            }
        }

        return result;
    }

    public static int TotalMinutes(IEnumerable<Interval> intervals) => intervals.Sum(i => i.Minutes);
}
