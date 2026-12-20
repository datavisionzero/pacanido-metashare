#!/usr/bin/env bash
# Builds the pinned pacanido Metadata Source baseline or index and observation client as a local Docker image for the client
# interoperability suite. Fetches exactly the pinned commit from the public repository into the git-ignored
# .cache/pacanido-src/<commit>/, checks that the checkout is that commit with no local change, and builds pacanido's own
# Dockerfile unmodified. No sibling checkout is needed and nothing of pacanido is copied into this repository.
# Prints the image tag on success; build output goes to stderr. An existing image with that tag is reused.
set -euo pipefail

cd "$(dirname "$0")/.."

case "${1:-baseline}" in
  baseline)
    COMMIT="daa6daba603aa6730abb2e0ded95e8aec8b38c1e"
    VERSION="0.1.0-rc.29"
    ;;
  sender)
    COMMIT="8ce9300a5d618ad9a75e8eccdd2ea29325dc25c2"
    VERSION="0.5.0"
    ;;
  *) echo "Usage: $0 [baseline|sender]" >&2; exit 2 ;;
esac
REPOSITORY="https://github.com/datavisionzero/pacanido.git"
DEST=".cache/pacanido-src/${COMMIT}"
IMAGE="${METASHARE_TEST_PACANIDO_IMAGE:-metashare-test-pacanido:${COMMIT:0:12}}"

if docker image inspect "$IMAGE" >/dev/null 2>&1 \
  && [[ "$(docker image inspect --format '{{ index .Config.Labels "org.opencontainers.image.revision" }}' "$IMAGE")" == "$COMMIT" ]]; then
  echo "$IMAGE"
  exit 0
fi

if [[ ! -d "$DEST/.git" || "$(git -C "$DEST" rev-parse HEAD 2>/dev/null)" != "$COMMIT" ]]; then
  rm -rf "$DEST"
  mkdir -p "$DEST"
  git -C "$DEST" init --quiet
  git -C "$DEST" fetch --quiet --depth 1 "$REPOSITORY" "$COMMIT"
  git -C "$DEST" -c advice.detachedHead=false checkout --quiet FETCH_HEAD
fi
# Git names the commit by the hash of its content, so a matching HEAD and a clean tree are the pinned sources.
if [[ "$(git -C "$DEST" rev-parse HEAD)" != "$COMMIT" || -n "$(git -C "$DEST" status --porcelain)" ]]; then
  echo "The pacanido checkout in $DEST is not the clean pinned commit $COMMIT." >&2
  exit 1
fi

docker build \
  --tag "$IMAGE" \
  --build-arg "PACANIDO_VERSION=${VERSION}" \
  --build-arg "PACANIDO_REVISION=${COMMIT}" \
  "$DEST" >&2
echo "$IMAGE"
