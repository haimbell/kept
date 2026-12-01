# Contributing to Kept

Thanks for your interest. Kept is in beta and moving quickly, so the best way in is to start from an issue.

## Issues first

- **Bugs:** open an issue with what you did, what you expected and what happened, plus the Kept version or image tag and how you run it (Compose, Helm, from source). Logs help: see [Configuration → Logs](docs/configuration.md#logs). Never paste tokens or real customer data.
- **Ideas and larger changes:** open an issue before writing code, so we can agree on the approach. Work toward the beta is tracked in [#42](https://github.com/haimbell/kept/issues/42).
- Issues labelled `good first issue` or `help wanted` are a good place to start.
- **Security problems:** don't open a public issue; see [SECURITY.md](SECURITY.md).

## Set up

Requires the .NET 11 SDK, Node 26 and Docker.

```sh
docker run -d --name kept-db -p 5432:5432 -e POSTGRES_DB=kept -e POSTGRES_USER=kept -e POSTGRES_PASSWORD=kept-dev pgvector/pgvector:pg17
dotnet run --project src/Kept.Api -- migrate   # apply migrations
dotnet run --project src/Kept.Api              # API on http://localhost:5080
cd web && npm ci && npm run dev                # web on http://localhost:5173, proxies /api
```

`dotnet run --project src/Kept.Api -- seed-demo` fills an empty database with a fictional sample org to click through. More in [docs/development.md](docs/development.md).

## Make a change

1. Fork the repo (or, with write access, branch from `main`). One branch per issue; a separate git worktree per branch keeps parallel work apart:

   ```sh
   git fetch origin
   git worktree add ../kept-<topic> -b <topic> origin/main
   ```

2. Keep the change focused on the issue. Match the code around it: small modules, plain names, comments that say why.
3. Add or update tests for what you changed, and the docs in `docs/` when behaviour or settings change.
4. User-facing text goes in `web/src/locales/en` **and** `web/src/locales/he` (Hebrew is right-to-left; check the layout).
5. Run the checks before pushing:

   ```sh
   dotnet test --solution Kept.slnx           # needs Docker (Testcontainers)
   cd web && npx vitest run && npm run build
   ```

6. Open a pull request against `main`. Start the description with `Closes #<issue>`, say what changed and how you checked it, and add screenshots for UI changes (sample data only, no real names). CI must pass before review.

## Ground rules

- Connectors stay read-only: Kept never writes to the tools it reads.
- Privacy is a feature: managers see who connected and their people's tasks by title (Kept is where work is prioritised, whatever it came from), never the messages, pages or meetings behind them; private items show as busy. Don't widen what is stored or shown without discussing it in an issue first.
- AI stays optional: every feature must work without an AI provider.

By contributing you agree that your contributions are licensed under the [MIT License](LICENSE).
