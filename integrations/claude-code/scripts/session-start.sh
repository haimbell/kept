#!/bin/sh
# Tells the agent, at the start of each session, how to report its work to Kept. Prints nothing until Kept is set up here.
cat >/dev/null
. "$(dirname "$0")/kept-config.sh"
kept_ready || exit 0
cat <<'TEXT'
This machine reports coding work to Kept (the person's work planner) through Kept's MCP tools:
- When you start working on a GitHub issue or PR (or a Kept task the person names), call agent_started with the issue or PR URL, the repo (owner/repo) and the current git branch.
- If agent_started says no Kept task is linked to it, ask the person which of their tasks it is, or whether to create one. Never guess.
- When your part is done (for example, the PR is open), call agent_finished with a one-line summary and the PR URL.
- Never mark Kept tasks done (update_status done): only the person does, after reviewing your work.
TEXT
