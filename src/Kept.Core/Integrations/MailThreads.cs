namespace Kept.Core.Integrations;

/// <summary>
/// One message's metadata, as a mailbox connector reports it. No body: the snippet is passed along only for the
/// optional wording check and is never stored.
/// </summary>
public sealed record MailMessage(
    string Id,
    DateTimeOffset At,
    MailAddress From,
    IReadOnlyList<string> To,
    IReadOnlyList<string> Cc,
    string? Subject,
    string? MessageIdHeader,
    bool Automated,
    string? Snippet = null);

public sealed record MailAddress(string Email, string? Name)
{
    /// <summary>"Adèle Martin &lt;adele@brightpath.com&gt;", "adele@brightpath.com" or "&lt;adele@…&gt;".</summary>
    public static MailAddress Parse(string? header)
    {
        var raw = (header ?? "").Trim();
        var lt = raw.LastIndexOf('<');
        var gt = raw.LastIndexOf('>');
        if (lt >= 0 && gt > lt)
        {
            var name = raw[..lt].Trim().Trim('"').Trim();
            return new MailAddress(raw[(lt + 1)..gt].Trim().ToLowerInvariant(), name.Length == 0 ? null : name);
        }

        return new MailAddress(raw.ToLowerInvariant(), null);
    }

    /// <summary>Every address in a To or Cc header.</summary>
    public static IReadOnlyList<string> ParseList(string? header) =>
        string.IsNullOrWhiteSpace(header)
            ? []
            : [.. SplitOutsideQuotes(header).Select(a => Parse(a).Email).Where(e => e.Contains('@'))];

    public string Domain => Email[(Email.LastIndexOf('@') + 1)..];

    /// <summary>The first name for a task title ("Reply to Adèle"), else the local part.</summary>
    public string FirstName => Name is { Length: > 0 } n ? n.Split(' ', StringSplitOptions.RemoveEmptyEntries)[0] : Email[..Math.Max(0, Email.IndexOf('@'))];

    private static IEnumerable<string> SplitOutsideQuotes(string header)
    {
        var start = 0;
        var quoted = false;
        for (var i = 0; i < header.Length; i++)
        {
            if (header[i] == '"')
            {
                quoted = !quoted;
            }
            else if (header[i] == ',' && !quoted)
            {
                yield return header[start..i];
                start = i + 1;
            }
        }

        yield return header[start..];
    }
}

/// <summary>What a thread means for a response clock.</summary>
/// <param name="Waiting">The last message is from a client, not automated, and the mailbox is in To: our reply is due.</param>
/// <param name="WaitingSince">The first client message since our last reply: the clock starts here.</param>
/// <param name="LastReply">Our latest reply (from the mailbox or a colleague), if any.</param>
public sealed record MailThreadState(bool Waiting, MailMessage? WaitingSince, MailMessage? LastReply);

/// <summary>Reads a thread's metadata. Pure.</summary>
public static class MailThreads
{
    /// <param name="mailbox">The mailbox's own address (the person's, or support@ for a shared inbox).</param>
    /// <param name="orgDomains">The organisation's own email domains: mail from them is ours, not a client's.</param>
    /// <param name="isTrigger">Whether a sender counts: a client by tier or CRM, or a policy's sender filter.</param>
    /// <param name="alsoMe">The person's other addresses (their other Google account): a reply from either is theirs.</param>
    public static MailThreadState Evaluate(IReadOnlyList<MailMessage> messages, string mailbox, IReadOnlySet<string> orgDomains, Func<string, bool> isTrigger,
        IReadOnlyCollection<string>? alsoMe = null)
    {
        var ordered = messages.OrderBy(m => m.At).ToList();
        var me = mailbox.ToLowerInvariant();
        bool Ours(MailMessage m) => m.From.Email == me || orgDomains.Contains(m.From.Domain) || (alsoMe?.Contains(m.From.Email) ?? false);

        var lastReply = ordered.LastOrDefault(Ours);
        var afterReply = lastReply is null ? ordered : ordered.Where(m => m.At > lastReply.At).ToList();
        var inbound = afterReply.Where(m => !Ours(m) && !m.Automated && isTrigger(m.From.Email)).ToList();
        if (inbound.Count == 0 || ordered.Count == 0 || Ours(ordered[^1]))
        {
            return new MailThreadState(false, null, lastReply);
        }

        var latest = inbound[^1];
        // Only threads where we are a main recipient: Cc alone is "for your information".
        var addressed = latest.To.Any(t => t == me);
        return new MailThreadState(addressed && !ordered[^1].Automated, inbound[0], lastReply);
    }

    /// <summary>No-reply senders and bulk mail never start a clock.</summary>
    public static bool LooksAutomated(string fromEmail, string? precedence, string? listUnsubscribe, string? autoSubmitted)
    {
        var local = fromEmail[..Math.Max(0, fromEmail.IndexOf('@'))].ToLowerInvariant();
        return local.Replace("-", "").Replace("_", "").Replace(".", "") is "noreply" or "donotreply" or "mailerdaemon" or "postmaster" or "notifications" or "notification"
               || precedence?.Trim().ToLowerInvariant() is "bulk" or "list" or "junk"
               || !string.IsNullOrWhiteSpace(listUnsubscribe)
               || (autoSubmitted is { } a && !a.Trim().Equals("no", StringComparison.OrdinalIgnoreCase));
    }
}
