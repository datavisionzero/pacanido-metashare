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
#
# To add a suite, write a suite_<name> function below and add the name to AVAILABLE_SUITES.
set -euo pipefail

cd "$(dirname "$0")/.."
export DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1 DOTNET_CLI_UI_LANGUAGE=en
configuration="${CONFIGURATION:-Release}"
results="${RESULTS_DIR:-TestResults/extended}"

AVAILABLE_SUITES=(integration e2e ops)
PLANNED_SUITES=(conformance load)

usage() {
  echo "Usage: $0 [suite ...] [-- extra arguments]" >&2
  echo "Available suites: ${AVAILABLE_SUITES[*]}" >&2
  echo "Planned suites (not available yet): ${PLANNED_SUITES[*]}" >&2
}

suite_integration() {
  dotnet test tests/Metashare.Extended.Tests \
    --configuration "$configuration" \
    --results-directory "$results/integration" \
    --logger "trx;LogFileName=integration.trx" \
    --logger "console;verbosity=normal" \
    "$@"
}

# --- e2e suite: browser flows against a disposable stack. See tests/e2e/run.sh. ---
suite_e2e() {
  RESULTS_DIR="$results" tests/e2e/run.sh "$@"
}
# --- end of e2e suite ---

# ---- ops suite: release image, Compose deployment, installation over HTTPS (tests/ops) ----------------------------
# Extra arguments select scenarios: image, cli, caddy, proxy. Example: scripts/extended-tests.sh ops -- caddy
suite_ops() {
  RESULTS_DIR="$results/ops" tests/ops/run.sh "$@"
}
# ---- end of ops suite ----------------------------------------------------------------------------------------------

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
  if [[ " ${AVAILABLE_SUITES[*]} " != *" $suite "* ]]; then
    if [[ " ${PLANNED_SUITES[*]} " == *" $suite "* ]]; then
      echo "The $suite suite is not available yet." >&2
    else
      echo "Unknown suite: $suite" >&2
    fi
    usage
    exit 2
  fi
done

if ! docker info >/dev/null 2>&1; then
  echo "Docker is not reachable. The extended suites start PostgreSQL and other services in containers." >&2
  exit 3
fi

for suite in "${suites[@]}"; do
  printf '\n==> Extended suite: %s\n' "$suite"
  "suite_$suite" ${extra[@]+"${extra[@]}"}
done

printf '\nExtended suites passed: %s\n' "${suites[*]}"
