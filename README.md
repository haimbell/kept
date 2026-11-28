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
