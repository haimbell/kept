# Single sign-on

Any OpenID Connect provider works (Google, Microsoft Entra, Keycloak, Authentik, …). Register Kept as a web app with redirect URI `https://<your Kept host>/signin-oidc`, then set the `OIDC_*` values in `.env` (Compose) or `oidc.*` in Helm values.

| Compose (`.env`) | Helm | Any install (env) |
|---|---|---|
| `OIDC_AUTHORITY` | `oidc.authority` | `Oidc__Authority` |
| `OIDC_CLIENT_ID` | `oidc.clientId` | `Oidc__ClientId` |
| `OIDC_CLIENT_SECRET` | `oidc.clientSecret`, or `oidc.existingSecret` + `oidc.key` | `Oidc__ClientSecret` |
| `OIDC_DISPLAY_NAME` (the sign-in button) | `oidc.displayName` | `Oidc__DisplayName` |
| `OIDC_AUTO_PROVISION` | `oidc.autoProvision` | `Oidc__AutoProvision` |
| `OIDC_ALLOWED_DOMAIN` (one) | `oidc.allowedDomains` (a list) | `Oidc__AllowedDomains__0`, … |

- An existing user signs in when the provider reports the same, **verified** email; the login is then linked to that user.
- Unknown users are refused unless auto-provisioning is on (`OIDC_AUTO_PROVISION` / `oidc.autoProvision`), which creates them as members, optionally only for one email domain.
- Behind a TLS-terminating reverse proxy, set `KEPT_BEHIND_PROXY=true` (the Helm chart does this for you) so redirect URIs use https.

## Passwords

Without SSO, people sign in with email and password. People an admin adds set their own password on first sign-in; admins can reset a password, and anyone can change theirs from the profile menu (**Change password**).
