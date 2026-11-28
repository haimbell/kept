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

## Connect your tools

Work comes into Kept from the tools people already use. Each person connects their own accounts (calendar, mailbox, chat, docs) under **Settings → Connections**, after a consent screen that says exactly what Kept reads. Managers see who connected, never what Kept read. An admin sets up each OAuth app once and connects the org-level sources (CRM, shared inboxes, webhooks).

The background runner syncs every connection: `Sources__RunnerEnabled` (default `true`), `Sources__PollSeconds` (30), `Sources__SyncIntervalMinutes` (5), `Sources__PolicyTickSeconds` (60) and `Sources__MailLookbackDays` (14). Its lease lives in the `job_leases` table and is taken with `FOR UPDATE SKIP LOCKED`, so it is safe across replicas.

### Google

Google Calendar and Gmail; each person connects their own.

1. In the Google Cloud console, create or pick a project.
2. Under **APIs & Services → Library**, enable the **Google Calendar API** and the **Gmail API**.
3. Set up the **OAuth consent screen**:
   - User type **Internal** for a Workspace org. **External** works too, but then add test users while the app is in testing.
   - Add the scopes `openid`, `email`, `https://www.googleapis.com/auth/calendar.events.readonly` and `https://www.googleapis.com/auth/gmail.readonly`.
   - `gmail.readonly` is a *restricted* scope: an External app in production needs Google's verification. Internal apps don't.
4. Under **Credentials → Create credentials → OAuth client ID**, choose **Web application** and add the authorised redirect URI `https://<your Kept host>/api/connections/google/callback` (for local use, also `http://localhost:8080/api/connections/google/callback`).
5. Set the client on the server:
   - Compose: `GOOGLE_CLIENT_ID`, `GOOGLE_CLIENT_SECRET` and, when the public URL differs from what Kept sees, `GOOGLE_REDIRECT_URI` in `.env`.
   - Helm: `google.clientId`, either `google.clientSecret` or `google.existingSecret` plus `google.key`, and `google.redirectUri`.
   - Anything else: `Google__ClientId`, `Google__ClientSecret`, `Google__RedirectUri`.
   - Behind a TLS proxy, set `KEPT_BEHIND_PROXY=true` so the redirect URI uses https.
6. People connect from **Settings → Connections**: Google Calendar directly, Gmail after its consent screen. An admin connects a shared inbox (support@…) from the Company section.

Kept reads Gmail with `format=metadata` and only fetches threads from known clients and the senders a policy names. Disconnecting Gmail deletes the stored token but does not revoke the Google grant, because that would also drop the calendar grant.

### Twenty

The CRM: clients, account owners and the client tier. Org-level; an admin connects it.

1. In Twenty, go to **Settings → APIs & Webhooks → Create API key**.
2. In Kept, open **Settings → Connections → Company → Twenty CRM**, enter the workspace address (`https://api.twenty.com` or your self-hosted URL), the API key and the tier field (any company or person field, e.g. `tier`).
   - Or call `PUT /api/connections/twenty {baseUrl, apiKey, tierField, tierMap}`. `tierMap` is optional (`{"KEY_ACCOUNT": "Key account"}`); values missing from it fall back to the domain rules in **Response policies → Client tiers**.
3. Account owners are matched to Kept users by the Twenty workspace member's email.

### Slack

See the connector docs.

### Confluence

See the connector docs.

## Connect your chatbot

Kept is an MCP server at `https://<your Kept host>/mcp` (Streamable HTTP, stateless). **Settings → Connect your chatbot** shows the exact URL, lets each person create and revoke personal access tokens, and lists the chatbots they approved.

- **Claude Code, OAuth:** `claude mcp add --transport http kept https://<your Kept host>/mcp`, then run `/mcp` and authenticate. Claude Code registers itself (dynamic client registration); you sign in to Kept in the browser and approve on the consent page.
- **Claude Code, token:** create a token under **Settings → Connect your chatbot** (or `POST /api/mcp/tokens {"name":"Claude Code"}` while signed in), then `claude mcp add --transport http kept https://<your Kept host>/mcp --header "Authorization: Bearer kept_pat_..."`.
- **claude.ai custom connector:** needs a public HTTPS URL. For a local Kept, use a tunnel (`cloudflared tunnel --url http://localhost:8080`, or ngrok) and set `ASPNETCORE_FORWARDEDHEADERS_ENABLED=true` so the metadata URLs come out as https. In claude.ai, open **Settings → Connectors → Add custom connector** with `https://<tunnel>/mcp`; OAuth runs the same way.
- **Other clients** (Cursor, VS Code, ChatGPT developer mode): the same URL, with OAuth or a Bearer token header.
- **Metadata:** `/.well-known/oauth-protected-resource` and `/.well-known/oauth-authorization-server`.

`/mcp` accepts only bearer tokens, never the browser cookie.

## AI providers

Kept plans with rules alone; AI is optional and bring-your-own-key. An admin adds providers under **Settings → AI spend → Providers**: Anthropic, OpenAI, or any OpenAI-compatible endpoint (for example a local Ollama at `http://ollama:11434/v1`), and picks which features each one serves (intake triage, needs-reply check, recap, estimate hints, search embeddings, goal breakdown, push messages, speech).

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
