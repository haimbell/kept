# Confluence

Each person connects their own Atlassian account (Confluence Cloud, read-only). Kept picks up open action items assigned to them, @mentions and comments addressed to them; ticking the task or replying suggests done. Review requests and Data Center/Server are not supported yet.

**Admin → Connector apps → Apps to set up → Atlassian app** walks you through this, with a link to the developer console and the callback URL and scopes to copy. The manual steps, for reference:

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
5. **Settings**: copy the **Client ID** and **Secret** into **Admin → Connector apps → Apps to set up → Atlassian app** in Kept and save.
6. **Distribution**: while the app is "Not sharing", only the app owner's account can consent. For a team, open Distribution, then **Edit**. Choose **Sharing**, fill in the vendor and privacy fields, and answer "Does your app store personal data?" with **Yes** (Kept stores account id, name, email, titles and snippets). Save.
7. Optional env var overrides (they win over the saved app):
   - `Atlassian__ClientId`, `Atlassian__ClientSecret`, and optionally `Atlassian__RedirectUri` when the public URL differs from what Kept sees. `Atlassian__MaxRetryWaitSeconds` (default 30) is the longest one 429 is waited out inside a sync.
   - Compose: `ATLASSIAN_CLIENT_ID`, `ATLASSIAN_CLIENT_SECRET` and `ATLASSIAN_REDIRECT_URI` in `.env`.
   - Helm: `atlassian.clientId`, then either `atlassian.clientSecret` or `atlassian.existingSecret` plus `atlassian.key` (default `atlassian-client-secret`), then `atlassian.redirectUri`.
   - Behind a TLS proxy, set `KEPT_BEHIND_PROXY=true` so the callback URL uses https.

## What Kept reads

Pages and comments that mention you, tasks assigned to you on pages and their due dates, and the page title, space, author and time. It stores the link back, the sender, the time and a line of up to 280 characters. When you open a task from a Confluence task, its text, status and due date are shown to you only, and not stored. It doesn't read spaces or pages you can't see, and never edits or comments.
