#!/usr/bin/env bash
# Local development server. Starts a disposable PostgreSQL container (data kept in a Docker volume) and runs the
# Metashare server on http://localhost:5080, where the web app's Vite dev server (port 5173) forwards /api.
#
# Usage:
#   scripts/dev-server.sh                 start PostgreSQL and the server
#   scripts/dev-server.sh setup code      run a CLI command against the same database
#   scripts/dev-server.sh --reset         delete the development database volume first
set -euo pipefail

cd "$(dirname "$0")/.."
export DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1

CONTAINER=metashare-dev-postgres
VOLUME=metashare-dev-pgdata
PORT=55432
# A throwaway password for a database that listens only on 127.0.0.1. Never reuse it anywhere else.
DEV_DB_PASSWORD=metashare-dev-only

if [[ "${1:-}" == "--reset" ]]; then
  docker rm -f "$CONTAINER" >/dev/null 2>&1 || true
  docker volume rm "$VOLUME" >/dev/null 2>&1 || true
  shift
fi

if ! docker start "$CONTAINER" >/dev/null 2>&1; then
  docker run -d --name "$CONTAINER" \
    -e POSTGRES_USER=metashare -e POSTGRES_DB=metashare -e POSTGRES_PASSWORD="$DEV_DB_PASSWORD" \
    --shm-size=256m -p "127.0.0.1:${PORT}:5432" -v "${VOLUME}:/var/lib/postgresql" postgres:18-alpine >/dev/null
fi

export METASHARE_DATABASE_HOST=127.0.0.1
export METASHARE_DATABASE_PORT="$PORT"
export METASHARE_DATABASE_PASSWORD="$DEV_DB_PASSWORD"
export METASHARE_HTTP_PORT="${METASHARE_HTTP_PORT:-5080}"
export METASHARE_PUBLIC_URL="${METASHARE_PUBLIC_URL:-http://localhost:5173}"
export METASHARE_WEB_ROOT="${METASHARE_WEB_ROOT:-$PWD/web/dist}"

exec dotnet run --project src/Metashare.Server -- "$@"
