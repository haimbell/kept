# Development

Requires the .NET 11 SDK, Node 26 and Docker.

```sh
docker run -d --name kept-db -p 5432:5432 -e POSTGRES_DB=kept -e POSTGRES_USER=kept -e POSTGRES_PASSWORD=kept-dev pgvector/pgvector:pg17
dotnet run --project src/Kept.Api -- migrate   # apply migrations
dotnet run --project src/Kept.Api              # API on http://localhost:5080
cd web && npm ci && npm run dev                # web on http://localhost:5173, proxies /api
```

Open http://localhost:5173 and run first-run setup, or fill the empty database with the sample org first: `dotnet run --project src/Kept.Api -- seed-demo` prints the sign-in for Maya Cohen (member) and Dana Levi (admin and manager) at the fictional Halden Group.

## Tests

```sh
dotnet test --solution Kept.slnx           # needs Docker: integration tests start Postgres with Testcontainers
cd web && npx vitest run && npm run build  # unit tests, then type-check and build
```

CI ([`.github/workflows/ci.yml`](../.github/workflows/ci.yml)) runs the same, plus `helm lint` on the chart and a Docker image build.

## Screenshots

[docs/screenshots](screenshots) holds every main page at desktop and phone size, taken from the demo org; the README and the guides use them. Retake them after a UI change with `scripts/screenshots.sh` from the repo root (`scripts/screenshots.sh today` retakes only the Today ones). It runs its own Postgres and its own API and web ports, seeds the demo org with the server clock stopped at Thursday 3 December 2026, 10:30 in Jerusalem (`Demo__Now=2026-12-03T08:30:00Z`; never set it on a real install), and gives the same pictures on every run. It fails when a page throws or is wider than the screen. To add a page, add a line to the list in [web/scripts/screenshots.mjs](../web/scripts/screenshots.mjs).

## Migrations

```sh
dotnet ef migrations add <Name> -p src/Kept.Infrastructure -s src/Kept.Infrastructure -o Migrations
```

## Layout

| Path | What's there |
|---|---|
| `src/Kept.Core` | Domain logic: planning, scheduling, policies, intake. No package dependencies. |
| `src/Kept.Infrastructure` | EF Core (PostgreSQL + pgvector), identity, migrations. |
| `src/Kept.Api` | ASP.NET Core endpoints, connectors (`Sources/`), MCP server (`Mcp/`), background jobs, sample data. |
| `web` | Vue 3 + Vite app; strings in `web/src/locales/{en,he}`. |
| `tests` | `Kept.Core.Tests` and `Kept.Api.Tests`. |
| `deploy` | Docker Compose and the Helm chart. |

See [CONTRIBUTING.md](../CONTRIBUTING.md) for the branch and pull request flow.
