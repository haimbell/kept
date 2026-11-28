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
