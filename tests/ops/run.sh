#!/usr/bin/env bash
# Ops suite: builds the release image from this checkout and installs disposable shares with the Compose files in
# deploy/, the way docs/Deployment.md tells an operator or AI agent to. Needs Docker with Compose, curl, jq, and
# openssl. No public domain, DNS record, VPS, or external account: HTTPS uses Caddy's local certificate authority and,
# for the existing-proxy mode, a throwaway nginx with a certificate from a throwaway local authority.
#
# Usage: tests/ops/run.sh [scenario ...]
#   scenarios: image (build and image checks), cli (command surface), caddy (bundled Caddy), proxy (existing proxy,
#   followed by backup create, verify, and restore into a fresh volume)
#   default: all, in that order
#
# Environment:
#   OPS_IMAGE=<ref>     use an existing release image instead of building one (skips the testhost build check)
#   OPS_KEEP_IMAGE=1    keep the images this run built
#   OPS_KEEP_WORK=1     keep the work directory (holds throwaway secrets of the disposable shares)
#   RESULTS_DIR=<dir>   where summary.txt goes (default TestResults/extended/ops)
#   Host ports (all on 127.0.0.1): OPS_CADDY_HTTP_PORT=18480 OPS_CADDY_HTTPS_PORT=18443 OPS_APP_PORT=18490
#   OPS_PROXY_HTTPS_PORT=18491
#
# Every container, network, and volume the run creates is removed on exit, also after a failure.
set -euo pipefail

OPS_ROOT=$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)
REPO_ROOT=$(cd "$OPS_ROOT/../.." && pwd)
# shellcheck source=lib.sh
source "$OPS_ROOT/lib.sh"
# shellcheck source=image.sh
source "$OPS_ROOT/image.sh"
# shellcheck source=caddy.sh
source "$OPS_ROOT/caddy.sh"
# shellcheck source=proxy.sh
source "$OPS_ROOT/proxy.sh"
# shellcheck source=backup.sh
source "$OPS_ROOT/backup.sh"

for tool in docker curl jq openssl; do
  command -v "$tool" >/dev/null || { echo "The ops suite needs $tool." >&2; exit 3; }
done
docker compose version >/dev/null 2>&1 || { echo "The ops suite needs Docker Compose v2 (docker compose)." >&2; exit 3; }

RUN_ID="$(date +%Y%m%d%H%M%S)-$RANDOM"
RESULTS_DIR="${RESULTS_DIR:-$REPO_ROOT/TestResults/extended/ops}"
mkdir -p "$RESULTS_DIR"
SUMMARY="$RESULTS_DIR/summary.txt"
umask 077
WORK=$(mktemp -d "${TMPDIR:-/tmp}/metashare-ops.XXXXXX")
OUT_DIR="$WORK/out"
mkdir -p "$OUT_DIR"
trap cleanup EXIT
trap 'exit 130' INT TERM

CADDY_HTTP_PORT="${OPS_CADDY_HTTP_PORT:-18480}"
CADDY_HTTPS_PORT="${OPS_CADDY_HTTPS_PORT:-18443}"
APP_PORT="${OPS_APP_PORT:-18490}"
PROXY_HTTPS_PORT="${OPS_PROXY_HTTPS_PORT:-18491}"
CURL_IMAGE="curlimages/curl:8.24.0"
NGINX_IMAGE="nginx:1.30-alpine"
SHARE_HOST="metashare.test"
OPS_VERSION="0.0.0-ops.$(date +%Y%m%d%H%M%S)"

{
  printf 'Ops suite run %s\n' "$RUN_ID"
  printf 'Checkout: %s\n' "$(git -C "$REPO_ROOT" rev-parse --short HEAD 2>/dev/null || echo unknown)"
  printf 'Docker: %s, %s\n' "$(docker version --format '{{.Server.Version}}' 2>/dev/null)" "$(docker info --format '{{.OperatingSystem}} {{.Architecture}}' 2>/dev/null)"
  printf 'Compose: %s\n' "$(docker compose version --short 2>/dev/null)"
} >"$SUMMARY"

scenarios=("$@")
if [[ ${#scenarios[@]} -eq 0 ]]; then
  scenarios=(image cli caddy proxy)
fi
for scenario in "${scenarios[@]}"; do
  case "$scenario" in
    image | cli | caddy | proxy) ;;
    *) echo "Unknown scenario: $scenario (image, cli, caddy, proxy)" >&2; exit 2 ;;
  esac
done

prepare_image
for scenario in "${scenarios[@]}"; do
  case "$scenario" in
    image) scenario_image ;;
    cli) scenario_cli; source "$OPS_ROOT/offline.sh"; scenario_offline ;;
    caddy) scenario_caddy ;;
    proxy) scenario_proxy ;;
  esac
done
