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
#   scripts/extended-tests.sh conformance          the pinned pacanido conformance suite against a test share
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

AVAILABLE_SUITES=(integration e2e ops conformance)
OPT_IN_SUITES=(reference-provider)
PLANNED_SUITES=(load)

usage() {
  echo "Usage: $0 [suite ...] [-- extra arguments]" >&2
  echo "Available suites: ${AVAILABLE_SUITES[*]}" >&2
  echo "Opt-in suites (only when named): ${OPT_IN_SUITES[*]}" >&2
  echo "Planned suites (not available yet): ${PLANNED_SUITES[*]}" >&2
}

# The reference provider check needs credentials and the conformance test needs the pinned pacanido files; each runs
# only in its own suite, so the integration suite always excludes both, also when the caller passes a filter.
reference_exclusion="Suite!=reference-provider&Suite!=conformance"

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
  if [[ " ${AVAILABLE_SUITES[*]} ${OPT_IN_SUITES[*]} " != *" $suite "* ]]; then
    if [[ " ${PLANNED_SUITES[*]} " == *" $suite "* ]]; then
      echo "The $suite suite is not available yet." >&2
    else
      echo "Unknown suite: $suite" >&2
    fi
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
