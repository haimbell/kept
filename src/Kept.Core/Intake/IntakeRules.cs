using Kept.Core.Planning;

namespace Kept.Core.Intake;

/// <summary>How wide a rule made from one signal is.</summary>
public enum IntakeRuleScope
{
    /// <summary>The channel when there is one, else the sender.</summary>
    Auto = 0,
    Channel = 1,
    Sender = 2,

    /// <summary>Every signal of that kind from the provider.</summary>
    Kind = 3,
}

/// <summary>A verdict of a deterministic rule: the rule's name and a one-line reason.</summary>
public sealed record RuleVerdict(string Rule, string Reason);

/// <summary>How a new task from a signal is planned when nobody (no AI, no person) said otherwise.</summary>
public sealed record WorkDefaults(int EffortMinutes, int MinBlockMinutes, Horizon Horizon, int Rank, bool Splittable, TimeClass TimeClass);

/// <summary>Open work a signal may be the same as: its id, title and where it came from.</summary>
public sealed record DedupCandidate(Guid WorkItemId, string Title, IReadOnlyList<DedupSource> Sources);

public sealed record DedupSource(string Provider, string ExternalId, string? ThreadId, string? Url);

/// <summary>
/// The intake agent's deterministic rules, run before any AI: cheap, explainable and the same every time. Pure.
/// Order in the pipeline: noise, meetings, response policies, the person's own rules, same work (thread, link), then AI.
/// </summary>
public static class IntakeRules
{
    /// <summary>Signals older than this with no due date are history, not work.</summary>
    public static readonly TimeSpan StaleAfter = TimeSpan.FromDays(30);

    private static readonly string[] AutomatedLocalParts =
        ["noreply", "no-reply", "no_reply", "donotreply", "do-not-reply", "mailer-daemon", "notifications", "notification", "postmaster", "bounce"];

    /// <summary>Noise: bots, no-reply senders, the person's own messages, things already done in the source, old history.</summary>
    /// <param name="selfKeys">The person's own email and handles, lower case.</param>
    public static RuleVerdict? Noise(Signal s, DateTimeOffset now, IReadOnlyCollection<string> selfKeys)
    {
        if (s.Kind == SignalKind.Meeting)
        {
            return null;
        }

        if (s.Actor is { Bot: true } bot)
        {
            return new("noise:bot", $"From a bot ({Clip(bot.Display, 60)}): nobody is waiting on you");
        }

        if (s.Actor?.Email is { } email && IsAutomatedAddress(email))
        {
            return new("noise:no-reply", $"Automated message from {Clip(email, 80)}");
        }

        if (s.Actor?.Key is { } key && selfKeys.Contains(key) && s.Kind is SignalKind.MessageAwaitingReply or SignalKind.Mention)
        {
            return new("noise:self", "Your own message");
        }

        if (s.ResolvedInSource)
        {
            return new("noise:resolved", $"Already handled in {ProviderName(s.Provider)}");
        }

        if (s.DueAt is null && now - (s.LastActivityAt ?? s.OccurredAt) > StaleAfter)
        {
            return new("noise:stale", "Older than 30 days with no due date");
        }

        return null;
    }

    public static bool IsAutomatedAddress(string email)
    {
        var at = email.IndexOf('@');
        var local = (at < 0 ? email : email[..at]).Trim().ToLowerInvariant();
        return AutomatedLocalParts.Any(p => local == p || local.StartsWith(p + "+", StringComparison.Ordinal) || local.StartsWith(p + ".", StringComparison.Ordinal));
    }

    // ---------- The person's own rules ----------

    public static bool Matches(IntakeRule rule, Signal s) =>
        string.Equals(rule.Provider, s.Provider, StringComparison.OrdinalIgnoreCase)
        && (rule.Kind is null || rule.Kind == s.Kind)
        && (rule.Channel is null || string.Equals(rule.Channel, s.Channel?.Trim(), StringComparison.OrdinalIgnoreCase))
        && (rule.ActorKey is null || string.Equals(rule.ActorKey, s.Actor?.Key, StringComparison.OrdinalIgnoreCase));

    /// <summary>The most specific matching rule; at the same specificity, ignore wins over later.</summary>
    public static IntakeRule? Match(IEnumerable<IntakeRule> rules, Signal s) =>
        rules.Where(r => Matches(r, s))
            .OrderByDescending(Specificity)
            .ThenBy(r => r.Action == IntakeRuleAction.Ignore ? 0 : 1)
            .ThenByDescending(r => r.CreatedAt)
            .FirstOrDefault();

    private static int Specificity(IntakeRule r) => (r.Kind is null ? 0 : 1) + (r.Channel is null ? 0 : 2) + (r.ActorKey is null ? 0 : 2);

    /// <summary>
    /// The rule a piece of feedback makes: same provider and kind, narrowed to the channel ("mentions in #random"),
    /// else to the sender, so one "not relevant" never silences a whole source. A scope can say otherwise.
    /// </summary>
    public static IntakeRule RuleFrom(Guid userId, IncomingSignal s, IntakeRuleAction action, IntakeRuleScope scope = IntakeRuleScope.Auto)
    {
        var channel = string.IsNullOrWhiteSpace(s.Channel) ? null : s.Channel.Trim();
        (channel, var actor) = scope switch
        {
            IntakeRuleScope.Channel when channel is not null => (channel, (string?)null),
            IntakeRuleScope.Sender when s.ActorKey is not null => (null, s.ActorKey),
            IntakeRuleScope.Kind => (null, null),
            _ => channel is not null ? (channel, null) : (null, s.ActorKey),
        };
        return new IntakeRule
        {
            UserId = userId,
            Provider = s.Provider,
            Kind = s.Kind,
            Channel = channel,
            ActorKey = actor,
            Action = action,
            Description = Describe(action, s.Provider, s.Kind, channel, actor is null ? null : s.ActorName ?? actor),
            FromSignalId = s.Id,
        };
    }

    public static string Describe(IntakeRuleAction action, string provider, SignalKind? kind, string? channel, string? actor)
    {
        var what = kind is { } k ? KindPlural(k) : "items";
        var where = channel is not null ? $" in {channel}" : actor is not null ? $" from {actor}" : "";
        var verb = action == IntakeRuleAction.Ignore ? "Ignore" : "Plan for when there is room:";
        return $"{verb} {ProviderName(provider)} {what}{where}";
    }

    // ---------- Same work ----------

    /// <summary>Open work from the same thread of the same provider (a second message in the thread is the same task).</summary>
    public static DedupCandidate? SameThread(Signal s, IEnumerable<DedupCandidate> open) =>
        s.ThreadId is not { Length: > 0 } thread
            ? null
            : open.FirstOrDefault(c => c.Sources.Any(x => x.Provider == s.Provider && (x.ThreadId == thread || x.ExternalId == thread)));

    /// <summary>
    /// Open work whose source is a link this signal points to, or whose source links to this signal's own URL:
    /// a Slack thread about a Confluence page is that page's work. Works across providers.
    /// </summary>
    public static DedupCandidate? SameLink(Signal s, IEnumerable<DedupCandidate> open)
    {
        var mine = new HashSet<string>(s.RelatedUrls.Select(NormalizeUrl).OfType<string>());
        if (NormalizeUrl(s.Url) is { } own)
        {
            mine.Add(own);
        }

        if (mine.Count == 0)
        {
            return null;
        }

        return open.FirstOrDefault(c => c.Sources.Any(x => NormalizeUrl(x.Url) is { } u && mine.Contains(u)));
    }

    /// <summary>A link reduced to what identifies the page: scheme and host lower case, no "www.", no tracking parameters, no trailing slash.</summary>
    public static string? NormalizeUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url) || !Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))
        {
            return null;
        }

        var host = uri.Host.ToLowerInvariant();
        if (host.StartsWith("www.", StringComparison.Ordinal))
        {
            host = host[4..];
        }

        var query = string.Join('&', uri.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries)
            .Where(p => !p.StartsWith("utm_", StringComparison.OrdinalIgnoreCase) && !p.StartsWith("ref=", StringComparison.OrdinalIgnoreCase))
            .Order(StringComparer.Ordinal));
        var path = uri.AbsolutePath.TrimEnd('/');
        var fragment = uri.Fragment.Length > 1 ? uri.Fragment : "";
        return $"https://{host}{path}{(query.Length > 0 ? "?" + query : "")}{fragment}";
    }

    // ---------- Defaults ----------

    /// <summary>Effort, minimum block and priority by kind, nudged by the source's urgency and due date.</summary>
    public static WorkDefaults Defaults(SignalKind kind, SignalUrgency urgency, DateTimeOffset? dueAt)
    {
        var (effort, minBlock, horizon, rank, split) = kind switch
        {
            SignalKind.MessageAwaitingReply => (15, 15, Horizon.ThisWeek, 60, false),
            SignalKind.Mention => (10, 10, Horizon.ThisWeek, 55, false),
            SignalKind.ActionItem => (30, 15, Horizon.ThisWeek, 50, false),
            SignalKind.ReviewRequest => (30, 30, Horizon.ThisWeek, 60, false),
            SignalKind.AssignedIssue => (60, 30, Horizon.ThisWeek, 50, true),
            SignalKind.Routine => (15, 15, Horizon.Today, 50, false),
            SignalKind.Signup => (30, 15, Horizon.Today, 70, false),
            _ => (30, 15, Horizon.ThisWeek, 50, false),
        };

        switch (urgency)
        {
            case SignalUrgency.High:
                horizon = Horizon.Today;
                rank = Math.Min(90, rank + 20);
                break;
            case SignalUrgency.Low:
                horizon = Horizon.WhenThereIsRoom;
                rank = Math.Max(10, rank - 20);
                break;
        }

        return new WorkDefaults(effort, minBlock, horizon, rank, split, dueAt is null ? TimeClass.Flexible : TimeClass.DeadlineBound);
    }

    /// <summary>The defaults for "plan it when there is room" (a person's later rule, or "not now").</summary>
    public static WorkDefaults Later(WorkDefaults d) => d with { Horizon = Horizon.WhenThereIsRoom, Rank = Math.Min(d.Rank, 30) };

    // ---------- Words ----------

    /// <summary>
    /// The one-line reason for a rule-made task, in the person's language:
    /// "Mention from Dana in #sales; needs your reply; about 10 min".
    /// </summary>
    public static string Reason(string language, Signal s, int effortMinutes, string? extra = null)
    {
        var he = language == "he";
        var actor = s.Actor?.Display is { Length: > 0 } a ? Clip(a, 60) : null;
        var channel = s.Channel is { Length: > 0 } c ? Clip(c, 60) : null;
        var what = he ? KindHe(s.Kind, actor) : KindEn(s.Kind, actor);
        var where = channel is null ? "" : he ? $" ב-{channel}" : $" in {channel}";
        var need = he ? NeedHe(s.Kind) : NeedEn(s.Kind);
        var about = he ? $"בערך {effortMinutes} דק׳" : $"about {effortMinutes} min";
        var line = $"{what}{where}; {need}; {about}";
        if (extra is { Length: > 0 })
        {
            line += "; " + extra;
        }

        return Clip(line, IncomingSignal.MaxReason);
    }

    private static string KindEn(SignalKind kind, string? actor)
    {
        var from = actor is null ? "" : $" from {actor}";
        return kind switch
        {
            SignalKind.MessageAwaitingReply => $"Message{from}",
            SignalKind.Mention => $"Mention{from}",
            SignalKind.ActionItem => $"Action item{from}",
            SignalKind.ReviewRequest => $"Review request{from}",
            SignalKind.AssignedIssue => actor is null ? "Issue assigned to you" : $"Issue assigned by {actor}",
            SignalKind.Routine => "Routine",
            SignalKind.Signup => actor is null ? "New signup" : $"New signup: {actor}",
            SignalKind.Meeting => "Meeting",
            _ => $"Item{from}",
        };
    }

    private static string KindHe(SignalKind kind, string? actor)
    {
        var from = actor is null ? "" : $" מ-{actor}";
        return kind switch
        {
            SignalKind.MessageAwaitingReply => $"הודעה{from}",
            SignalKind.Mention => $"אזכור{from}",
            SignalKind.ActionItem => $"משימה{from}",
            SignalKind.ReviewRequest => $"בקשת סקירה{from}",
            SignalKind.AssignedIssue => actor is null ? "משימה שהוקצתה לך" : $"משימה שהקצה {actor}",
            SignalKind.Routine => "שגרה",
            SignalKind.Signup => actor is null ? "הרשמה חדשה" : $"הרשמה חדשה: {actor}",
            SignalKind.Meeting => "פגישה",
            _ => $"פריט{from}",
        };
    }

    private static string NeedEn(SignalKind kind) => kind switch
    {
        SignalKind.MessageAwaitingReply or SignalKind.Mention => "needs your reply",
        SignalKind.ReviewRequest => "needs your review",
        SignalKind.Signup => "needs a first contact",
        _ => "on you to do",
    };

    private static string NeedHe(SignalKind kind) => kind switch
    {
        SignalKind.MessageAwaitingReply or SignalKind.Mention => "מחכה לתשובה שלך",
        SignalKind.ReviewRequest => "מחכה לסקירה שלך",
        SignalKind.Signup => "צריך ליצור קשר ראשון",
        _ => "עליך לבצע",
    };

    private static string KindPlural(SignalKind kind) => kind switch
    {
        SignalKind.MessageAwaitingReply => "messages",
        SignalKind.Mention => "mentions",
        SignalKind.ActionItem => "action items",
        SignalKind.ReviewRequest => "review requests",
        SignalKind.AssignedIssue => "issues",
        SignalKind.Routine => "routines",
        SignalKind.Meeting => "meetings",
        SignalKind.Signup => "signups",
        _ => "items",
    };

    public static string ProviderName(string provider) => provider switch
    {
        SignalProviders.Gmail => "Gmail",
        SignalProviders.SharedGmail => "shared inbox",
        SignalProviders.GoogleCalendar => "Calendar",
        SignalProviders.Webhook => "webhook",
        SignalProviders.Twenty => "Twenty",
        SignalProviders.Slack => "Slack",
        SignalProviders.Confluence => "Confluence",
        SignalProviders.GitHub => "GitHub",
        SignalProviders.Jira => "Jira",
        SignalProviders.Fireflies => "Fireflies",
        _ => provider.Length == 0 ? provider : char.ToUpperInvariant(provider[0]) + provider[1..],
    };

    public static string Clip(string text, int max)
    {
        var t = text.Trim();
        return t.Length <= max ? t : t[..(max - 1)].TrimEnd() + "…";
    }
}
