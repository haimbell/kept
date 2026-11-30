#!/usr/bin/env bash
# Retakes docs/screenshots/ from the seed-demo org (Halden Group), the same pictures on every run:
#   scripts/screenshots.sh [name filter]      e.g. scripts/screenshots.sh today
# Needs Docker, the .NET SDK and Node. Builds the web app, starts a throwaway Postgres, seeds it with the server clock
# stopped at DEMO_NOW (Demo:Now, see src/Kept.Api/Demo/DemoClock.cs), and runs the API serving the built app on its own
# port (KEPT_SCREENSHOTS_PORT), as the image does; then shoots and cleans up. The API's log stays in $api_log.
set -euo pipefail

root="$(cd "$(dirname "$0")/.." && pwd)"
export DEMO_NOW="${DEMO_NOW:-2026-12-03T08:30:00Z}" # Thursday 10:30 in Jerusalem: the demo week's busiest moment.
db_port="${KEPT_SCREENSHOTS_DB_PORT:-55439}"
port="${KEPT_SCREENSHOTS_PORT:-5180}"
container="kept-screenshots-db-$$"
api_log="${TMPDIR:-/tmp}/kept-screenshots-api.log"
started=false

# The port is checked free before anything starts, so whatever listens on it at the end is ours (dotnet run leaves a
# child process that killing the parent doesn't stop).
cleanup() {
  if $started; then lsof -ti "tcp:$port" -sTCP:LISTEN | xargs kill 2>/dev/null || true; fi
  docker rm -f "$container" >/dev/null 2>&1 || true
}
failed() { echo "Screenshots failed; the API's log is in $api_log" >&2; }
trap cleanup EXIT
trap failed ERR

if lsof -ti "tcp:$port" -sTCP:LISTEN >/dev/null 2>&1; then echo "Port $port is in use; stop what runs there or set KEPT_SCREENSHOTS_PORT." >&2; exit 1; fi

echo "Building the web app and the API"
(cd "$root/web" && npx vite build --logLevel error)
dotnet build "$root/src/Kept.Api" -v q -nologo >/dev/null

echo "Starting Postgres on :$db_port"
docker run -d --rm --name "$container" -e POSTGRES_DB=kept -e POSTGRES_USER=kept -e POSTGRES_PASSWORD=kept -p "$db_port:5432" pgvector/pgvector:pg17 >/dev/null
until docker exec "$container" pg_isready -U kept -d kept >/dev/null 2>&1; do sleep 1; done

export ConnectionStrings__Postgres="Host=localhost;Port=$db_port;Database=kept;Username=kept;Password=kept"
export Demo__Now="$DEMO_NOW"
export Sources__RunnerEnabled=false # Nothing syncs or escalates while the pictures are taken.

echo "Seeding the demo org at $DEMO_NOW"
seed="$(dotnet run --no-build --project "$root/src/Kept.Api" -- seed-demo 2>&1)" || { echo "$seed" >&2; exit 1; }
password="$(grep -o 'password: [^ ]*' <<<"$seed" | cut -d' ' -f2)"

echo "Starting Kept on :$port"
started=true
ASPNETCORE_ENVIRONMENT=Development ASPNETCORE_URLS="http://localhost:$port" ASPNETCORE_WEBROOT="$root/web/dist" \
  dotnet run --no-build --project "$root/src/Kept.Api" --no-launch-profile >"$api_log" 2>&1 &
disown $!
until curl -sf "http://localhost:$port/health/live" >/dev/null; do sleep 1; done

cd "$root/web"
npx playwright install chromium >/dev/null
node scripts/screenshots.mjs "http://localhost:$port" "$password" "${1:-}"
