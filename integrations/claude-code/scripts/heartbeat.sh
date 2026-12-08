#!/bin/sh
# Tells Kept the agent in this repo and branch is still at it. Sends only the repo and branch, at most every 5 minutes,
# and never fails the session: no Kept set up, no git repo, Kept unreachable or no run open there all end quietly.
cat >/dev/null
. "$(dirname "$0")/kept-config.sh"
kept_ready || exit 0
[ -n "$CLAUDE_PROJECT_DIR" ] && cd "$CLAUDE_PROJECT_DIR" 2>/dev/null
remote=$(git config --get remote.origin.url 2>/dev/null) || exit 0
branch=$(git rev-parse --abbrev-ref HEAD 2>/dev/null) || exit 0
[ "$branch" = "HEAD" ] && exit 0

stamp="${TMPDIR:-/tmp}/kept-heartbeat-$(printf '%s %s' "$remote" "$branch" | cksum | cut -d' ' -f1)"
if [ -f "$stamp" ] && [ -z "$(find "$stamp" -mmin +5 2>/dev/null)" ]; then
  exit 0
fi
touch "$stamp"

esc() { printf '%s' "$1" | sed 's/\\/\\\\/g; s/"/\\"/g'; }
# The token goes in on stdin, not the command line, so other processes can't read it.
printf 'Authorization: Bearer %s\n' "$(cat "$kept_token_file")" | curl -s -m 5 -o /dev/null -H @- \
  -H 'Content-Type: application/json' -X POST "$kept_url/api/agent-sessions/heartbeat" \
  --data "{\"repo\":\"$(esc "$remote")\",\"branch\":\"$(esc "$branch")\"}" || true
exit 0
