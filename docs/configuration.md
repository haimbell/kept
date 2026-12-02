# Configuration

Kept is an ASP.NET Core app, so every setting can be given as an environment variable (`Section__Key`) or in a mounted `appsettings.Production.json`. Compose maps the common ones to short names in [`.env`](../deploy/compose/.env.example), and Helm to [values](../deploy/helm/kept/values.yaml); anything else goes in the environment (Helm: `env`). The defaults are in [appsettings.json](../src/Kept.Api/appsettings.json).

| Setting | Env var | Compose | Helm |
|---|---|---|---|
| Database | `ConnectionStrings__Postgres` | from `POSTGRES_PASSWORD` | `postgres.*` or `externalDatabase.*` |
| Behind a TLS proxy | `ASPNETCORE_FORWARDEDHEADERS_ENABLED` | `KEPT_BEHIND_PROXY` | always on |
| Single sign-on | `Oidc__*` | `OIDC_*` | `oidc.*` |
| Connector apps (optional overrides) | `Google__*`, `Slack__*`, `Atlassian__*`, `GitHub__*` | `GOOGLE_*`, `SLACK_*`, `ATLASSIAN_*`, `GITHUB_PUBLIC_URL` | `google.*`, `slack.*`, `atlassian.*` |
| Web Push | `Push__*` | `PUSH_SUBJECT` | `push.subject` |
| Email for invites (optional, SMTP) | `Email__*` | `EMAIL_*` | `email.*` |
| Desktop app download links (default: the latest GitHub release; empty hides one) | `Desktop__MacDownload`, `Desktop__WindowsDownload` | env | `env` |
| Logs | `Logging__Format`, `Serilog__*` | `KEPT_LOG_FORMAT`, `KEPT_LOG_LEVEL` | `logging.*` |

See also [Single sign-on](sso.md), [Connectors](connectors/README.md), [Notifications](notifications.md) and [AI providers](ai-providers.md).

## Email

Kept emails each person an admin invites (Admin → People and teams) a single-use link to choose a password and sign in. The link works once, for 7 days; **Resend invite** replaces it. Nothing else is emailed. Without SMTP, nothing is sent and the admin gets the link to pass on themselves.

| Setting | Env var | Compose (`.env`) | Helm |
|---|---|---|---|
| SMTP server | `Email__Host` | `EMAIL_HOST` | `email.host` |
| Port (default 587) | `Email__Port` | `EMAIL_PORT` | `email.port` |
| `StartTls` (default, port 587), `SslOnConnect` (port 465) or `None` (a relay on your own network) | `Email__Security` | `EMAIL_SECURITY` | `email.security` |
| User and password (leave blank for a server that doesn't ask) | `Email__Username`, `Email__Password` | `EMAIL_USERNAME`, `EMAIL_PASSWORD` | `email.username`, `email.password` or `email.existingSecret` + `email.key` |
| Sender address (required) and name (default `Kept`) | `Email__From`, `Email__FromName` | `EMAIL_FROM`, `EMAIL_FROM_NAME` | `email.from`, `email.fromName` |

Any SMTP service works: Google Workspace (`smtp-relay.gmail.com`), Microsoft 365, Amazon SES, Postmark, SendGrid, Mailgun. Send from an address on your own domain so the email isn't marked as spam. The invite links point at the address the admin used to open Kept, so invite people from Kept's public address, not from `localhost`. The email is in the invited person's language and links to [Getting started](getting-started.md).

## Commands

The image's entry point is `dotnet Kept.Api.dll`, with these optional commands:

- `migrate` applies database migrations and exits (Compose runs it as the `migrate` service, Helm as an init container).
- `healthcheck` probes the running app from inside its container.
- `seed-demo` fills an **empty** install with a sample organisation (Halden Group, six fictional people) and prints how to sign in. It never runs by itself and refuses if an organisation exists. To try Kept on an install you already use, prefer **Try with sample data** in My connections.

## Background runner

The background runner syncs every connection: `Sources__RunnerEnabled` (default `true`), `Sources__PollSeconds` (30), `Sources__SyncIntervalMinutes` (5), `Sources__PolicyTickSeconds` (60), `Sources__MailLookbackDays` (14) and `Sources__CrmSyncIntervalMinutes` (30, the Twenty clients sync). Its lease lives in the `job_leases` table and is taken with `FOR UPDATE SKIP LOCKED`, so it is safe across replicas.

## Logs

Kept logs to stdout with [Serilog](https://serilog.net): one line per request (method, path without the query string, status, time, org and user) plus what the app and its background jobs report (with the job key, org and source connection). Request bodies, headers, query strings and tokens are never logged. JSON lines carry the trace and span ids (`@tr`, `@sp`).

| | Compose (`.env`) | Helm | Any install (env) |
|---|---|---|---|
| Format: `json` (compact JSON, one event per line, for a log shipper) or `text` | `KEPT_LOG_FORMAT` (default `text`) | `logging.format` (default `json`) | `Logging__Format` |
| Minimum level: `Verbose`, `Debug`, `Information`, `Warning`, `Error`, `Fatal` | `KEPT_LOG_LEVEL` | `logging.level` | `Serilog__MinimumLevel__Default` |

Everything else is plain [Serilog configuration](https://github.com/serilog/serilog-settings-configuration) under `Serilog`, set by env or a mounted `appsettings.Production.json`: a per-category level (`Serilog__MinimumLevel__Override__Microsoft.EntityFrameworkCore.Database.Command=Information` logs every SQL command) or another sink from the image (such as `File`), with no code change.

## Secrets at rest

Connector secrets, OAuth tokens and the Web Push private key are encrypted with ASP.NET Core Data Protection. Its keys are stored in the database, so a database backup restores them; losing them means saving the connector apps again and people reconnecting.
