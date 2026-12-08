<div align="center">

<img src="web/public/icons/icon-512.png" alt="Kept logo" width="96" height="96">

# Kept

**Plans people actually keep.** An open-source, self-hosted planner that turns the work arriving in your team's calendars, inboxes, chat, CRM and repositories into a realistic day.

[![CI](https://github.com/haimbell/kept/actions/workflows/ci.yml/badge.svg)](https://github.com/haimbell/kept/actions/workflows/ci.yml)
[![License: MIT](https://img.shields.io/badge/license-MIT-blue.svg)](LICENSE)
[![Image](https://img.shields.io/badge/image-ghcr.io%2Fhaimbell%2Fkept-6d28d9?logo=docker&logoColor=white)](https://github.com/haimbell/kept/pkgs/container/kept)

[Quick start](#quick-start) · [Integrations](#integrations) · [Deploy](#deploy) · [Docs](docs/README.md) · [Roadmap](https://github.com/haimbell/kept/issues/42)

<img src="docs/screenshots/today-desktop.png" alt="Kept's Today view: what needs you before it fits, the planned day with meetings, constants and tasks on the left, and incoming work from your tools on the right" width="900">

</div>

## Why Kept

- **Work comes to it.** Kept reads the tools your team already uses (Google Calendar and Gmail, Slack, GitHub, Twenty CRM, Confluence, webhooks) and finds what is waiting on each person. Nobody retypes a to-do list.
- **A plan, not a pile.** Each person gets a day planned inside their working hours, around meetings and the things they always make room for. When something new arrives, Kept replans and says what it moved and why.
- **Exceptions, not noise.** Client tiers from the CRM and response policies decide what must happen today; everything else waits its turn. Slippage shows up early instead of at the deadline.
- **Use it from your chatbot.** Kept is an MCP server, so people can ask Claude, ChatGPT or any MCP client what's next, add work or check capacity.
- **Yours to run.** MIT-licensed, self-hosted, read-only connectors, bring-your-own AI key (or none).

## Features

| | |
|---|---|
| <img src="docs/screenshots/today-task-desktop.png" alt="An item's details panel beside the day: Start, Done and Move, its start and length, a pin, and who it is assigned to" width="440"> | **Today, Day and Week.** Drag to move, resize to change length, Undo. Pin a block to keep it in place. Click any item for its details: the live content from its source (read when you open it, not stored), the client, links and people. |
| <img src="docs/screenshots/today-week-desktop.png" alt="Week view: five days planned, with load bars per day and a Replan week button" width="440"> | **Replan that explains itself.** Week mode shows each day's load against your hours. **Replan week** moves what no longer fits and lists what it did. Routines (weekly or monthly work with a due day) land on your next working day. |
| <img src="docs/screenshots/work-desktop.png" alt="All work: every task as a table by status, with saved filters (Everything open, Overdue, Waiting on someone, Agents working), search, and columns for who's on it, planned for, due and source" width="440"> | **All work, in one table.** Everything you have by status: who's on it (you or your coding agent), when it's planned, when it's due, where it came from. Saved filters, search and sort; a row opens the same details as on Today. |
| <img src="docs/screenshots/settings-connections-desktop.png" alt="My connections: Try with sample data, MCP chatbots, and connected Google Calendar, Gmail, Confluence, GitHub and Slack" width="440"> | **Connect in minutes, or try it first.** Each person connects their own accounts after a consent screen that says what Kept reads. **Try with sample data** fills your own day with realistic sample work before you connect anything. |

Also included:

- **Morning message** when your working day starts: what changed since you last looked, or when your first block is.
- **Check-ins** about your own planned blocks ("starting now?", "done?", "running over?") by web push or Slack DM; answering updates the plan.
- **Needs you:** work to claim or accept and commitments at risk, in one strip on Today.
- **Work someone gives you** waits for your reply (accept, pick a time, or can't by then with a reason), with one gentle, bundled reminder at a pace your manager sets; managers see what is still waiting. Until then its time is held, drawn dashed as "waiting for you". See [notifications](docs/notifications.md).
- **Teams:** managers see their team's week and load against capacity targets; admins set response policies per client tier, starting from shipped templates.
- **Public holidays** per country, so nobody adds them to their own calendar: Kept plans around them and counts people as away. An admin unticks the days the company works.
- **Live:** open pages follow changes as they happen, with no reload.
- **Optional AI** with your own key (Anthropic, OpenAI, Gemini, Grok, or any OpenAI-compatible endpoint such as Ollama) for triage, estimates and search, with per-feature metering and budgets.
- **English and Hebrew**, with a full right-to-left layout. Installable as a PWA.

## Quick start

You need Docker with Compose.

```sh
git clone https://github.com/haimbell/kept.git && cd kept/deploy/compose
cp .env.example .env            # then set POSTGRES_PASSWORD in .env
docker compose up -d --build    # or set KEPT_IMAGE=ghcr.io/haimbell/kept:main in .env to skip the build
```

Open http://localhost:8080. First-run setup creates your organisation (or a solo space) and its admin, then walks you through your hours, connections, an AI key (optional) and your chatbot.

**Try with sample data:** from the profile menu, open **My settings → My connections** and click **Try with sample data**. Kept fills your day with realistic sample email, meetings, Slack, GitHub and CRM clients, timed to your working hours; more arrives through the day. One click removes it.

## Integrations

All connectors are read-only. An admin registers the connector apps (Google, Slack, Atlassian, GitHub) from inside Kept, with every URL and scope filled in; no restart needed.

| Provider | What Kept reads | Who connects |
|---|---|---|
| [Google Calendar and Gmail](docs/connectors/google.md) | Events; sender, subject and time of threads from clients; shared inboxes. Several accounts per person; private accounts show to others only as busy. | Each person; an admin for shared inboxes |
| [Slack](docs/connectors/slack.md) | DMs and @mentions waiting for your reply, your reminders. Optional bot for check-in DMs. | Each person |
| [GitHub](docs/connectors/github.md) | Issues and PRs assigned to you, review requests, @mentions. | Each person, after an admin creates the GitHub App in one click |
| [Twenty CRM](docs/connectors/twenty.md) | Clients, account owners, client tiers, open tasks and support tickets. Changes arrive by webhook as they happen. | An admin, for the org |
| [Confluence Cloud](docs/connectors/confluence.md) | Tasks assigned to you, @mentions, comments for you. | Each person |
| [Fireflies](docs/connectors/fireflies.md) | Meetings' action items, for each person to accept. Never transcripts or recordings. | An admin, for the org |
| [Inbound webhooks](docs/connectors/webhooks.md) | Whatever your system posts: a signup, a form. Signed with a shared secret. | An admin, per response policy |
| [MCP chatbots](docs/chatbot-mcp.md) | Not a source: Claude, ChatGPT, Cursor and other MCP clients use Kept at `/mcp`. | Each person |

## Deploy

Images are published to `ghcr.io/haimbell/kept` (`:main` follows main; release tags publish `:1.2.3` and `:latest`).

**Docker Compose** bundles PostgreSQL with pgvector. Put it behind a TLS proxy for web push and the claude.ai connector. [Compose guide](docs/deploy/compose.md)

**Kubernetes (Helm)** with your own PostgreSQL, ingress and TLS:

```sh
helm install kept deploy/helm/kept \
  --set postgres.enabled=false --set externalDatabase.existingSecret=kept-db \
  --set ingress.enabled=true --set ingress.host=kept.example.com
```

[Helm guide](docs/deploy/kubernetes.md) · [Configuration](docs/configuration.md) · [Single sign-on (OIDC)](docs/sso.md)

## Privacy and security

- **Read-only.** Kept never sends, posts, comments or changes anything in the tools it reads.
- **Managers see who connected and their people's tasks by title, never what Kept read behind them.** A manager can change a task's priority (horizon and rank) and Kept tells the person; meetings stay busy, since they hold other people's time. Items from a private account show to others only as busy time, and are left out of their search and chatbot answers.
- **Live content isn't stored.** When you open an item, its source content is fetched for you and not kept; Kept stores the link, sender, time and a line of up to 280 characters.
- **Your keys stay on your install.** The OAuth apps are your own; tokens and secrets are encrypted at rest. AI is optional, and one switch keeps work text out of AI prompts.

To report a vulnerability, see [SECURITY.md](SECURITY.md).

## Status and roadmap

Kept is in **beta**. Planning, the connectors above, notifications and the MCP endpoint work end to end, but expect rough edges and breaking changes between releases. Not supported yet: Microsoft 365, Jira, GitHub Enterprise Server and Confluence Data Center/Server. Work toward the beta release is tracked in [#42](https://github.com/haimbell/kept/issues/42).

Built with .NET 11 (ASP.NET Core, EF Core), Vue 3 and PostgreSQL with pgvector.

## Contributing

Bug reports, ideas and pull requests are welcome. Start with [CONTRIBUTING.md](CONTRIBUTING.md) for the dev setup, tests and pull request flow, and [docs/development.md](docs/development.md) for the code layout.

## License

[MIT](LICENSE)
