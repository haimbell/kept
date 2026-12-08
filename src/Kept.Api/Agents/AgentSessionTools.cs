using System.ComponentModel;
using Kept.Api.Mcp;
using ModelContextProtocol.Server;

namespace Kept.Api.Agents;

/// <summary>
/// A coding agent telling Kept about its run on the person's task: started, and finished (its part; the person reviews
/// and marks the task done). In between, the Claude Code hook's heartbeat keeps the run "working" (<see cref="AgentSessionsModule"/>).
/// </summary>
[McpServerToolType]
public static class AgentSessionTools
{
    private static Task<string> Run(IServiceProvider services, string tool, Func<AgentSessionService, McpContext, Task<string>> work)
    {
        var sessions = services.GetRequiredService<AgentSessionService>();
        return services.GetRequiredService<McpCaller>().RunAsync(tool, McpCaller.WriteScope, true, c => work(sessions, c));
    }

    [McpServerTool(Name = "agent_started", Title = "Agent started work", Destructive = false)]
    [Description("Call when you, a coding agent, start work on one of the person's tasks, so Kept shows it as being worked on. Pass the GitHub issue or PR URL you work on: it finds its task only by an exact link, never by guessing. If no task is linked, the answer lists the person's open tasks: ask them which one (or whether to create one), then call again with work set to that task and issue set to the URL, and the link is kept. Calling again for the same repo and branch continues the same run.")]
    public static Task<string> AgentStarted(IServiceProvider services,
        [Description("The GitHub issue or PR URL you work on; or the Kept task's id or words from its title.")] string work,
        [Description("The repo: owner/repo, or its GitHub URL or git remote.")] string repo,
        [Description("The git branch you work on.")] string branch,
        [Description("When work names a task the person picked: the GitHub issue or PR URL to link to it.")] string? issue = null) =>
        Run(services, "agent_started", (s, c) => s.StartAsync(c, work, repo, branch, issue));

    [McpServerTool(Name = "agent_finished", Title = "Agent finished its part", Destructive = false)]
    [Description("Call when your part of the work is done (e.g. the PR is open). Kept shows the task as waiting for the person's review and tells them; it does not mark the task done, only the person does. Give the same repo and branch as agent_started.")]
    public static Task<string> AgentFinished(IServiceProvider services,
        [Description("What you did, in a sentence or two.")] string summary,
        [Description("The repo: owner/repo, or its GitHub URL or git remote.")] string? repo = null,
        [Description("The git branch.")] string? branch = null,
        [Description("The PR URL, if there is one.")] string? pull_request = null,
        [Description("Instead of repo and branch: the Kept task's id or words from its title.")] string? task = null) =>
        Run(services, "agent_finished", (s, c) => s.FinishAsync(c, repo, branch, task, summary, pull_request));
}
