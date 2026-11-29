# Deploy Kept on one server

One Ubuntu box runs everything with Docker Compose: Postgres, Kept, [Caddy](https://caddyserver.com) for HTTPS and a nightly database backup. This guide uses an AWS Lightsail instance in Ireland (`eu-west-1`) and the domain `kept.routy.app` with DNS on Cloudflare; swap in your own. Any VM with Docker and a public IP works the same way from step 4.

What the production overlay (`deploy/compose/docker-compose.prod.yml`) changes on top of `docker-compose.yml`:

- **Caddy** answers on 80 and 443, gets a Let's Encrypt certificate for `KEPT_DOMAIN` and renews it, and proxies to Kept. Kept no longer publishes port 8080: only Caddy reaches it.
- **Kept runs the published image** `ghcr.io/haimbell/kept:${KEPT_VERSION:-main}` instead of building on the box.
- **Kept trusts Caddy's forwarded headers**, so every address it builds (OAuth redirect URIs, Slack buttons, GitHub webhooks, the MCP address) is `https://kept.routy.app`.
- **A `backup` service** writes a `pg_dump` every night to `deploy/compose/backups` and keeps 14 days.

## 1. Create the instance

1. Lightsail console → **Create instance**.
2. Region **Ireland (eu-west-1)**, any zone.
3. Platform **Linux/Unix**, blueprint **OS Only → Ubuntu 24.04 LTS**.
4. Pick or upload an SSH key.
5. Plan: **2 GB RAM**. A small team's Kept and Postgres idle at a few hundred MB; the rest is headroom for syncs, upgrades and dumps.
6. Name it `kept` and create it.

## 2. Static IP

Lightsail → **Networking → Create static IP** → attach it to `kept`. Without it the address changes when the instance stops. Note the IP for step 6.

## 3. Firewall

Instance `kept` → **Networking**:

- **IPv4 firewall**: keep only SSH (TCP 22), HTTP (TCP 80) and HTTPS (TCP 443). Restrict SSH to your own IP if you can. Delete any other rule.
- **IPv6 firewall**: the same three rules, or turn IPv6 networking off for the instance.

Port 80 must stay open: Let's Encrypt checks it, and Caddy redirects it to https. Browsers fall back from HTTP/3 to TCP, so UDP 443 isn't needed.

## 4. Prepare the box

SSH in (`ssh ubuntu@<static IP>`), then:

```sh
sudo apt-get update && sudo apt-get -y upgrade
sudo timedatectl set-timezone UTC

# 2 GB of swap, so an upgrade or a big dump never meets the out-of-memory killer.
sudo fallocate -l 2G /swapfile && sudo chmod 600 /swapfile && sudo mkswap /swapfile && sudo swapon /swapfile
echo '/swapfile none swap sw 0 0' | sudo tee -a /etc/fstab

# Docker Engine and the compose plugin, from Docker's own repository.
curl -fsSL https://get.docker.com | sudo sh
sudo usermod -aG docker ubuntu
exit   # log in again so the docker group applies
```

Check with `docker compose version` after logging back in.

## 5. Copy the compose files

The box needs only `deploy/compose`. From your own checkout of Kept (leaving out your local `.env` and dumps):

```sh
rsync -av --exclude .env --exclude backups deploy/compose/ ubuntu@<static IP>:kept/
```

Everything below runs in `~/kept` on the box. To save typing, add an alias there:

```sh
echo "alias kept='docker compose -f ~/kept/docker-compose.yml -f ~/kept/docker-compose.prod.yml --project-directory ~/kept'" >> ~/.bashrc && source ~/.bashrc
```

## 6. DNS on Cloudflare

Cloudflare → `routy.app` → **DNS → Records → Add record**:

| Type | Name | IPv4 address | Proxy status | TTL |
|------|------|--------------|--------------|-----|
| A    | kept | the static IP | **DNS only** (grey cloud) | Auto |

It must be **DNS only**: Caddy gets the certificate itself and Let's Encrypt must reach the box directly. Add no AAAA record unless the instance has IPv6 with the firewall from step 3. Check from your laptop: `dig +short kept.routy.app` prints the static IP.

## 7. Let the box pull the image

Images are published to `ghcr.io/haimbell/kept` by CI on every push to main (`:main` and `:sha-<7 chars>`; release tags `v1.2.3` also publish `:1.2.3` and `:latest`). The repository is private, so its package is private too. Either:

- **Log in on the box** (keeps the image private): on GitHub, **Settings → Developer settings → Personal access tokens → Tokens (classic) → Generate new token**, scope `read:packages` only, no expiry or a long one. Then on the box:
  ```sh
  docker login ghcr.io -u haimbell   # paste the token as the password
  ```
- **Or make the package public**: GitHub → your profile → **Packages → kept → Package settings → Change visibility → Public**. No login needed then, but anyone can pull the image and with it the compiled app, while the repository stays private.

## 8. The `.env` file

```sh
cd ~/kept
cat > .env <<EOF
POSTGRES_PASSWORD=$(openssl rand -hex 24)
KEPT_DOMAIN=kept.routy.app
KEPT_VERSION=main
PUSH_SUBJECT=mailto:<your email>
EOF
chmod 600 .env
```

That's all Kept needs. There are no other secrets to generate: the Data Protection keys (which encrypt every saved token and app secret) and the Web Push keys are created on first start and stored in the database. Connector apps are set up in the web app (step 10); the `GOOGLE_*`, `SLACK_*`, `ATLASSIAN_*`, `GITHUB_*` and `OIDC_*` values in `.env.example` are optional overrides. Leave `*_REDIRECT_URI` and `*_PUBLIC_URL` empty: the overlay derives them from `KEPT_DOMAIN`.

`POSTGRES_PASSWORD` is fixed once the database exists: changing it in `.env` later locks Kept out, so keep a copy in your password manager.

## 9. First start

```sh
kept up -d
kept ps            # db, app and caddy up; migrate exited 0
kept logs caddy | grep -i certificate   # "certificate obtained successfully"
```

Open https://kept.routy.app **straight away** and finish the first-run setup: it creates the organisation and its admin, and until then anyone who finds the address could do it.

## 10. Register the connector apps

Each install registers its own apps; apps you made for `localhost` don't carry over (add the URLs below to them, or create new ones for production). In Kept, **Settings → Connections → Apps to set up** walks through each one and shows these values with copy buttons, computed from the address you're on. For reference, on `https://kept.routy.app`:

| Provider | Where | URL |
|----------|-------|-----|
| Google (Calendar, Gmail) | Google Cloud → Credentials → OAuth client (Web application) → Authorised redirect URI | `https://kept.routy.app/api/connections/google/callback` |
| Slack | App → OAuth & Permissions → Redirect URL | `https://kept.routy.app/api/connections/slack/callback` |
| Slack | Event Subscriptions → Request URL (after saving the signing secret in Kept) | `https://kept.routy.app/api/hooks/slack/events` |
| Slack | Interactivity & Shortcuts → Request URL (check-in buttons in DMs) | `https://kept.routy.app/api/hooks/slack/interactivity` |
| GitHub App | Created in one click from Kept; the manifest fills these in | callback `https://kept.routy.app/api/connections/github/callback`, setup URL `https://kept.routy.app/api/connector-apps/github/setup`, webhook `https://kept.routy.app/api/hooks/github` |
| Confluence (Atlassian) | developer.atlassian.com → app → Authorization → Callback URL | `https://kept.routy.app/api/connections/confluence/callback` |
| Single sign-on (OIDC, optional) | Your provider's web app → Redirect URI | `https://kept.routy.app/signin-oidc` |

The step-by-step for each provider (scopes, consent screen, the Slack manifest) is in the [README](../README.md#connect-your-tools). People's chatbots connect to Kept's MCP server at `https://kept.routy.app/mcp`.

Google: an **External** app in **Testing** ends grants every 7 days; with a Workspace domain, make it **Internal**.

## 11. Backups and snapshots

**Nightly dumps** run as soon as the stack is up: after 03:00 UTC each day the `backup` service writes `~/kept/backups/kept-YYYYMMDD-HHMMSS.dump` (`pg_dump` custom format) and deletes dumps older than 14 days. Change it with `KEPT_BACKUP_HOUR`, `KEPT_BACKUP_KEEP_DAYS` and `KEPT_BACKUP_DIR` in `.env`.

```sh
kept run --rm backup once   # take one now (do this after setup, and before every update)
kept logs backup            # "backup: wrote …" each night
ls -lh ~/kept/backups
```

A dump holds the Data Protection keys and every saved secret, so treat it like a password file: the files are `chmod 600`.

**Lightsail snapshots** keep copies off the instance's disk, dumps included: instance `kept` → **Snapshots → Automatic snapshots → Enable**, at a time after the dump (for example 04:00 UTC). Lightsail keeps the last 7 daily ones. To keep a few dumps outside AWS too, copy them now and then: `scp 'ubuntu@<static IP>:kept/backups/*.dump' .`.

## 12. Update to a new version

```sh
kept run --rm backup once
kept pull
kept up -d           # migrate runs first, then the new app starts
docker image prune -f
```

`KEPT_VERSION=main` follows main. To stay on one build, set `KEPT_VERSION=sha-<7 chars>` (the commit's short sha, as tagged by CI) or a release like `1.2.3`, then `kept pull && kept up -d`. Migrations only go forward: going back to an older image after a migration ran means restoring the dump taken before the update.

When the compose files change in the repo, run the `rsync` from step 5 again (it leaves `.env` and `backups/` on the box alone), then `kept up -d`.

## 13. Restore

From a dump, on the same box or on a new one (steps 1 to 8, then `kept up -d`, skipping the first-run setup):

```sh
kept stop app
kept exec -T db pg_restore --clean --if-exists --no-owner -U kept -d kept < ~/kept/backups/kept-YYYYMMDD-HHMMSS.dump
kept start app
```

`--clean --if-exists` drops and recreates every object first, so the database ends up exactly as dumped. A dump has no database passwords, so a new box can have its own `POSTGRES_PASSWORD`; it does carry the Data Protection keys, so saved connections and app secrets keep working.

From a Lightsail snapshot: **Snapshots → Create new instance**, then move the static IP to the new instance (Networking → static IP → attach). DNS needs no change.

## Troubleshooting

- **No certificate** (`kept logs caddy`): the Cloudflare record is proxied (make it grey), port 80 or 443 is closed in the Lightsail firewall, or `dig +short kept.routy.app` isn't the static IP yet. Caddy retries by itself.
- **OAuth "redirect_uri_mismatch"**: the provider has a different URL from the table in step 10, often `http://` or a trailing slash.
- **`denied` when pulling the image**: step 7.
