# Connect your chatbot (MCP)

Kept is an MCP server at `https://<your Kept host>/mcp` (Streamable HTTP, stateless), so the chatbot people already use can read their plan, add work, check capacity and search. **My settings → My chatbot** shows the exact URL, has a button per chatbot (below), lets each person create and revoke personal access tokens, and lists the chatbots they approved. After a button is used, the page watches for the chatbot to sign in and says when it's connected.

- **Add to Claude** copies the URL and opens claude.ai's connector settings: paste it into **Add custom connector**, add it, then **Connect** and approve. Claude has no install link, so this is as close to one click as it gets. A connector added once on claude.ai also shows in the Claude desktop and mobile apps, so there's nothing extra to do on a phone; turn Kept on for a chat from its connectors menu.
- **Add to Cursor** and **Add to VS Code** open those apps' own install prompt with the URL filled in.

- **Claude Code for coding agents:** **My settings → My chatbot → Connect Claude Code** gives one command that connects Kept and sets up agent reporting on that machine. See [Coding agents report to Kept](claude-code-agents.md).
- **Claude Code, OAuth:** `claude mcp add --transport http kept https://<your Kept host>/mcp`, then run `/mcp` and authenticate. Claude Code registers itself (dynamic client registration); you sign in to Kept in the browser and approve on the consent page.
- **Claude Code, token:** create a token under **My settings → My chatbot** (or `POST /api/mcp/tokens {"name":"Claude Code"}` while signed in), then `claude mcp add --transport http kept https://<your Kept host>/mcp --header "Authorization: Bearer kept_pat_..."`.
- **claude.ai custom connector:** needs a public HTTPS URL. For a local Kept, use a tunnel (`cloudflared tunnel --url http://localhost:8080`, or ngrok) and set `ASPNETCORE_FORWARDEDHEADERS_ENABLED=true` (Compose: `KEPT_BEHIND_PROXY=true`) so the metadata URLs come out as https. In claude.ai, open **Settings → Connectors → Add custom connector** with `https://<tunnel>/mcp`; OAuth runs the same way.
- **Other clients** (Cursor, VS Code, ChatGPT developer mode): the same URL, with OAuth or a Bearer token header.
- **Metadata:** `/.well-known/oauth-protected-resource` and `/.well-known/oauth-authorization-server`.

`/mcp` accepts only bearer tokens, never the browser cookie. Work from a person's private accounts is left out of what the MCP endpoint returns to anyone else.

## Work that doesn't fit

When a manager adds a task for someone who is off or full for its whole time frame, `add_task` leaves it unplanned, says why ("Dana is off until Monday 4 January") and suggests the first date that works. The chatbot should ask the manager, then answer with `reply_to_task`: `plan_then` (the suggested date), `pick_date` (with `when`) or `give_to` (with `person`). `waiting_for_me` lists the ones still open.

The time frame is the target or the deadline when there is one, otherwise today or the current working week. Asking for `this_week` together with a later deadline means it should be done this week.

## Undo

When `add_task` or `reschedule` moves other work, the answer offers to put it back. `undo` takes back the person's latest change from the last 24 hours, or the latest one to a named `task`: a task just added is dropped, a moved one goes back, and so does everything it pushed aside. With `what=pushed_work` the task stays where it is now and only the work it pushed goes back.

Work moved by hand, pinned or started since stays, and the answer names what couldn't go back. Whoever made a change can undo it, and so can the person whose plan it is, with one exception: a task someone else gave them is answered with `reply_to_task`, not undone. A manager undoing a change on someone's plan doesn't see the titles of that person's own work.
