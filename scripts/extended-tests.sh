#!/usr/bin/env bash
# Extended suites. They need Docker and nothing else: no VPS, public domain, or external account.
# Run locally during development; in CI only the nightly workflow runs them.
#
# Usage: scripts/extended-tests.sh [suite ...] [-- extra arguments for the suite]
#   scripts/extended-tests.sh                      all available suites
#   scripts/extended-tests.sh integration          PostgreSQL integration and acceptance tests
#   scripts/extended-tests.sh integration -- --filter "Case=M1-07"
#   scripts/extended-tests.sh e2e -- --grep M1-02  browser flows with Playwright (Chromium)
#   scripts/extended-tests.sh ops                  release image, Compose deployment, and installation checks
#   scripts/extended-tests.sh upgrade              updates from an earlier commit, failed migrations, rollback, and
#                                                  the PostgreSQL major move
#   scripts/extended-tests.sh conformance          the pinned pacanido conformance suite against a test share
#   scripts/extended-tests.sh client               the real pinned pacanido client against a test share (M4-11 to M4-13)
#   scripts/extended-tests.sh load                 capacity scenario with 100,000 videos and a measurement report (M6-08)
#   scripts/extended-tests.sh reference-provider   opt-in: basic S3 operations against the Bunny Storage test zone
#
# The reference-provider suite never runs by default. It reads the test zone's connection from
# .secrets/bunny-test.env or, when the checkout has none, ~/.config/pacanido-metashare/bunny-test.env, and reports
# "pending" when neither file exists. It never prints the file's contents.
#
# To add a suite, write a suite_<name> function below and add the name to AVAILABLE_SUITES.
set -euo pipefail

cd "$(dirname "$0")/.."
export DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1 DOTNET_CLI_UI_LANGUAGE=en
configuration="${CONFIGURATION:-Release}"
results="${RESULTS_DIR:-TestResults/extended}"

AVAILABLE_SUITES=(integration e2e ops upgrade conformance client load)
OPT_IN_SUITES=(reference-provider)

usage() {
  echo "Usage: $0 [suite ...] [-- extra arguments]" >&2
  echo "Available suites: ${AVAILABLE_SUITES[*]}" >&2
  echo "Opt-in suites (only when named): ${OPT_IN_SUITES[*]}" >&2
}

# The reference provider check needs credentials, the conformance test the pinned pacanido files, the client tests the
# pinned pacanido image, and the load scenario a quiet machine for several minutes; each runs only in its own suite, so
# the integration suite always excludes them, also when the caller passes a filter.
reference_exclusion="Suite!=reference-provider&Suite!=conformance&Suite!=client&Suite!=load"

suite_integration() {
  local args=() filter="" next_is_filter=false
  for arg in "$@"; do
    if $next_is_filter; then filter="$arg"; next_is_filter=false; continue; fi
    case "$arg" in
      --filter) next_is_filter=true ;;
      --filter=*) filter="${arg#--filter=}" ;;
      *) args+=("$arg") ;;
    esac
  done
  if [[ -n "$filter" ]]; then filter="($filter)&$reference_exclusion"; else filter="$reference_exclusion"; fi
  dotnet test tests/Metashare.Extended.Tests \
    --configuration "$configuration" \
    --results-directory "$results/integration" \
    --logger "trx;LogFileName=integration.trx" \
    --logger "console;verbosity=normal" \
    --filter "$filter" \
    ${args[@]+"${args[@]}"}
}

# --- reference-provider suite: optional check against the Bunny Storage test zone (opt-in, never by default) ---
suite_reference-provider() {
  local file=""
  if [[ -f .secrets/bunny-test.env ]]; then
    file=.secrets/bunny-test.env
  elif [[ -f "$HOME/.config/pacanido-metashare/bunny-test.env" ]]; then
    file="$HOME/.config/pacanido-metashare/bunny-test.env"
  else
    echo "Reference provider check: pending (no credentials file)."
    return 0
  fi
  # Read only the expected names, without evaluating the file and without printing any value.
  local name value
  while IFS='=' read -r name value || [[ -n "$name" ]]; do
    name="${name#export }"
    name="${name//[[:space:]]/}"
    case "$name" in
      METASHARE_TEST_S3_ENDPOINT|METASHARE_TEST_S3_REGION|METASHARE_TEST_S3_BUCKET|METASHARE_TEST_S3_ACCESS_KEY|METASHARE_TEST_S3_SECRET_KEY|METASHARE_TEST_S3_PATH_STYLE)
        value="${value%$'\r'}"
        value="${value#\"}"; value="${value%\"}"
        value="${value#\'}"; value="${value%\'}"
        export "$name=$value"
        ;;
    esac
  done < "$file"
  if dotnet test tests/Metashare.Extended.Tests \
      --configuration "$configuration" \
      --results-directory "$results/reference-provider" \
      --logger "console;verbosity=minimal" \
      --filter "Suite=reference-provider" \
      "$@"; then
    echo "Reference provider check: pass."
  else
    echo "Reference provider check: fail."
    return 1
  fi
}
# --- end of reference-provider suite ---

# --- conformance suite: the unmodified pinned pacanido conformance suite (decision record 0023) ---
# Fetches the pinned files into .cache/pacanido/<commit>/ (checksums verified), starts a test share with the Signal
# fixture, and runs tests/metadata-source-contract.py --url against it in a python container on the host network.
# METASHARE_TEST_CONFORMANCE_PORT chooses the loopback port of the share (default: a free port).
suite_conformance() {
  local refs
  refs="$(scripts/fetch-pacanido-refs.sh)"
  METASHARE_TEST_PACANIDO_REFS="$PWD/$refs" dotnet test tests/Metashare.Extended.Tests \
    --configuration "$configuration" \
    --results-directory "$results/conformance" \
    --logger "trx;LogFileName=conformance.trx" \
    --logger "console;verbosity=normal" \
    --filter "Suite=conformance" \
    "$@"
}
# --- end of conformance suite ---

# --- client suite: the real pinned pacanido client against a test share (M4-11 to M4-13, decision record 0023) ---
# Builds pacanido 0.1.0-rc.29 unmodified from the pinned commit (scripts/build-pacanido-client.sh), then runs the tests of
# Suite=client. Each test starts a share, exposes it on a loopback port, and starts a fresh pacanido container on the host
# network with synthetic media. pacanido instances use loopback ports from METASHARE_TEST_CLIENT_PORT (default 5540) up
# to 19 above it; give a second run on the same machine another range. Each run tags the image and labels its
# containers with a run ID of its own, so it removes only what it created and never touches a concurrent run. The image
# tag is removed afterwards unless METASHARE_TEST_KEEP_PACANIDO_IMAGE=1 or METASHARE_TEST_PACANIDO_IMAGE names an image
# of the caller's; Docker's build cache keeps the next build short.
suite_client() {
  local image status=0 run own_image=0
  run="$(date +%s)-$$-$RANDOM"
  if [[ -z "${METASHARE_TEST_PACANIDO_IMAGE:-}" ]]; then
    own_image=1
    image="$(METASHARE_TEST_PACANIDO_IMAGE="metashare-test-pacanido:daa6daba603a-run-$run" scripts/build-pacanido-client.sh)"
  else
    image="$(scripts/build-pacanido-client.sh)"
  fi
  METASHARE_TEST_PACANIDO_IMAGE="$image" METASHARE_TEST_CLIENT_RUN="$run" dotnet test tests/Metashare.Extended.Tests \
    --configuration "$configuration" \
    --results-directory "$results/client" \
    --logger "trx;LogFileName=client.trx" \
    --logger "console;verbosity=normal" \
    --filter "Suite=client" \
    "$@" || status=$?
  # A test that was interrupted can leave its pacanido container behind. Only this run's containers are removed.
  local leftover
  for leftover in $(docker ps --all --quiet --filter label=metashare.test=client --filter "label=metashare.test.run=$run"); do
    docker rm --force --volumes "$leftover" >/dev/null
  done
  if [[ "$own_image" == "1" && "${METASHARE_TEST_KEEP_PACANIDO_IMAGE:-0}" != "1" ]]; then
    docker image rm "$image" >/dev/null || true
  fi
  return $status
}
# --- end of client suite ---

# --- load suite: the M6-08 capacity scenario (decision record 0031) ---
# Writes 100,000 published videos straight to a PostgreSQL container with default settings, then runs 100 browsing
# sessions, parallel batch lookups, and contributions with reviews at once against an in-process share. It writes
# load-report.md with latency, outcomes, concurrency, storage, hardware, and versions, and fails on unexpected responses
# or broken invariants, never on a latency threshold. Run it on a machine that is otherwise quiet. Optional:
# METASHARE_LOAD_SECONDS (traffic duration, default 180), METASHARE_LOAD_VIDEOS (default 100000), METASHARE_LOAD_SESSIONS
# (default 100), METASHARE_LOAD_LOOKUP_CLIENTS (default 10), METASHARE_TEST_LOAD_POSTGRES_PORT (fixed host port).
suite_load() {
  local dir="$results/load"
  mkdir -p "$dir"
  [[ "$dir" == /* ]] || dir="$PWD/$dir"
  METASHARE_LOAD_REPORT="${METASHARE_LOAD_REPORT:-$dir/load-report.md}" dotnet test tests/Metashare.Extended.Tests \
    --configuration "$configuration" \
    --results-directory "$dir" \
    --logger "trx;LogFileName=load.trx" \
    --logger "console;verbosity=normal" \
    --filter "Suite=load" \
    "$@"
}
# --- end of load suite ---

# --- e2e suite: browser flows against a disposable stack. See tests/e2e/run.sh. ---
suite_e2e() {
  RESULTS_DIR="$results" tests/e2e/run.sh "$@"
}
# --- end of e2e suite ---

# ---- ops suite: release image, Compose deployment, installation over HTTPS (tests/ops) ----------------------------
# Extra arguments select scenarios: image, cli, caddy, proxy, guide. Example: scripts/extended-tests.sh ops -- guide
suite_ops() {
  RESULTS_DIR="$results/ops" tests/ops/run.sh "$@"
}
# ---- end of ops suite ----------------------------------------------------------------------------------------------

# ---- upgrade suite: updates and recovery with the Compose deployment (tests/ops, decision record 0030) -------------
# Builds the release image of the checkout and of an earlier commit (OPS_UPGRADE_FROM, default the M4 milestone commit,
# fetched from origin when a shallow checkout lacks it), then runs the scenarios upgrade and pgmajor. Extra arguments
# select scenarios. Example: scripts/extended-tests.sh upgrade -- pgmajor
suite_upgrade() {
  if [[ $# -eq 0 ]]; then set -- upgrade pgmajor; fi
  RESULTS_DIR="$results/upgrade" tests/ops/run.sh "$@"
}
# ---- end of upgrade suite ------------------------------------------------------------------------------------------

suites=()
extra=()
while [[ $# -gt 0 ]]; do
  case "$1" in
    --) shift; extra=("$@"); break ;;
    -h|--help) usage; exit 0 ;;
    *) suites+=("$1"); shift ;;
  esac
done
if [[ ${#suites[@]} -eq 0 ]]; then
  suites=("${AVAILABLE_SUITES[@]}")
fi

for suite in "${suites[@]}"; do
  if [[ " ${AVAILABLE_SUITES[*]} ${OPT_IN_SUITES[*]} " != *" $suite "* ]]; then
    echo "Unknown suite: $suite" >&2
    usage
    exit 2
  fi
done

if [[ "${suites[*]}" != "reference-provider" ]] && ! docker info >/dev/null 2>&1; then
  echo "Docker is not reachable. The extended suites start PostgreSQL and other services in containers." >&2
  exit 3
fi

for suite in "${suites[@]}"; do
  printf '\n==> Extended suite: %s\n' "$suite"
  "suite_$suite" ${extra[@]+"${extra[@]}"}
done

printf '\nExtended suites passed: %s\n' "${suites[*]}"
