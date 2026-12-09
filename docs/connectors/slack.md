# Slack

Each person connects their own Slack (read-only user token). Kept picks up DMs and @mentions waiting for their reply, and their own reminders; a reply in Slack suggests done. A DM or mention counts as waiting only after a while: 2 hours while the person hasn't read it, 15 minutes once they have. An admin sets both (0 to 1440 minutes) in **Settings → Connections → Slack → Slack**, with the ignored channels, bots and reminders. A bare "yes", "ok", "thanks" or 👍 right after the person's own message never counts. Optionally, the app's **Kept bot** (bot scopes `chat:write` and `im:write` only) DMs each person the check-ins and alerts they chose to get in Slack; Kept still reads only with each person's own token, and never posts in channels or as anyone.

**Admin → Connector apps → Apps to set up → Slack app** has a link that opens Slack's "Create New App → From a manifest" with Kept's manifest already filled in (your redirect URL and the exact user scopes): pick the workspace, click **Create**, and paste the three credentials back into Kept. About two minutes. The generated manifest leaves out the Events API block, because Slack checks the request URL while it creates the app and Kept can only answer once the signing secret is saved; a later step adds it, with the URL and events to copy. The manual steps, for reference:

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

   - Without the Events API (Kept not reachable from the internet), delete the `event_subscriptions` block; polling alone works, but a DM in a conversation that was quiet all week can take up to about an hour to show (see [How Kept reads DMs](#how-kept-reads-dms)). Set up Events wherever Kept is reachable.
   - Slack verifies the request URL when you save it, so Kept must already be running with the signing secret.
   - Token rotation may be turned on; Kept refreshes with the refresh token (not tested against real Slack).
2. **Basic Information** → copy Client ID, Client Secret, Signing Secret into **Admin → Connector apps → Apps to set up → Slack app** in Kept and save (before Slack verifies the Events request URL).
3. **Install App**: people connect from **My settings → My connections**; a workspace that requires admin approval for apps must approve "Kept" once.
   - Optional, for check-ins and alerts as Slack DMs: the manifest adds a bot with `chat:write` and `im:write` only (its Messages tab is read-only, so nobody writes to it). **Install App → Install to Workspace**, then copy the **Bot User OAuth Token** (`xoxb-…`) from **OAuth & Permissions** into the Slack app's **Bot token** field in Kept. Kept checks it with Slack before saving.
   - The answer buttons need Slack to reach Kept: **Interactivity & Shortcuts** → on, Request URL `https://<your host>/api/hooks/slack/interactivity` (the generated manifest includes it when Kept is on a public https address). Clicks are verified with the signing secret, and count only for the person the check-in is for. Without a public https address, DMs carry a link to answer in Kept instead of buttons; Settings shows this.
4. Optional env var overrides (they win over the saved app):
   - `Slack__ClientId`, `Slack__ClientSecret`, `Slack__SigningSecret` (Events and the buttons), optional `Slack__BotToken` (DMs), `Slack__PublicUrl` (the https address Slack and people reach Kept at, for links and buttons in DMs; default: where the admin saved the app from), `Slack__RedirectUri`, `Slack__MaxWaitSeconds` (30), `Slack__LookbackDays` (7: how far the first sync looks back, and how recent a DM's last message must be for every sync to read it).
   - Compose: `SLACK_CLIENT_ID`, `SLACK_CLIENT_SECRET`, `SLACK_SIGNING_SECRET`, `SLACK_BOT_TOKEN`, `SLACK_PUBLIC_URL`, `SLACK_REDIRECT_URI` in `.env`.
   - Helm: `slack.clientId`, `slack.clientSecret`, `slack.signingSecret` (or `slack.existingSecret` + `clientSecretKey`/`signingSecretKey`), `slack.botToken` (or `botTokenKey` in the Secret), `slack.publicUrl`, `slack.redirectUri`.
   - Behind TLS, `KEPT_BEHIND_PROXY=true` as for Google.

## What Kept reads

Messages that mention you and direct messages to you, whether a thread you're in still waits for your reply, whether you've read a waiting DM, and the channel, sender and time of each. It stores the link back, the sender, the time and a line of up to 280 characters. When you open a task that came from Slack, the message and its reply count are shown to you only, and not stored. It doesn't read channels you're not in, and never posts, reacts or changes anything.

## How Kept reads DMs

Slack has no cheap way to ask which of a person's DMs changed, so Kept reads each DM's history (`conversations.history`, about 50 calls a minute per workspace, shared by everyone connected in it). People often have hundreds of old DMs, so each sync reads them in this order:

1. **DMs an event named.** With the Events API on, a message in a DM or group DM keeps just that conversation's id on the Slack connections in the workspace (nothing else from the event), and the next sync of the people in it reads that DM first. This is what makes a new DM show within about a minute.
2. **Busy DMs**, every sync: a message in the last `Slack__LookbackDays` (7), an open "awaiting reply", a message still inside its wait, or a conversation opened in that time.
3. **Quiet DMs**, at most hourly: everything else, read from where the last such sweep started, so a message there is never missed, only seen later when no event comes.

Each sync uses at most its share of the workspace's `conversations.history` limit (50 a minute divided by the people connected in the workspace, at least 10), so one person's long sweep never leaves the next person's sync nothing. A sync that reaches its share or Slack's limit stops and the next one carries on where it left off.

## Rate-limit caveat

Slack's May 2025 change limits `conversations.history`/`replies` to 1 req/min for *commercially distributed non-Marketplace* apps. A self-hosted org's own app installed in its own workspace is an internal app and keeps Tier 3. Distributing one Kept app across workspaces would hit this.
