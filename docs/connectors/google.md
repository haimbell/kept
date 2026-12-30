# Google Calendar and Gmail

Each person connects their own Google Calendar and Gmail, and may connect several Google accounts (a work and a personal one). Each account gets a label (Work or Personal, guessed from the address and editable) and a **Private** switch, on by default for gmail.com: what Kept finds through a private account is shown to anyone but its owner only as busy time, never searchable by them, and its response policies tell nobody else.

**Admin → Connector apps → Apps to set up → Google Cloud OAuth client** walks you through this in about five minutes, with a direct link for each step and the redirect URI to copy. The manual steps, for reference:

1. In the Google Cloud console, create or pick a project (https://console.cloud.google.com/projectcreate).
2. Under **APIs & Services → Library**, enable the **Google Calendar API** (https://console.cloud.google.com/apis/library/calendar-json.googleapis.com) and the **Gmail API** (https://console.cloud.google.com/apis/library/gmail.googleapis.com).
3. Set up the **OAuth consent screen**:
   - User type **Internal** for a Workspace org: only your Workspace accounts can connect, Google reviews nothing, and grants last. A personal @gmail.com account can't connect to an Internal app.
   - User type **External**, left in **Testing**: any account you add under **Test users** can connect, work or personal. Google ends a Testing app's grants every 7 days (the refresh token fails with `invalid_grant`); Kept then shows **Reconnect** on that account, in My connections and in Today's sources, until the person signs in again.
   - Add the scopes `openid`, `email`, `https://www.googleapis.com/auth/calendar.events.readonly` and `https://www.googleapis.com/auth/gmail.readonly`.
   - `gmail.readonly` is a *restricted* scope: an External app in production needs Google's verification. Internal apps don't.
4. Under **Credentials → Create credentials → OAuth client ID** (https://console.cloud.google.com/apis/credentials/oauthclient), choose **Web application** and add the authorised redirect URI `https://<your Kept host>/api/connections/google/callback` (for local use, also `http://localhost:8080/api/connections/google/callback`).
5. In Kept, open **Admin → Connector apps → Apps to set up → Google Cloud OAuth client** and paste the client ID and secret. Or, as an override, set them on the server:
   - Compose: `GOOGLE_CLIENT_ID`, `GOOGLE_CLIENT_SECRET` and, when the public URL differs from what Kept sees, `GOOGLE_REDIRECT_URI` in `.env`.
   - Helm: `google.clientId`, either `google.clientSecret` or `google.existingSecret` plus `google.key`, and `google.redirectUri`.
   - Anything else: `Google__ClientId`, `Google__ClientSecret`, `Google__RedirectUri`.
   - Behind a TLS proxy, set `KEPT_BEHIND_PROXY=true` so the redirect URI uses https.
6. People connect from **My settings → My connections**: Google Calendar directly, Gmail after its consent screen. An admin connects a shared inbox (support@…) from **Admin → Connector apps → Company**.

## What Kept reads

- **Calendar:** events, read-only. It never creates, changes or answers an event, and doesn't read descriptions or attachments. An all-day event blocks the day when it is an out-of-office event or its title says the person is away (“OOO”, “Vacation”, “Annual leave”, “חופשה”), marked free or busy. One that names someone else (“Dana OOO”) doesn't, and one that someone else organised does only if it names the person. Other all-day events are notes that don't block. The person can change this for each event on Today. Timed events marked free, working locations and focus time are skipped.
- **Gmail:** Kept reads with `format=metadata` and only fetches threads from known clients (contacts and company domains in the CRM) and the senders a policy names. It looks at the latest message of a client thread only to check whether it needs a reply, and never stores it. When you open a task that came from a thread, the start of its latest message is shown to you only, and not stored.
- **Shared inbox:** sender, subject and time of threads, and whether the team replied; assigned to the team by a response policy.

Disconnecting Gmail deletes the stored token but does not revoke the Google grant, because that would also drop the calendar grant.
