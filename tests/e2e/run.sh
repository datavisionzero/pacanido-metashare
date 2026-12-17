#!/usr/bin/env bash
# Browser suite runner. Starts a disposable stack, runs the Playwright specs, and removes everything again, also when
# a step fails or the run is interrupted:
#
#   1. builds the web app and the private fixture host (tests/Metashare.TestHost) into a temporary directory,
#   2. starts PostgreSQL and an S3-compatible storage container (RustFS) in uniquely named containers on free local
#      ports; the storage gets throwaway keys generated for this run, and specs that need images give their share a
#      private bucket of its own (support/freshShare.ts),
#   3. starts the fixture host on a free port with a known setup code read from a file,
#   4. runs the specs against it with Chromium.
#
# The setup, membership, phone, and clock specs share that stack in order. Every other spec file starts its own fresh
# share: a new database in the same PostgreSQL container and its own fixture host process (support/freshShare.ts).
# Those files run in parallel workers, each worker on its own slice of the port range.
#
# Usage:
#   tests/e2e/run.sh [playwright arguments]   for example: tests/e2e/run.sh --grep M1-02
#   tests/e2e/run.sh --serve                  start the stack and keep it running until Ctrl+C (manual checks)
#
# Environment:
#   E2E_PORT_RANGE   ports to choose from for PostgreSQL and the server (default 5180-5199)
#   E2E_WEB_ROOT     use an existing web build instead of building web/ (directory with index.html)
#   E2E_KEEP=1       keep the temporary directory (logs, build output) after the run
#   E2E_WORKERS      parallel Playwright workers for the fresh-share specs (default 3)
#   RESULTS_DIR      where the HTML report and failure traces go (default TestResults/extended/e2e)
set -euo pipefail

here="$(cd "$(dirname "$0")" && pwd)"
repo="$(cd "$here/../.." && pwd)"
export DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1 DOTNET_CLI_UI_LANGUAGE=en

serve=0
if [[ "${1:-}" == "--serve" ]]; then
  serve=1
  shift
fi

work="$(mktemp -d "${TMPDIR:-/tmp}/metashare-e2e.XXXXXX")"
run_id="$(basename "$work" | tr -dc 'a-zA-Z0-9' | tr '[:upper:]' '[:lower:]')"
container="metashare-e2e-pg-$run_id"
storage_container="metashare-e2e-s3-$run_id"
server_pid=""

cleanup() {
  local status=$?
  if [[ -n "$server_pid" ]] && kill -0 "$server_pid" 2>/dev/null; then
    kill "$server_pid" 2>/dev/null || true
    wait "$server_pid" 2>/dev/null || true
  fi
  docker rm -f "$container" >/dev/null 2>&1 || true
  docker rm -f "$storage_container" >/dev/null 2>&1 || true
  if [[ $status -ne 0 && -f "$work/server.log" ]]; then
    echo "--- Last server log lines ---" >&2
    tail -n 40 "$work/server.log" >&2 || true
  fi
  if [[ "${E2E_KEEP:-0}" == "1" ]]; then
    echo "Kept $work" >&2
  else
    rm -rf "$work"
  fi
  exit "$status"
}
trap cleanup EXIT
trap 'exit 130' INT TERM

range="${E2E_PORT_RANGE:-5180-5199}"
range_start="${range%-*}"
range_end="${range#*-}"

port_in_use() {
  (exec 3<>"/dev/tcp/127.0.0.1/$1") 2>/dev/null
}

# Picks the first free port in the range that is not listed in the arguments.
free_port() {
  local port
  for ((port = range_start; port <= range_end; port++)); do
    if [[ " $* " == *" $port "* ]]; then continue; fi
    if ! port_in_use "$port"; then
      echo "$port"
      return 0
    fi
  done
  echo "No free port in $range. Set E2E_PORT_RANGE." >&2
  return 1
}

if ! docker info >/dev/null 2>&1; then
  echo "Docker is not reachable. The browser suite starts PostgreSQL and object storage in containers." >&2
  exit 3
fi

# ---- Dependencies of the suite itself ----
if [[ ! -d "$here/node_modules/@playwright/test" ]]; then
  npm --prefix "$here" ci --no-audit --no-fund
fi
(cd "$here" && npx playwright install --only-shell chromium >/dev/null)

# ---- Build ----
web_root="${E2E_WEB_ROOT:-}"
if [[ -z "$web_root" ]]; then
  echo "==> Building the web app"
  if [[ ! -d "$repo/web/node_modules" ]]; then
    npm --prefix "$repo/web" ci --no-audit --no-fund
  fi
  web_root="$work/web"
  (cd "$repo/web" && npx vite build --outDir "$web_root" --emptyOutDir --logLevel warn)
fi
if [[ ! -f "$web_root/index.html" ]]; then
  echo "No index.html in $web_root." >&2
  exit 2
fi

echo "==> Building the fixture host"
dotnet build "$repo/tests/Metashare.TestHost" --configuration Release --artifacts-path "$work/artifacts" \
  --nologo --verbosity quiet
host_dll="$work/artifacts/bin/Metashare.TestHost/release/metashare-testhost.dll"

# ---- PostgreSQL ----
pg_port="$(free_port)"
db_password="$(openssl rand -hex 16)"
echo "==> Starting PostgreSQL ($container on 127.0.0.1:$pg_port)"
docker run -d --rm --name "$container" \
  -e POSTGRES_USER=metashare -e POSTGRES_DB=metashare -e POSTGRES_PASSWORD="$db_password" \
  --shm-size=256m -p "127.0.0.1:${pg_port}:5432" postgres:18-alpine >/dev/null
for _ in $(seq 1 60); do
  if docker exec "$container" pg_isready -U metashare -d metashare >/dev/null 2>&1; then break; fi
  sleep 1
done

# ---- Object storage ----
# RustFS, as in the extended tests (decision record 0017). The keys exist only for this run and only in files of the
# temporary directory; they are passed to the container through its environment and to the shares by file.
storage_image="rustfs/rustfs:1.0.4"
s3_port="$(free_port "$pg_port")"
(umask 077 && printf 'e2e%s' "$(openssl rand -hex 8)" >"$work/s3-access-key" && openssl rand -hex 20 | tr -d '\n' >"$work/s3-secret-key")
echo "==> Starting object storage ($storage_container on 127.0.0.1:$s3_port)"
docker run -d --rm --name "$storage_container" \
  -e RUSTFS_ACCESS_KEY="$(cat "$work/s3-access-key")" -e RUSTFS_SECRET_KEY="$(cat "$work/s3-secret-key")" \
  -p "127.0.0.1:${s3_port}:9000" "$storage_image" /data >/dev/null
for _ in $(seq 1 60); do
  if curl -fsS "http://127.0.0.1:${s3_port}/health" >/dev/null 2>&1; then break; fi
  sleep 1
done

# ---- Server ----
setup_code_file="$work/setup-code"
(umask 077 && openssl rand -hex 12 >"$setup_code_file")
# Another suite on this machine chooses from the same port range. If its server takes the port between the probe and
# our start, ours fails to bind while theirs answers the readiness probe. The fixture host therefore reports the
# instance value it was started with, and a port answered by someone else is skipped.
instance="$(openssl rand -hex 12)"
tried_ports=""
ready=0
for _attempt in 1 2 3 4 5; do
  http_port="$(free_port "$pg_port" "$s3_port" $tried_ports)"
  tried_ports="$tried_ports $http_port"
  base_url="http://127.0.0.1:${http_port}"

  echo "==> Starting the fixture host on $base_url"
  METASHARE_DATABASE_HOST=127.0.0.1 \
  METASHARE_DATABASE_PORT="$pg_port" \
  METASHARE_DATABASE_PASSWORD="$db_password" \
  METASHARE_HTTP_PORT="$http_port" \
  METASHARE_PUBLIC_URL="$base_url" \
  METASHARE_WEB_ROOT="$web_root" \
  METASHARE_SETUP_CODE_FILE="$setup_code_file" \
  METASHARE_TEST_HOST_INSTANCE="$instance" \
  ASPNETCORE_ENVIRONMENT=Production \
    dotnet "$host_dll" >"$work/server.log" 2>&1 &
  server_pid=$!

  foreign=0
  for _ in $(seq 1 120); do
    if curl -fsS "$base_url/readyz" >/dev/null 2>&1; then
      answering="$(curl -fsS "$base_url/test-host/instance" 2>/dev/null || true)"
      if [[ "$answering" == *"\"$instance\""* ]]; then
        ready=1
      else
        foreign=1
      fi
      break
    fi
    if ! kill -0 "$server_pid" 2>/dev/null; then
      break
    fi
    sleep 0.5
  done
  if [[ $ready -eq 1 ]]; then break; fi
  if kill -0 "$server_pid" 2>/dev/null; then
    kill "$server_pid" 2>/dev/null || true
    wait "$server_pid" 2>/dev/null || true
  fi
  if [[ $foreign -eq 1 ]]; then
    echo "Port $http_port is answered by another server; trying the next port." >&2
    continue
  fi
  # The port may have been taken between the probe and the start; any other failure shows in the log.
  if grep -qi "address already in use" "$work/server.log" 2>/dev/null; then
    echo "Port $http_port was taken during startup; trying the next port." >&2
    continue
  fi
  echo "The server stopped during startup or did not become ready." >&2
  exit 1
done
if [[ $ready -ne 1 ]]; then
  echo "The server did not become ready." >&2
  exit 1
fi

export E2E_BASE_URL="$base_url"
export E2E_SETUP_CODE_FILE="$setup_code_file"
# What support/freshShare.ts needs to start further shares next to this one.
export E2E_HOST_DLL="$host_dll"
export E2E_WEB_ROOT_DIR="$web_root"
export E2E_WORK_DIR="$work"
export E2E_PG_CONTAINER="$container"
export E2E_PG_PORT="$pg_port"
(umask 077 && printf '%s' "$db_password" >"$work/db-password")
export E2E_PG_PASSWORD_FILE="$work/db-password"
export E2E_PORT_RANGE="$range"
export E2E_RESERVED_PORTS="$pg_port $http_port $s3_port"
export E2E_S3_ENDPOINT="http://127.0.0.1:${s3_port}"
export E2E_S3_REGION="us-east-1"
export E2E_S3_ACCESS_KEY_FILE="$work/s3-access-key"
export E2E_S3_SECRET_KEY_FILE="$work/s3-secret-key"

if [[ $serve -eq 1 ]]; then
  echo "Serving $base_url. The setup code is in $setup_code_file. Press Ctrl+C to stop."
  wait "$server_pid"
  exit 0
fi

results="${RESULTS_DIR:-$repo/TestResults/extended}/e2e"
case "$results" in /*) ;; *) results="$PWD/$results" ;; esac
mkdir -p "$results"
export E2E_RESULTS_DIR="$results"

echo "==> Running the browser specs"
(cd "$here" && npx playwright test "$@")
