using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Kept.Api.Intake;
using Kept.Core.Integrations;
using Kept.Core.Intake;
using Kept.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Kept.Api.Sources.Fireflies;

/// <summary>
/// Fireflies, org-level and read-only: an admin's API key reads every meeting on the team, and each action item in a
/// meeting's summary whose owner is someone in Kept (see <see cref="TeamNames"/>) becomes a signal for them. The task it
/// makes waits for their Accept, its time held tentatively, because the owner is Fireflies' guess. When an item is gone
/// from a meeting's summary (Fireflies or someone edited it) its signal is resolved in the source and Kept suggests done.
/// Nothing is ever written to Fireflies.
/// </summary>
/// <remarks>
/// Each read goes back <see cref="Revisit"/> before the last one: a summary is written minutes to hours after the
/// meeting ends, and can be edited afterwards. Fireflies' webhooks only reach the meeting's organizer (all of a team's
/// only on its Enterprise plan), so polling is what covers everyone.
/// </remarks>
public sealed class FirefliesConnector(IFirefliesClient fireflies, KeptDbContext db) : ISignalConnector
{
    /// <summary>How far back each read looks again, for summaries that came late or changed.</summary>
    public static readonly TimeSpan Revisit = TimeSpan.FromDays(3);

    public string Provider => SignalProviders.Fireflies;

    public async Task<IReadOnlyList<Signal>> PullAsync(SignalPull pull, CancellationToken ct)
    {
        var settings = FirefliesSettings.FromJson(pull.Session.Credentials);
        var state = FirefliesSyncState.Parse(pull.Session.Cursor);
        var from = state.ReadAt is { } last ? last - Revisit : pull.Since;
        var meetings = await fireflies.MeetingsAsync(settings.ApiKey, from, ct);

        var orgId = db.CurrentOrgId;
        var users = await db.Users.AsNoTracking().Where(u => u.OrgId == orgId).Select(u => new { u.Id, u.DisplayName, u.Email }).ToListAsync(ct);
        var team = new TeamNames(users.Select(u => (u.Id, (string?)u.DisplayName, u.Email)));
        var nameByEmail = users.Where(u => u.Email != null).GroupBy(u => u.Email!.ToLowerInvariant()).ToDictionary(g => g.Key, g => g.First().DisplayName);

        var signals = new List<Signal>();
        var current = new HashSet<(string, Guid)>();
        var summarised = new List<string>();
        var skipped = new List<SkippedSourceItem>();
        var itemCount = 0;
        foreach (var meeting in meetings)
        {
            if (meeting.ActionItems is null)
            {
                continue; // Not summarised yet: the next read sees it again.
            }

            summarised.Add(meeting.Id);
            var inMeeting = meeting.Attendees.Select(a => a.Email).Append(meeting.OrganizerEmail)
                .OfType<string>().Select(e => e.Trim().ToLowerInvariant()).ToHashSet();
            var organizer = meeting.OrganizerEmail?.Trim().ToLowerInvariant() is { Length: > 0 } o
                ? new SignalActor(nameByEmail.GetValueOrDefault(o) ?? meeting.Attendees.FirstOrDefault(a => string.Equals(a.Email, o, StringComparison.OrdinalIgnoreCase))?.Name, o)
                : null;
            foreach (var item in FirefliesActionItems.Parse(meeting.ActionItems))
            {
                itemCount++;
                if (team.Match(item.Owner, inMeeting) is not { } userId)
                {
                    // A client, a group ("Quillon Team"), or someone Kept doesn't know: listed only in the connection's feed.
                    skipped.Add(Skipped(meeting, item, pull));
                    continue;
                }

                var signal = ToSignal(meeting, item, userId, organizer);
                if (current.Add((signal.ExternalId, userId)))
                {
                    signals.Add(signal);
                }
            }
        }

        // Reported before for a meeting read now, and no longer in its summary for that person: resolved in Fireflies.
        if (summarised.Count > 0)
        {
            var prefixes = summarised.Select(id => id + ":").ToList();
            var known = await db.IncomingSignals.AsNoTracking()
                .Where(s => s.Provider == SignalProviders.Fireflies && s.ConnectionId == pull.ConnectionId && !s.ResolvedInSource)
                .ToListAsync(ct);
            foreach (var k in known.Where(k => k.UserId is { } u && prefixes.Any(p => k.ExternalId.StartsWith(p, StringComparison.Ordinal)) && !current.Contains((k.ExternalId, u))))
            {
                signals.Add(IntakeService.ToSignal(k) with { ResolvedInSource = true, ResolvedAt = pull.Now });
            }
        }

        // What this read saw again replaces what the last one skipped there; older meetings keep theirs.
        if (summarised.Count > 0)
        {
            await db.SkippedSourceItems.Where(s => s.ConnectionId == pull.ConnectionId && s.GroupId != null && summarised.Contains(s.GroupId)).ExecuteDeleteAsync(ct);
            db.SkippedSourceItems.AddRange(skipped.DistinctBy(s => s.ExternalId));
        }

        pull.Session.Cursor = new FirefliesSyncState(pull.Now, meetings.Count, itemCount, current.Count).ToJson();
        return signals;
    }

    /// <summary>One action item as a signal for its owner: "Check SSO pricing", from the meeting, waiting for their Accept.</summary>
    public static Signal ToSignal(FirefliesMeeting meeting, ActionItem item, Guid userId, SignalActor? organizer)
    {
        var externalId = ExternalId(meeting.Id, item.Text);
        var when = meeting.Date.ToString("d MMM", CultureInfo.InvariantCulture);
        return new Signal
        {
            UserId = userId,
            Provider = SignalProviders.Fireflies,
            Kind = SignalKind.ActionItem,
            ExternalId = externalId,
            // Its own thread: two items from the same meeting are two tasks, not one.
            ThreadId = "fireflies:" + externalId,
            // Opens the meeting; the fragment keeps each item's link its own, or the same-link rule would make them one task.
            Url = meeting.Url is { Length: > 0 } url ? $"{url}#{externalId[(externalId.LastIndexOf(':') + 1)..]}" : null,
            Title = IntakeRules.Clip(item.Text, 300),
            ActionTitle = IntakeRules.Clip(item.Text, 300),
            Snippet = $"Action item from the meeting “{IntakeRules.Clip(meeting.Title, 120)}” on {when}",
            Actor = organizer,
            Channel = IntakeRules.Clip(meeting.Title, 200),
            OccurredAt = meeting.Date,
            Hints = new Dictionary<string, string> { [SignalHints.Tag] = "meeting" },
            AwaitsAccept = true,
        };
    }

    private static SkippedSourceItem Skipped(FirefliesMeeting meeting, ActionItem item, SignalPull pull) => new()
    {
        ConnectionId = pull.ConnectionId,
        Provider = SignalProviders.Fireflies,
        ExternalId = ExternalId(meeting.Id, item.Text),
        GroupId = meeting.Id,
        Title = IntakeRules.Clip(item.Text, 500),
        Channel = IntakeRules.Clip(meeting.Title, 300),
        Url = meeting.Url,
        For = IntakeRules.Clip(item.Owner, 200),
        Reason = "No one in Kept by that name",
        OccurredAt = meeting.Date,
        SeenAt = pull.Now,
    };

    /// <summary>"{meeting}:{hash of the item's words}": the same item in the same meeting is the same signal on every read.</summary>
    public static string ExternalId(string meetingId, string text)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(FirefliesActionItems.Normalise(text)));
        return $"{meetingId}:{Convert.ToHexStringLower(hash)[..16]}";
    }
}
