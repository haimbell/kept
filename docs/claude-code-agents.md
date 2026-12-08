# Coding agents report to Kept (Claude Code)

When a coding agent works on one of your tasks, Kept shows it on the task card: **Agent working** (and when it was last heard from), **Agent idle** after 15 quiet minutes, and **Agent finished · review** with what it did and its pull request. Several agents can work at once, for example one in the backend repo and one in the frontend repo on the same task. They never stop each other or your own timer.

An agent never marks a task done. When its part is finished, you get a "Needs you" push, and you mark the task done in Kept after you review it.

## How it links, without guessing

- The agent tells Kept the GitHub issue or PR it works on. Kept finds the task whose GitHub source is that exact issue (`owner/repo#45`; a PR with the same number counts too). Work that came in from GitHub is already linked.
- If no task is linked, the agent asks you which task it is, or whether to create one. Once you pick a task, Kept keeps the link and finds it by itself next time.
- While the agent works, a hook sends Kept the repo and branch at most every 5 minutes. It never sends prompts or code.

## Set it up (once per machine)

1. **Connect Kept's MCP server** to Claude Code, if you haven't already: see [Connect your chatbot](chatbot-mcp.md).
2. **Create a token** under **My settings → My chatbot**, with **Add and change tasks** ticked. Kept shows it only once. Save it, readable only by you:
   ```sh
   mkdir -p ~/.config/kept && umask 077
   pbpaste > ~/.config/kept/agent-token          # or paste it into the file in an editor
   echo "https://<your Kept host>" > ~/.config/kept/url
   ```
   Instead of the files, you can set `KEPT_URL` and `KEPT_TOKEN_FILE` in your environment.
3. **Install the plugin** in Claude Code:
   ```
   /plugin install kept-agent --marketplace haimbell/kept
   ```
   On older Claude Code versions: `/plugin marketplace add haimbell/kept`, then `/plugin install kept-agent@kept`.

From the next session, the agent calls `agent_started` when it begins work on an issue and `agent_finished` when its part is done. Until the token and URL are in place, the plugin does nothing.

Every machine or cloud session that runs agents needs its own token file. Revoke a token under **My settings → My chatbot** at any time.

## The MCP tools

- `agent_started(work, repo, branch, issue?)`: `work` is the GitHub issue or PR URL, or a Kept task the person named. `issue` links that task to an issue. Calling it again for the same repo and branch continues the same run. A branch stays on one task until its run finishes.
- `agent_finished(summary, repo?, branch?, pull_request?, task?)`: the run is finished. The task waits for your review, and you get a push.
- `POST /api/agent-sessions/heartbeat` with `{ "repo", "branch" }` and `Authorization: Bearer <token>` (write access). Returns 204 when a run is open there and 404 when not. The plugin's hook calls it.
