# Connect your tools

Work comes into Kept from the tools people already use. Each person connects their own accounts (calendar, mailbox, chat, docs, code) under **My settings → My connections**, after a consent screen that says exactly what Kept reads. Managers see who connected, never what Kept read. On a person's page an admin also sees each of their connected apps (including chatbots) with when it last synced and whether it is failing, and when they were last active in Kept; never the account, the error text or anything read through it. An admin sets up each OAuth app once and connects the org-level sources (CRM, shared inboxes, webhooks) under **Admin → Connector apps**. Settings open from the profile menu at the top right.

| Provider | What Kept reads | Who connects | Guide |
|---|---|---|---|
| Google Calendar and Gmail | Events; sender, subject and time of client threads; shared inboxes | Each person (several accounts each); an admin for shared inboxes | [google.md](google.md) |
| Slack | DMs and @mentions waiting for a reply, your reminders | Each person | [slack.md](slack.md) |
| GitHub | Issues and PRs assigned to you, review requests, @mentions | Each person, after an admin creates the GitHub App | [github.md](github.md) |
| Twenty CRM | Clients, account owners, tiers, open tasks | An admin, for the org | [twenty.md](twenty.md) |
| Confluence Cloud | Tasks assigned to you, @mentions, comments for you | Each person | [confluence.md](confluence.md) |
| Fireflies | Meetings' action items, for each person to accept; never transcripts or recordings | An admin, for the org | [fireflies.md](fireflies.md) |
| Inbound webhooks | What the sending system posts (a signup, a form) | An admin, per response policy | [webhooks.md](webhooks.md) |

All connectors are read-only: Kept never sends, posts, comments or changes anything in the source.

## Connector apps

The connector apps (the Google Cloud OAuth client, the Slack app, the Atlassian app and the GitHub App) are set up in the web app: **Admin → Connector apps → Apps to set up**. Each install registers its own apps, so tokens never leave it. Open an app's tile and Kept walks you through it: for Slack, one link opens Slack with Kept's settings already filled in; for GitHub, one click creates the app; for Google and Atlassian, numbered steps with direct links to each console page. Every value to paste (redirect URL, scopes, app name, Events request URL) is computed from the address Kept is reached at and has a copy button. Paste the client ID and secret(s), save, and **Check** confirms the app is ready. People can connect straight away, with no restart. The manual steps in each guide are the same flow, for reference. Secrets are encrypted at rest with the server's Data Protection keys and never shown again; leave a secret empty to keep the saved one.

The env vars in each guide (`GOOGLE_*`, `SLACK_*`, `ATLASSIAN_*`, or the Helm `google.*`, `slack.*`, `atlassian.*` values) are **optional overrides**. A field set in the environment wins over the saved one and shows as "Set by environment", read-only, in the web app. Redirect URIs are derived from the address Kept is reached at unless you set `*_REDIRECT_URI`.

## Background sync

The background runner syncs every connection; its settings are in [Configuration](../configuration.md#background-runner).

## Not ready to connect anything?

**My settings → My connections → Try with sample data** fills your own day with realistic sample email, meetings, Slack, GitHub and CRM clients, timed to your working hours. Sample sources are marked Sample everywhere, and one click removes them. When you connect a real tool, Kept offers to remove the matching sample source.
