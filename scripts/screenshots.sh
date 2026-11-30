#!/usr/bin/env bash
# Retakes docs/screenshots/ from the seed-demo org (Halden Group), the same pictures on every run:
#   scripts/screenshots.sh [name filter]      e.g. scripts/screenshots.sh today
# Needs Docker, the .NET SDK and Node. Starts a throwaway Postgres, seeds it with the server clock stopped at DEMO_NOW
# (Demo:Now, see src/Kept.Api/Demo/DemoClock.cs), runs the API and the web app on their own ports (KEPT_SCREENSHOTS_API_PORT,
# KEPT_SCREENSHOTS_WEB_PORT), shoots, and cleans up.
set -euo pipefail

root="$(cd "$(dirname "$0")/.." && pwd)"
export DEMO_NOW="${DEMO_NOW:-2026-12-03T08:30:00Z}" # Thursday 10:30 in Jerusalem: the demo week's busiest moment.
db_port="${KEPT_SCREENSHOTS_DB_PORT:-55439}"
api_port="${KEPT_SCREENSHOTS_API_PORT:-5180}"
web_port="${KEPT_SCREENSHOTS_WEB_PORT:-5181}"
container="kept-screenshots-db-$$"
started=false

# Both ports are checked free before anything starts, so whatever listens on them at the end is ours (dotnet run and
# npx each leave a child process that killing the parent doesn't stop).
cleanup() {
  if $started; then
    for port in "$api_port" "$web_port"; do lsof -ti "tcp:$port" -sTCP:LISTEN | xargs kill 2>/dev/null || true; done
  fi
  docker rm -f "$container" >/dev/null 2>&1 || true
}
trap cleanup EXIT

for port in "$api_port" "$web_port"; do
  if lsof -ti "tcp:$port" -sTCP:LISTEN >/dev/null 2>&1; then echo "Port $port is in use; stop what runs there first." >&2; exit 1; fi
done

echo "Starting Postgres on :$db_port"
docker run -d --rm --name "$container" -e POSTGRES_DB=kept -e POSTGRES_USER=kept -e POSTGRES_PASSWORD=kept -p "$db_port:5432" pgvector/pgvector:pg17 >/dev/null
until docker exec "$container" pg_isready -U kept -d kept >/dev/null 2>&1; do sleep 1; done

export ConnectionStrings__Postgres="Host=localhost;Port=$db_port;Database=kept;Username=kept;Password=kept"
export Demo__Now="$DEMO_NOW"
export Sources__RunnerEnabled=false # Nothing syncs or escalates while the pictures are taken.

echo "Seeding the demo org at $DEMO_NOW"
dotnet build "$root/src/Kept.Api" -v q -nologo >/dev/null
seed="$(dotnet run --no-build --project "$root/src/Kept.Api" -- seed-demo 2>&1)" || { echo "$seed" >&2; exit 1; }
password="$(grep -o 'password: [^ ]*' <<<"$seed" | cut -d' ' -f2)"

echo "Starting the API and the web app"
started=true
ASPNETCORE_ENVIRONMENT=Development ASPNETCORE_URLS="http://localhost:$api_port" \
  dotnet run --no-build --project "$root/src/Kept.Api" --no-launch-profile >/dev/null 2>&1 &
disown $!
(cd "$root/web" && KEPT_API="http://localhost:$api_port" npx vite --port "$web_port" --strictPort >/dev/null 2>&1) &
disown $!
until curl -sf "http://localhost:$api_port/health/live" >/dev/null; do sleep 1; done
until curl -sf "http://localhost:$web_port/" >/dev/null; do sleep 1; done

cd "$root/web"
npx playwright install chromium >/dev/null
node scripts/screenshots.mjs "http://localhost:$web_port" "$password" "${1:-}"
