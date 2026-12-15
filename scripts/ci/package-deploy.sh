#!/usr/bin/env bash
# Packages the Compose configuration of a release (decision record 0029).
#
#   scripts/ci/package-deploy.sh VERSION IMAGE OUT_DIR
#   scripts/ci/package-deploy.sh 0.1.0-rc.2 ghcr.io/datavisionzero/pacanido-metashare dist
#
# Copies the files of deploy/ that Git tracks (never an operator's local .env, secrets, or backups), pins the
# application image in compose.yaml to IMAGE:VERSION, and checks with `docker compose config` that every supported
# combination (bundled Caddy, existing proxy, each with and without object storage) resolves the app service to that
# exact image. Writes to OUT_DIR:
#
#   metashare-deploy-VERSION.tar.gz   the directory metashare-VERSION/ with every deployment file
#   compose.yaml                      the pinned compose.yaml on its own
#   SHA256SUMS                        checksums of both files
#
# Needs Git, Node.js, and the Docker CLI with the Compose plugin; `docker compose config` needs no running daemon.
set -euo pipefail

if [[ $# -ne 3 ]]; then
  echo "Usage: $0 VERSION IMAGE OUT_DIR" >&2
  exit 2
fi
version="$1" image="$2" out="$3"
root="$(cd "$(dirname "$0")/../.." && pwd)"

if ! node "$root/scripts/ci/release-tags.mjs" --tag "v$version" --existing /dev/null >/dev/null 2>&1; then
  echo "\"$version\" is not a release version (X.Y.Z or X.Y.Z-rc.N)." >&2
  exit 2
fi
reference="$image:$version"

work="$(mktemp -d)"
trap 'rm -rf "$work"' EXIT
bundle="$work/metashare-$version"
mkdir -p "$bundle"

# Only tracked files, so nothing an operator or a test created next to the Compose files can end up in the release.
(cd "$root" && git ls-files -z -- deploy) | while IFS= read -r -d '' file; do
  mkdir -p "$bundle/$(dirname "${file#deploy/}")"
  cp "$root/$file" "$bundle/${file#deploy/}"
done
[[ -f "$bundle/compose.yaml" ]] || { echo "deploy/compose.yaml is missing." >&2; exit 1; }

node "$root/scripts/ci/pin-compose.mjs" --pin "$reference" "$bundle/compose.yaml"
pinned="$(node "$root/scripts/ci/pin-compose.mjs" --read "$bundle/compose.yaml")"
if [[ "$pinned" != "$reference" ]]; then
  echo "compose.yaml pins $pinned instead of $reference." >&2
  exit 1
fi

# Resolve each supported combination like an operator would: example.env as .env and empty protected files.
check="$work/check"
for files in compose.yaml:compose.caddy.yaml compose.yaml:compose.proxy.yaml \
  compose.yaml:compose.caddy.yaml:compose.storage.yaml compose.yaml:compose.proxy.yaml:compose.storage.yaml; do
  rm -rf "$check"
  cp -R "$bundle" "$check"
  mkdir -p "$check/secrets"
  touch "$check/secrets/db_password" "$check/secrets/setup_code" "$check/secrets/s3_access_key" "$check/secrets/s3_secret_key"
  {
    grep -v '^COMPOSE_FILE=' "$check/example.env"
    echo "COMPOSE_FILE=$files"
    echo "METASHARE_S3_ENDPOINT=https://storage.example.com"
    echo "METASHARE_S3_REGION=example-region"
    echo "METASHARE_S3_BUCKET=metashare-images"
  } >"$check/.env"
  if ! images="$(cd "$check" && docker compose config --images 2>"$work/config.err")"; then
    echo "docker compose config failed for $files:" >&2
    cat "$work/config.err" >&2
    exit 1
  fi
  if ! grep -qxF "$reference" <<<"$images"; then
    echo "With $files the app service does not resolve to $reference:" >&2
    echo "$images" >&2
    exit 1
  fi
  echo "docker compose config: $files resolves the app image to $reference"
done

mkdir -p "$out"
out="$(cd "$out" && pwd)"
archive="metashare-deploy-$version.tar.gz"
rm -f "$out/$archive" "$out/compose.yaml" "$out/SHA256SUMS"
(cd "$work" && tar -czf "$out/$archive" "metashare-$version")
cp "$bundle/compose.yaml" "$out/compose.yaml"
if command -v sha256sum >/dev/null; then
  (cd "$out" && sha256sum "$archive" compose.yaml >SHA256SUMS)
else
  (cd "$out" && shasum -a 256 "$archive" compose.yaml >SHA256SUMS)
fi
echo "Packaged $out/$archive, $out/compose.yaml, and $out/SHA256SUMS"
