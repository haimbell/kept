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
