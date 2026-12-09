using System.Text.RegularExpressions;
using Kept.Api.Mcp;
using Kept.Api.Platform;
using Kept.Api.Sources.GitHub;
using Kept.Core.Agents;
using Kept.Core.Intake;
using Kept.Core.Notifications;
using Kept.Core.Planning;
using Kept.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using ModelContextProtocol;

namespace Kept.Api.Agents;

/// <summary>
/// Coding agents reporting their runs on the person's tasks (<see cref="AgentSession"/>): started, still at it (the
/// hook's heartbeat), and finished. A GitHub issue or PR finds its task only by an exact link (the task's GitHub
/// source, "owner/repo#45"); nothing is guessed. With no link the agent is told so and asks the person, who picks a
/// task (the link is then kept) or has one created. Only the caller's own open tasks.
/// </summary>
public sealed partial class AgentSessionService(KeptDbContext db, AgentService tasks, GitHubLinkedWork links, IHttpContextAccessor http, TimeProvider clock)
{
    /// <summary>The ExternalId prefix of a GitHub link the person made through an agent ("linked:owner/repo#45").</summary>
    public const string LinkedPrefix = GitHubLinkedWork.LinkedPrefix;

    /// <summary>A heartbeat closer than this to the last one isn't written.</summary>
    private static readonly TimeSpan HeartbeatEvery = TimeSpan.FromMinutes(1);

    [GeneratedRegex(@"^https?://(?:www\.)?github\.com/(?<repo>[\w.-]+/[\w.-]+)/(?:issues|pull)/(?<n>\d+)(?:[/?#].*)?$", RegexOptions.IgnoreCase)]
    private static partial Regex IssueUrl();

    [GeneratedRegex(@"^(?:https?://(?:www\.)?github\.com/|git@github\.com:|ssh://git@github\.com/)?(?<repo>[\w.-]+/[\w.-]+?)(?:\.git)?/?$", RegexOptions.IgnoreCase)]
    private static partial Regex RepoName();

    /// <summary>"owner/repo#45" from a GitHub issue or PR URL (they share numbers), else null.</summary>
    public static string? ThreadOf(string? url) =>
        url is not null && IssueUrl().Match(url.Trim()) is { Success: true } m ? $"{m.Groups["repo"].Value.ToLowerInvariant()}#{m.Groups["n"].Value}" : null;

    /// <summary>"owner/repo" (lower-case) from "owner/repo", its GitHub URL or its git remote, else null.</summary>
    public static string? RepoOf(string? repo) =>
        repo is not null && RepoName().Match(repo.Trim()) is { Success: true } m ? m.Groups["repo"].Value.ToLowerInvariant() : null;

    private static string S(McpContext c, string en, string he) => c.Text.He ? he : en;

    private static string Clip(string? text, int max) => text is null ? "" : text.Trim().Length <= max ? text.Trim() : text.Trim()[..max];

    public async Task<string> StartAsync(McpContext c, string work, string repo, string branch, string? issue)
    {
        var me = c.Me;
        var now = clock.GetUtcNow();
        var r = RepoOf(repo) ?? throw new McpException(S(c, "Give the repo as owner/repo.", "צריך את ה-repo בצורה owner/repo."));
        var b = Clip(branch, AgentSession.MaxBranchLength);
        if (b.Length == 0)
        {
            throw new McpException(S(c, "Give the branch you work on.", "צריך את ה-branch שעליו עובדים."));
        }

        WorkItem item;
        var thread = ThreadOf(work);
        if (thread is not null)
        {
            // Exact: the task this issue or PR is linked to, among the caller's own open tasks.
            var linked = await db.WorkItems
                .Where(i => i.OwnerId == me.Id && i.Status == WorkStatus.Open)
                .Where(i => db.WorkItemSources.Any(s => s.WorkItemId == i.Id && s.Provider == SignalProviders.GitHub && s.ThreadId == thread))
                .OrderByDescending(i => i.UpdatedAt).Take(5).ToListAsync();
            if (linked.Count == 0)
            {
                // A task that points to it by its own link (add_task's URL, an agent's PR) is the one: name it, don't make another.
                var pointing = (await links.ForThreadAsync(thread, me.Id, default)).Select(w => w.Title).Distinct().Take(5).ToList();
                if (pointing.Count == 1)
                {
                    throw new McpException(S(c,
                        $"No Kept task is linked to {thread} yet, but \"{pointing[0]}\" points to it. Call agent_started again with work set to \"{pointing[0]}\" and issue set to this URL; that links them. Don't create another task.",
                        $"אין ב-Kept משימה שמקושרת ל-{thread}, אבל \"{pointing[0]}\" מפנה אליו. קרא/י שוב ל-agent_started עם work = \"{pointing[0]}\" ו-issue = הקישור הזה; זה מקשר ביניהן. אל תיצור/י משימה נוספת."));
                }

                if (pointing.Count > 1)
                {
                    throw new McpException(S(c,
                        $"No Kept task is linked to {thread} yet, but {c.Text.List(pointing.Select(t => $"\"{t}\""))} point to it. Ask the person which, then call agent_started with work set to its title and issue set to this URL. Don't create another task.",
                        $"אין ב-Kept משימה שמקושרת ל-{thread}, אבל {c.Text.List(pointing.Select(t => $"\"{t}\""))} מפנות אליו. שאל/י את האדם איזו, ואז קרא/י ל-agent_started עם work = שם המשימה ו-issue = הקישור הזה. אל תיצור/י משימה נוספת."));
                }

                var open = await db.WorkItems.AsNoTracking().Where(i => i.OwnerId == me.Id && i.Status == WorkStatus.Open)
                    .OrderByDescending(i => i.UpdatedAt).Select(i => i.Title).Take(8).ToListAsync();
                var list = open.Count == 0 ? S(c, "They have no open tasks.", "אין לו/ה משימות פתוחות.") : c.Text.List(open.Select(t => $"\"{t}\""));
                throw new McpException(S(c,
                    $"No Kept task is linked to {thread}. Ask the person: link it to one of their open tasks ({list}): call agent_started again with work set to that task's title and issue set to this URL. Or create a new task with add_task and this URL as source_url, then call agent_started again.",
                    $"אין ב-Kept משימה שמקושרת ל-{thread}. שאל/י את האדם: לקשר לאחת המשימות הפתוחות ({list}): קרא/י שוב ל-agent_started עם work = שם המשימה ו-issue = הקישור הזה. או ליצור משימה חדשה עם add_task והקישור כ-source_url, ואז לקרוא שוב ל-agent_started."));
            }

            if (linked.Count > 1)
            {
                throw new McpException(S(c,
                    $"{thread} is linked to more than one task ({c.Text.List(linked.Select(i => $"\"{i.Title}\""))}). Ask the person which, then call agent_started with work set to its title.",
                    $"{thread} מקושר ליותר ממשימה אחת ({c.Text.List(linked.Select(i => $"\"{i.Title}\""))}). שאל/י את האדם איזו, ואז קרא/י ל-agent_started עם work = שם המשימה."));
            }

            item = linked[0];
        }
        else
        {
            item = await tasks.FindTaskAsync(c, work);
            if (item.OwnerId != me.Id)
            {
                throw new McpException(S(c, $"\"{item.Title}\" isn't the person's own task.", $"\"{item.Title}\" היא לא משימה של האדם עצמו."));
            }

            // The person picked this task for an issue: keep the link, so the issue finds it from now on.
            if (ThreadOf(issue) is { } picked)
            {
                thread = picked;
                var exists = await db.WorkItemSources.AnyAsync(s => s.WorkItemId == item.Id && s.Provider == SignalProviders.GitHub && s.ThreadId == picked);
                if (!exists)
                {
                    db.WorkItemSources.Add(new WorkItemSource
                    {
                        WorkItemId = item.Id, Provider = SignalProviders.GitHub, ExternalId = LinkedPrefix + picked, ThreadId = picked,
                        Url = Clip(issue, AgentSession.MaxUrlLength), AddedAt = now,
                    });
                }
            }
        }

        var running = await db.AgentSessions.SingleOrDefaultAsync(s => s.UserId == me.Id && s.Repo == r && s.Branch == b && s.FinishedAt == null);
        if (running is not null && running.WorkItemId != item.Id)
        {
            var other = await db.WorkItems.AsNoTracking().Where(i => i.Id == running.WorkItemId).Select(i => i.Title).SingleAsync();
            throw new McpException(S(c,
                $"{r} {b} is already on \"{other}\". Call agent_finished for it first.",
                $"{r} {b} כבר משויך ל\"{other}\". קרא/י קודם ל-agent_finished עבורה."));
        }

        if (running is null)
        {
            var session = new AgentSession
            {
                UserId = me.Id, WorkItemId = item.Id, Repo = r, Branch = b, Thread = thread, StartedAt = now, LastSeenAt = now,
                Client = Clip(http.HttpContext?.User.FindFirst(KeptTokenHandler.ClientNameClaim)?.Value, AgentSession.MaxClientLength) is { Length: > 0 } client ? client : null,
            };
            session.Heard(now);
            db.AgentSessions.Add(session);
        }
        else
        {
            running.Heard(now);
            running.Thread ??= thread;
        }

        await db.SaveChangesAsync();
        return S(c,
            $"Kept shows you working on \"{item.Title}\" ({r}, {b}). Call agent_finished when your part is done; only the person marks the task done.",
            $"ב-Kept רואים שאת/ה עובד/ת על \"{item.Title}\" ({r}, {b}). קרא/י ל-agent_finished כשהחלק שלך מוכן; רק האדם מסמן את המשימה כבוצעה.");
    }

    /// <summary>The hook's "still at it": the open session on this repo and branch is heard from now. False when there is none.</summary>
    public async Task<bool> HeartbeatAsync(Actor me, string repo, string branch)
    {
        if (RepoOf(repo) is not { } r || Clip(branch, AgentSession.MaxBranchLength) is not { Length: > 0 } b)
        {
            return false;
        }

        var session = await db.AgentSessions.SingleOrDefaultAsync(s => s.UserId == me.Id && s.Repo == r && s.Branch == b && s.FinishedAt == null);
        if (session is null)
        {
            return false;
        }

        var now = clock.GetUtcNow();
        if (now - session.LastSeenAt >= HeartbeatEvery)
        {
            session.Heard(now);
            await db.SaveChangesAsync();
        }

        return true;
    }

    public async Task<string> FinishAsync(McpContext c, string? repo, string? branch, string? task, string summary, string? pullRequest)
    {
        var me = c.Me;
        var now = clock.GetUtcNow();
        AgentSession? session = null;
        if (RepoOf(repo) is { } r && Clip(branch, AgentSession.MaxBranchLength) is { Length: > 0 } b)
        {
            session = await db.AgentSessions.SingleOrDefaultAsync(s => s.UserId == me.Id && s.Repo == r && s.Branch == b && s.FinishedAt == null);
        }

        if (session is null && task is { Length: > 0 })
        {
            var item = await tasks.FindTaskAsync(c, task);
            var open = await db.AgentSessions.Where(s => s.UserId == me.Id && s.WorkItemId == item.Id && s.FinishedAt == null).ToListAsync();
            session = open.Count == 1 ? open[0]
                : open.Count == 0 ? null
                : throw new McpException(S(c, "More than one agent is on that task: give the repo and branch.", "יותר מסוכן אחד עובד על המשימה: צריך repo ו-branch."));
        }

        if (session is null)
        {
            throw new McpException(S(c,
                "No agent run is open for that repo and branch. Call agent_started first.",
                "אין עבודת סוכן פתוחה ל-repo וה-branch האלה. קרא/י קודם ל-agent_started."));
        }

        var title = await db.WorkItems.AsNoTracking().Where(i => i.Id == session.WorkItemId).Select(i => i.Title).SingleAsync();
        session.FinishedAt = now;
        session.Heard(now);
        session.Summary = Clip(summary, AgentSession.MaxSummaryLength) is { Length: > 0 } said ? said : null;
        session.PullRequestUrl = Uri.TryCreate(pullRequest?.Trim(), UriKind.Absolute, out var pr) && pr.Scheme is "https" or "http"
            ? Clip(pr.ToString(), AgentSession.MaxUrlLength) : null;
        // The PR is the task's from now on: merged, Kept suggests done; add_task with its URL finds this task.
        if (ThreadOf(session.PullRequestUrl) is { } prThread
            && !await db.WorkItemSources.AnyAsync(s => s.WorkItemId == session.WorkItemId && s.Provider == SignalProviders.GitHub && s.ThreadId == prThread))
        {
            db.WorkItemSources.Add(new WorkItemSource
            {
                WorkItemId = session.WorkItemId, Provider = SignalProviders.GitHub, ExternalId = LinkedPrefix + prThread, ThreadId = prThread,
                Url = session.PullRequestUrl, AddedAt = now,
            });
        }
        // The person's move: one "Needs you" push, the task's title with what the agent said.
        var he = c.Text.He;
        db.Notifications.Add(new Notification
        {
            UserId = me.Id,
            Type = NotificationType.NeedsYou,
            Key = $"agent:{session.Id}",
            Title = Clip(title, Notification.MaxTitleLength),
            Body = Clip((he ? "הסוכן סיים · לבדיקה" : "Agent finished · review") + (session.Summary is { } s ? $": {s}" : ""), Notification.MaxBodyLength),
            Url = $"/today?task={session.WorkItemId}",
            At = now,
            CreatedAt = now,
        });
        await db.SaveChangesAsync();
        return S(c,
            $"Done on your side: \"{title}\" now waits for the person's review. They mark it done in Kept.",
            $"החלק שלך הסתיים: \"{title}\" ממתינה לבדיקה של האדם. הוא/היא מסמנים אותה כבוצעה ב-Kept.");
    }

    /// <summary>Whether agents work or worked on the task: then only the person marks it done, in Kept.</summary>
    public static Task<bool> HasSessionsAsync(KeptDbContext db, Guid taskId) => db.AgentSessions.AnyAsync(s => s.WorkItemId == taskId);
}
