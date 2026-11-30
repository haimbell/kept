# Kept

Plans people actually keep.

Kept is an open-source, self-hosted, agent-first time and commitment planner for organisations and solo users: people talk to it through the chatbot they already use, goals become planned time, commitments are explicit, and slippage is never silent.

- **Stack:** C# (.NET 11, ASP.NET Core, EF Core), Vue 3, PostgreSQL with pgvector
- **Plan:** https://claude.ai/artifact/Mku4A6VfwuXBAqMdkT4WaW
- **Screens:** https://claude.ai/artifact/STcqob8rCbmCY1H974VpVR

Status: milestone M0 (foundations).

## Run it

```sh
cd deploy/compose
cp .env.example .env   # set POSTGRES_PASSWORD
docker compose up -d --build
```

Open http://localhost:8080 and the first-run setup creates your organisation (or solo space) and its admin.

### Single sign-on

Any OpenID Connect provider works (Google, Microsoft Entra, Keycloak, Authentik, …). Register Kept as a web app with redirect URI `https://<your Kept host>/signin-oidc`, then set the `OIDC_*` values in `.env` (compose) or `oidc.*` in Helm values.

- An existing user signs in when the provider reports the same, **verified** email; the login is then linked to that user.
- Unknown users are refused unless auto-provisioning is on (`OIDC_AUTO_PROVISION` / `oidc.autoProvision`), which creates them as members, optionally only for one email domain.
- Behind a TLS-terminating reverse proxy, set `KEPT_BEHIND_PROXY=true` (the Helm chart does this for you) so redirect URIs use https.

### Kubernetes (Helm)

```sh
helm install kept deploy/helm/kept --set postgres.password=<password>
kubectl port-forward svc/kept 8080:80
```

The bundled Postgres is for trying Kept out. In production, set `postgres.enabled=false` and `externalDatabase.existingSecret` (a Secret holding the connection string), and enable `ingress`. See [values.yaml](deploy/helm/kept/values.yaml).

Images are published to `ghcr.io/haimbell/kept`: `:main` follows main, and release tags `v1.2.3` publish `:1.2.3` and `:latest`.

### Logs

Kept logs to stdout with [Serilog](https://serilog.net): one line per request (method, path without the query string, status, time, org and user) plus what the app and its background jobs report (with the job key, org and source connection). Request bodies, headers, query strings and tokens are never logged. JSON lines carry the trace and span ids (`@tr`, `@sp`).

| | Compose (`.env`) | Helm | Any install (env) |
|---|---|---|---|
| Format: `json` (compact JSON, one event per line, for a log shipper) or `text` | `KEPT_LOG_FORMAT` (default `text`) | `logging.format` (default `json`) | `Logging__Format` |
| Minimum level: `Verbose`, `Debug`, `Information`, `Warning`, `Error`, `Fatal` | `KEPT_LOG_LEVEL` | `logging.level` | `Serilog__MinimumLevel__Default` |

Everything else is plain [Serilog configuration](https://github.com/serilog/serilog-settings-configuration) under `Serilog`, set by env or a mounted `appsettings.Production.json`: a per-category level (`Serilog__MinimumLevel__Override__Microsoft.EntityFrameworkCore.Database.Command=Information` logs every SQL command) or another sink from the image (such as `File`), with no code change. The defaults are in [appsettings.json](src/Kept.Api/appsettings.json).

## Connect your tools

Work comes into Kept from the tools people already use. Each person connects their own accounts (calendar, mailbox, chat, docs) under **Settings → Connections**, after a consent screen that says exactly what Kept reads. Managers see who connected, never what Kept read. An admin sets up each OAuth app once and connects the org-level sources (CRM, shared inboxes, webhooks).

**Connector apps** (the Google Cloud OAuth client, the Slack app, the Atlassian app and the GitHub App) are set up in the web app: **Settings → Connections → Apps to set up**. Each install registers its own apps, so tokens never leave it. Open an app's tile and Kept walks you through it: for Slack, one link opens Slack with Kept's settings already filled in; for GitHub, one click creates the app; for Google and Atlassian, numbered steps with direct links to each console page. Every value to paste (redirect URL, scopes, app name, Events request URL) is computed from the address Kept is reached at and has a copy button. Paste the client ID and secret(s), save, and **Check** confirms the app is ready. People can connect straight away, with no restart. The manual steps below are the same flow, for reference. Secrets are encrypted at rest with the server's Data Protection keys and never shown again; leave a secret empty to keep the saved one.

The env vars below (`GOOGLE_*`, `SLACK_*`, `ATLASSIAN_*`, or the Helm `google.*`, `slack.*`, `atlassian.*` values) are **optional overrides**. A field set in the environment wins over the saved one and shows as "Set by environment", read-only, in the web app. Redirect URIs are derived from the address Kept is reached at unless you set `*_REDIRECT_URI`.

The background runner syncs every connection: `Sources__RunnerEnabled` (default `true`), `Sources__PollSeconds` (30), `Sources__SyncIntervalMinutes` (5), `Sources__PolicyTickSeconds` (60) and `Sources__MailLookbackDays` (14). Its lease lives in the `job_leases` table and is taken with `FOR UPDATE SKIP LOCKED`, so it is safe across replicas.

### Google

Google Calendar and Gmail; each person connects their own, and may connect several Google accounts (a work and a personal one). Each account gets a label (Work or Personal, guessed from the address and editable) and a **Private** switch, on by default for gmail.com: what Kept finds through a private account is shown to anyone but its owner only as busy time, never searchable by them, and its response policies tell nobody else.

**Settings → Connections → Apps to set up → Google Cloud OAuth client** walks you through this in about five minutes, with a direct link for each step and the redirect URI to copy. The manual steps, for reference:

1. In the Google Cloud console, create or pick a project (https://console.cloud.google.com/projectcreate).
2. Under **APIs & Services → Library**, enable the **Google Calendar API** (https://console.cloud.google.com/apis/library/calendar-json.googleapis.com) and the **Gmail API** (https://console.cloud.google.com/apis/library/gmail.googleapis.com).
3. Set up the **OAuth consent screen**:
   - User type **Internal** for a Workspace org: only your Workspace accounts can connect, Google reviews nothing, and grants last. A personal @gmail.com account can't connect to an Internal app.
   - User type **External**, left in **Testing**: any account you add under **Test users** can connect, work or personal. Google ends a Testing app's grants every 7 days (the refresh token fails with `invalid_grant`); Kept then shows **Reconnect** on that account, in Connections and in Today's sources, until the person signs in again.
   - Add the scopes `openid`, `email`, `https://www.googleapis.com/auth/calendar.events.readonly` and `https://www.googleapis.com/auth/gmail.readonly`.
   - `gmail.readonly` is a *restricted* scope: an External app in production needs Google's verification. Internal apps don't.
4. Under **Credentials → Create credentials → OAuth client ID** (https://console.cloud.google.com/apis/credentials/oauthclient), choose **Web application** and add the authorised redirect URI `https://<your Kept host>/api/connections/google/callback` (for local use, also `http://localhost:8080/api/connections/google/callback`).
5. In Kept, open **Settings → Connections → Apps to set up → Google Cloud OAuth client** and paste the client ID and secret. Or, as an override, set them on the server:
   - Compose: `GOOGLE_CLIENT_ID`, `GOOGLE_CLIENT_SECRET` and, when the public URL differs from what Kept sees, `GOOGLE_REDIRECT_URI` in `.env`.
   - Helm: `google.clientId`, either `google.clientSecret` or `google.existingSecret` plus `google.key`, and `google.redirectUri`.
   - Anything else: `Google__ClientId`, `Google__ClientSecret`, `Google__RedirectUri`.
   - Behind a TLS proxy, set `KEPT_BEHIND_PROXY=true` so the redirect URI uses https.
6. People connect from **Settings → Connections**: Google Calendar directly, Gmail after its consent screen. An admin connects a shared inbox (support@…) from the Company section.

Kept reads Gmail with `format=metadata` and only fetches threads from known clients and the senders a policy names. Disconnecting Gmail deletes the stored token but does not revoke the Google grant, because that would also drop the calendar grant.

### Twenty

The CRM: clients, account owners and the client tier. Org-level; an admin connects it.

1. In Twenty, go to **Settings → APIs & Webhooks → Create API key**.
2. In Kept, open **Settings → Connector apps → Company (admin) → Twenty CRM** (its panel links to Twenty's API settings), enter the workspace address (`https://api.twenty.com` or your self-hosted URL) and the API key. If Kept reaches Twenty at a different address than people do (an in-cluster service such as `http://twenty-server.twenty.svc.cluster.local:3000`), put that in the workspace address and the public URL in **Link address**: Kept calls the API at the first, and every link to a Twenty record opens at the second. The tier field is optional: leave it empty and Kept looks for a likely one (`tier`, `clientTier`, `segment`…); with none, every client counts the same until you mark some as Key in **Settings → Clients**.
   - Or call `PUT /api/connections/twenty {baseUrl, apiKey, linkUrl?, tierField?, tierMap?}`. `tierMap` is optional (`{"KEY_ACCOUNT": "Key account"}`); values missing from it fall back to the domain rules in **Settings → Clients**.
3. Kept syncs the clients in the background: right after connecting, then every `Sources__CrmSyncIntervalMinutes` (30 by default). It keeps a small local client→tier cache so ranking never waits on the CRM; **Sync now** in Clients or Connections runs it at once.
4. Account owners are matched to Kept users by the Twenty workspace member's email.

### Slack

Each person connects their own Slack (read-only user token). Kept picks up DMs and @mentions waiting for their reply, and their own reminders; a reply in Slack suggests done. Optionally, the app's **Kept bot** (bot scopes `chat:write` and `im:write` only) DMs each person the check-ins and alerts they chose to get in Slack; Kept still reads only with each person's own token, and never posts in channels or as anyone.

**Settings → Connections → Apps to set up → Slack app** has a link that opens Slack's "Create New App → From a manifest" with Kept's manifest already filled in (your redirect URL and the exact user scopes): pick the workspace, click **Create**, and paste the three credentials back into Kept. About two minutes. The generated manifest leaves out the Events API block, because Slack checks the request URL while it creates the app and Kept can only answer once the signing secret is saved; a later step adds it, with the URL and events to copy. The manual steps, for reference:

1. https://api.slack.com/apps → **Create New App** → **From a manifest** → pick the workspace → paste this, with your host:

```yaml
display_information:
  name: Kept
  description: Finds the Slack messages waiting on you and plans them into your day. Read-only.
  background_color: "#1f2a44"
features: {}
oauth_config:
  redirect_urls:
    - https://kept.example.com/api/connections/slack/callback
    - http://localhost:8080/api/connections/slack/callback
  scopes:
    user:
      - search:read
      - channels:read
      - groups:read
      - im:read
      - mpim:read
      - channels:history
      - groups:history
      - im:history
      - mpim:history
      - users:read
      - usergroups:read
      - reminders:read
settings:
  event_subscriptions:
    request_url: https://kept.example.com/api/hooks/slack/events
    user_events:
      - message.im
      - message.mpim
      - message.channels
      - message.groups
  org_deploy_enabled: false
  socket_mode_enabled: false
  token_rotation_enabled: false
```

   - Without the Events API (Kept not reachable from the internet), delete the `event_subscriptions` block; polling alone works.
   - Slack verifies the request URL when you save it, so Kept must already be running with the signing secret.
   - Token rotation may be turned on; Kept refreshes with the refresh token (not tested against real Slack).
2. **Basic Information** → copy Client ID, Client Secret, Signing Secret into **Settings → Connections → Apps to set up → Slack app** in Kept and save (before Slack verifies the Events request URL).
3. **Install App**: people connect from Kept; a workspace that requires admin approval for apps must approve "Kept" once.
   - Optional, for check-ins and alerts as Slack DMs: the manifest adds a bot with `chat:write` and `im:write` only (its Messages tab is read-only, so nobody writes to it). **Install App → Install to Workspace**, then copy the **Bot User OAuth Token** (`xoxb-…`) from **OAuth & Permissions** into the Slack app's **Bot token** field in Kept. Kept checks it with Slack before saving.
   - The answer buttons need Slack to reach Kept: **Interactivity & Shortcuts** → on, Request URL `https://<your host>/api/hooks/slack/interactivity` (the generated manifest includes it when Kept is on a public https address). Clicks are verified with the signing secret, and count only for the person the check-in is for. Without a public https address, DMs carry a link to answer in Kept instead of buttons; Settings shows this.
4. Optional env var overrides (they win over the saved app):
   - `Slack__ClientId`, `Slack__ClientSecret`, `Slack__SigningSecret` (Events and the buttons), optional `Slack__BotToken` (DMs), `Slack__PublicUrl` (the https address Slack and people reach Kept at, for links and buttons in DMs; default: where the admin saved the app from), `Slack__RedirectUri`, `Slack__MaxWaitSeconds` (30), `Slack__LookbackDays` (7, first sync).
   - Compose: `SLACK_CLIENT_ID`, `SLACK_CLIENT_SECRET`, `SLACK_SIGNING_SECRET`, `SLACK_BOT_TOKEN`, `SLACK_PUBLIC_URL`, `SLACK_REDIRECT_URI` in `.env`.
   - Helm: `slack.clientId`, `slack.clientSecret`, `slack.signingSecret` (or `slack.existingSecret` + `clientSecretKey`/`signingSecretKey`), `slack.redirectUri`.
   - Behind TLS, `KEPT_BEHIND_PROXY=true` as for Google.
- **Rate-limit caveat**: Slack's May 2025 change limits `conversations.history`/`replies` to 1 req/min for *commercially distributed non-Marketplace* apps. A self-hosted org's own app installed in its own workspace is an internal app and keeps Tier 3. Distributing one Kept app across workspaces would hit this.

### Confluence

Each person connects their own Atlassian account (Confluence Cloud, read-only). Kept picks up open action items assigned to them, @mentions and comments addressed to them; ticking the task or replying suggests done. Review requests and Data Center/Server are not supported yet.

**Settings → Connections → Apps to set up → Atlassian app** walks you through this, with a link to the developer console and the callback URL and scopes to copy. The manual steps, for reference:

1. Go to https://developer.atlassian.com/console/myapps/ and sign in with an Atlassian account that can admin the app (any account works; the app is not tied to one site).
2. **Create**, then **OAuth 2.0 integration**. Name it "Kept" and accept the terms.
3. **Permissions**:
   - Next to **User identity API**, click **Add**, then **Configure**, then **Edit scopes**. Tick `read:me`.
   - Next to **Confluence API**, click **Add**, then **Configure**. Open the **Granular scopes** tab and tick exactly these:
     - `read:page:confluence`
     - `read:blogpost:confluence`
     - `read:comment:confluence`
     - `read:task:confluence`
     - `read:user:confluence`
     - `read:space:confluence`
     - `read:content-details:confluence`
     - `search:confluence`
   - Tick nothing that writes. `offline_access` is not in the console: Kept asks for it in the authorize URL, and that is how refresh tokens are issued.
4. **Authorization**, then OAuth 2.0 (3LO), then **Configure**. Set the **Callback URL** to:
   - `https://<your-kept-host>/api/connections/confluence/callback`
   - For local use, add a second app or swap in `http://localhost:8080/api/connections/confluence/callback` (the console allows one callback URL per app; register the public one in production).
5. **Settings**: copy the **Client ID** and **Secret** into **Settings → Connections → Apps to set up → Atlassian app** in Kept and save.
6. **Distribution**: while the app is "Not sharing", only the app owner's account can consent. For a team, open Distribution, then **Edit**. Choose **Sharing**, fill in the vendor and privacy fields, and answer "Does your app store personal data?" with **Yes** (Kept stores account id, name, email, titles and snippets). Save.
7. Optional env var overrides (they win over the saved app):
   - `Atlassian__ClientId`, `Atlassian__ClientSecret`, and optionally `Atlassian__RedirectUri` when the public URL differs from what Kept sees. `Atlassian__MaxRetryWaitSeconds` (default 30) is the longest one 429 is waited out inside a sync.
   - Compose: `ATLASSIAN_CLIENT_ID`, `ATLASSIAN_CLIENT_SECRET` and `ATLASSIAN_REDIRECT_URI` in `.env`.
   - Helm: `atlassian.clientId`, then either `atlassian.clientSecret` or `atlassian.existingSecret` plus `atlassian.key` (default `atlassian-client-secret`), then `atlassian.redirectUri`.
   - Behind a TLS proxy, set `KEPT_BEHIND_PROXY=true` so the callback URL uses https.

### GitHub

Each person connects their own GitHub identity (read-only). Kept picks up issues and pull requests assigned to them, review requests for them and @mentions in issues, pull requests and comments; a close, a merge or a submitted review suggests done. Setup is one click plus picking repositories:

1. In Kept, open **Settings → Connections → Connector apps → GitHub App** and click **Create the GitHub app**. (Straight URL: `https://<your Kept host>/api/connector-apps/github/manifest/start`, or add `?org=<github-org>` so a GitHub organisation owns the app.)
2. GitHub opens with everything filled in from Kept's manifest: a private app named "Kept (<your org>)", read-only permissions (issues, pull requests, metadata), the events Kept uses, and Kept's webhook and callback URLs. Confirm the name and click **Create GitHub App**.
3. GitHub hands the app back to Kept (its id, client ID and secret, webhook secret and private key are stored encrypted, never shown) and opens **Install**: pick the repositories, or the whole organisation. Kept comes back to **Settings → Connections**.
4. People connect from **Settings → Connections → GitHub**, after the consent screen. That is GitHub's user authorization for the app: Kept learns their login, to match assignees, reviewers and mentions, and keeps their user token (encrypted) to poll.

- **Add another**: install the app on another organisation or more repositories from the GitHub App card (or `https://github.com/apps/<slug>/installations/new`). Kept tracks installations from GitHub's installation webhooks and by listing them with the app's JWT (`POST /api/connector-apps/github/installations/refresh`), and shows "2 orgs, 14 repos".
- **Webhooks need a public URL.** GitHub can't deliver to localhost or a private address, so the manifest leaves the webhook out there and Kept polls each person's GitHub every sync (`Sources__SyncIntervalMinutes`) with their own token instead. Set `GitHub__PublicUrl` (Compose: `GITHUB_PUBLIC_URL`, e.g. `https://kept.example.com`) when Kept sees a different address from the one GitHub and browsers reach. Behind a TLS proxy, set `KEPT_BEHIND_PROXY=true`.
- Kept reads only what the app is installed on and the person can see, stores only the link, the sender, the time and a line of up to 280 characters, and never comments, reviews, closes or merges. Disconnecting revokes the person's authorization on GitHub. Removing the GitHub App in Kept forgets it; delete the app on GitHub too (Settings → Developer settings → GitHub Apps).
- Optional env var overrides (they win over the app created here): `GitHub__AppId`, `GitHub__Slug`, `GitHub__ClientId`, `GitHub__ClientSecret`, `GitHub__WebhookSecret`, `GitHub__PrivateKey`, plus `GitHub__RedirectUri` and `GitHub__MaxSearchPages` (4).
- Not yet: team review requests (only requests to the person themselves) and GitHub Enterprise Server.

## Notifications

Kept sends Web Push to phones and computers: **My settings → Notifications** turns it on for a device (the browser asks for permission on that click), picks what to send and lists the devices, with **Send a test**. Kept can be installed as an app (it is a PWA: the browser's Install, or Add to Home Screen on a phone).

- **Act now**: a key client's task with a short target, an escalation step, a target passed or at risk, a mission nobody claimed. **Needs you**: what Today's "need you" strip lists, a mission to claim, a task to accept, a missed commitment. A burst becomes one push, and a click opens Today on the item. Work that was only added or changed is never pushed: it shows in Kept and in the morning message.
- **Tasks someone gives you** wait for your reply: **Accept** (at the time Kept proposes), **Pick a time**, or **Can't by then** with a reason (your manager sees it; the task goes back to whoever gave it). Any reply clears it; opening the push or the task is logged as *seen*, a signal only. Meanwhile its time is **held tentatively**: Kept plans it like any task, so the time and any risk to its due date show, but Today and Week draw it dashed and "waiting for you". Accept makes it firm where it is, Pick a time moves it to when you'll do it (it must end before the task is needed), and Can't by then frees the time. Urgent work (an Act now) is placed firm at once. Until then Kept reminds you with one gentle, bundled push ("A few things are waiting for you"), each replacing the last, never more often than every 15 minutes, only in working hours and never on leave; urgent work keeps using Act now. How often, and whether also when one of your blocks ends and by Slack DM, is your **reminder level**: Kept ships Gentle (every 3 hours), Firm (hourly and at block end, the default) and Relentless (every 30 minutes, at block end, and on Slack). Admins edit the levels and pick the default in **Admin → Reminders**; a manager sets each person's level on their page. Managers see on Team what is waiting for each person, for how long, how many reminders went out and whether they have seen it, and the "can't by then" reasons; people never see their own level. A push about one task has **Accept** and **Pick a time** buttons where the browser shows them (Accept takes it at its planned time, with a single-use token as for check-ins). Through MCP: `waiting_for_me` and `reply_to_task`.
- **Morning message**: when each person's working day starts (their time zone and working days, not on leave), one message, also shown once at the top of Today: only what changed since they last looked at Today or got their last morning message ("Since yesterday: Acme renewal moved to 14:00 · 2 new from Gmail · Globex reply due 16:00", three at most and "and N more"), else "Good morning — your first block is at 09:30 (Acme renewal prep)." or "nothing planned yet today". No AI; one per person per day.
- **Check-ins**: questions about each person's own planned task blocks (never constants or meetings), while they are working: at a block's start "Acme renewal prep — starting now?" (**Start** / **In 15 min** / **Skip today**); at its planned end, if they started it and it's still running, "Done with Acme renewal prep?" (**Done** / **Need 30 more** / **Move to later**); and when a started block runs five minutes past its end while the next block is due, "Running over — push Globex reply to 11:25?" (**Yes** / **Pick another time**, which opens Kept). At most one is pending: a newer one replaces it, and one that stopped being true (started or finished in Kept) closes by itself. Answers run the task panel's own actions (start, done, not done, move), so the plan and the task's history change exactly as they would there, and Start and Done record the actual time. Each check-in carries a single-use token that works only until it expires (an hour or two); only its hash is stored. Browsers show two or three buttons; iPhone and iPad show none, and a tap opens Kept on the task. On by default; **Check-ins** in My settings → Notifications turns them off.
- **Where they go**: push, a Slack DM from the Kept bot, or both (My settings → Notifications), for every kind. Slack needs the bot (see [Slack](#slack)) and the person's own Slack connection; until both are there, everything comes by push.
- **Quiet hours**: outside each person's working hours (their time zone and working days) and while on leave, pushes wait and arrive together when the day starts. A policy can let its Act now through (**Act now may notify outside working hours** in the policy editor).
- **HTTPS is required.** Browsers only allow push in a secure context: `https://`, or `http://localhost` for development. On iPhone and iPad it works only for Kept added to the Home Screen, from iOS/iPadOS 16.4.
- **Self-hosted, no account anywhere.** The install generates its VAPID key pair on first use and keeps it in the database, the private key encrypted with the Data Protection keys. Messages go straight to each browser's own push service (Google, Mozilla, Apple…), encrypted end to end; they see only ciphertext. Optional: `Push__Subject` (Compose `PUSH_SUBJECT`, Helm `push.subject`), the contact push services may use about the install, `mailto:` or an https URL; the default is the first admin's email. Restoring a database restores the keys; losing them means every device turns notifications on again.
- Tuning: `Push__TickSeconds` (15), `Push__DebounceSeconds` (20, how long a burst settles), `Push__MaxWaitSeconds` (120), `Push__LookbackHours` (24). The notify job runs on the same `job_leases` runner as sync.

## Connect your chatbot

Kept is an MCP server at `https://<your Kept host>/mcp` (Streamable HTTP, stateless). **Settings → Connect your chatbot** shows the exact URL, lets each person create and revoke personal access tokens, and lists the chatbots they approved.

- **Claude Code, OAuth:** `claude mcp add --transport http kept https://<your Kept host>/mcp`, then run `/mcp` and authenticate. Claude Code registers itself (dynamic client registration); you sign in to Kept in the browser and approve on the consent page.
- **Claude Code, token:** create a token under **Settings → Connect your chatbot** (or `POST /api/mcp/tokens {"name":"Claude Code"}` while signed in), then `claude mcp add --transport http kept https://<your Kept host>/mcp --header "Authorization: Bearer kept_pat_..."`.
- **claude.ai custom connector:** needs a public HTTPS URL. For a local Kept, use a tunnel (`cloudflared tunnel --url http://localhost:8080`, or ngrok) and set `ASPNETCORE_FORWARDEDHEADERS_ENABLED=true` so the metadata URLs come out as https. In claude.ai, open **Settings → Connectors → Add custom connector** with `https://<tunnel>/mcp`; OAuth runs the same way.
- **Other clients** (Cursor, VS Code, ChatGPT developer mode): the same URL, with OAuth or a Bearer token header.
- **Metadata:** `/.well-known/oauth-protected-resource` and `/.well-known/oauth-authorization-server`.

`/mcp` accepts only bearer tokens, never the browser cookie.

## AI providers

Kept plans with rules alone; AI is optional and bring-your-own-key. An admin adds providers under **Settings → AI spend → Providers**: Anthropic, OpenAI, xAI Grok, Google Gemini, or any OpenAI-compatible endpoint (for example a local Ollama at `http://ollama:11434/v1`), and picks which features each one serves (intake triage, needs-reply check, recap, estimate hints, search embeddings, goal breakdown, push messages, speech). **Test key** lists the vendor's models and the one picked becomes that provider's default; Grok and Gemini are OpenAI-compatible endpoints filled in for you. Search embeddings need an embedding model, so they're off for a new provider until an admin turns them on with one.

- Every call is metered and shown on the AI spend screen by feature, person and model.
- Budgets: a monthly budget, an optional per-person budget, an alert at a chosen percentage, and what happens at 100% (alert only, a cheaper model, or pause non-essential features; planning and reply checks keep working).
- **Keep work text out of AI prompts** turns off AI for anything that would send work text; intake then falls back to its rules.
- With an embedding provider, search also matches by meaning; `POST /api/search/reindex` (admin) rebuilds the index.

## Develop

Requires the .NET 11 SDK, Node 26 and Docker.

```sh
docker run -d --name kept-db -p 5432:5432 -e POSTGRES_DB=kept -e POSTGRES_USER=kept -e POSTGRES_PASSWORD=kept-dev pgvector/pgvector:pg17
dotnet run --project src/Kept.Api -- migrate   # apply migrations
dotnet run --project src/Kept.Api              # API on http://localhost:5080
cd web && npm ci && npm run dev                # web on http://localhost:5173, proxies /api
```

Tests: `dotnet test --solution Kept.slnx` (needs Docker for Postgres) and `cd web && npm test`.

New migration: `dotnet ef migrations add <Name> -p src/Kept.Infrastructure -s src/Kept.Infrastructure -o Migrations`.

## License

[MIT](LICENSE)
