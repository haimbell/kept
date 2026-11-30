# Deploy with Docker Compose

The Compose file in [`deploy/compose`](../../deploy/compose/docker-compose.yml) runs Kept with a bundled PostgreSQL (pgvector) database. A one-shot `migrate` container applies database migrations before the app starts.

```sh
git clone https://github.com/haimbell/kept.git
cd kept/deploy/compose
cp .env.example .env   # set POSTGRES_PASSWORD
docker compose up -d --build
```

Open http://localhost:8080 and the first-run setup creates your organisation (or solo space) and its admin.

## Use the published image

To skip the local build, set `KEPT_IMAGE` in `.env` and run `docker compose up -d`:

```sh
KEPT_IMAGE=ghcr.io/haimbell/kept:main     # follows main
# KEPT_IMAGE=ghcr.io/haimbell/kept:latest # the newest release
```

Images are published to `ghcr.io/haimbell/kept`: `:main` follows main, and release tags `v1.2.3` publish `:1.2.3` and `:latest`.

## Settings in `.env`

Everything is documented in [`.env.example`](../../deploy/compose/.env.example). The main ones:

| Variable | What it does |
|---|---|
| `POSTGRES_PASSWORD` | Required. The bundled Postgres password. |
| `KEPT_PORT` | Host port (default `8080`). |
| `KEPT_IMAGE` | A published image instead of building locally. |
| `KEPT_BEHIND_PROXY` | `true` when a TLS-terminating reverse proxy sits in front, so redirect URIs use https. |
| `OIDC_*` | Single sign-on; see [Single sign-on](../sso.md). |
| `KEPT_LOG_FORMAT`, `KEPT_LOG_LEVEL` | Logs; see [Configuration](../configuration.md#logs). |
| `PUSH_SUBJECT` | Web Push contact; see [Notifications](../notifications.md). |
| `GOOGLE_*`, `SLACK_*`, `ATLASSIAN_*`, `GITHUB_PUBLIC_URL` | Optional connector overrides; see [Connectors](../connectors/README.md). |

## HTTPS

Phone and desktop notifications (Web Push) and the claude.ai connector need HTTPS. Put Kept behind a TLS proxy (Caddy, Traefik, nginx) and set `KEPT_BEHIND_PROXY=true`.

## Back up

All state is in the Postgres volume `db-data`, including the Data Protection keys that encrypt connector secrets, and the Web Push keys. Back it up with `docker compose exec db pg_dump -U kept kept > kept.sql`.
