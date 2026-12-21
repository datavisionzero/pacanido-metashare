#!/usr/bin/env bash
# Builds the draft 4 client for local interoperability tests (decision 0051).
# Fetch the pinned commit into .cache/pacanido-src/<commit>/ and verify the checkout
# before building pacanido's unmodified Dockerfile. No sibling checkout is needed.
# The released Metadata Source reference stays in fetch-pacanido-refs.sh.
# Print the image tag on success and send build output to stderr.
set -euo pipefail

cd "$(dirname "$0")/.."

if (( $# != 0 )); then
  echo "Usage: $0" >&2
  exit 2
fi
COMMIT="61fe62a3e1e6559f618f80734e89da8d0debde40"
REPOSITORY="https://github.com/datavisionzero/pacanido.git"
DEST=".cache/pacanido-src/${COMMIT}"
TAG="${COMMIT:0:12}${METASHARE_TEST_CLIENT_RUN:+-run-$METASHARE_TEST_CLIENT_RUN}"
IMAGE="${METASHARE_TEST_PACANIDO_IMAGE:-metashare-test-pacanido:$TAG}"

if docker image inspect "$IMAGE" >/dev/null 2>&1; then
  if [[ "$(docker image inspect --format '{{ index .Config.Labels "org.opencontainers.image.revision" }}' "$IMAGE")" != "$COMMIT" ]]; then
    echo "Image $IMAGE does not identify the pinned pacanido commit $COMMIT. Choose a different test tag." >&2
    exit 1
  fi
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
  --build-arg "PACANIDO_VERSION=dev-${COMMIT:0:12}" \
  --build-arg "PACANIDO_REVISION=${COMMIT}" \
  "$DEST" >&2
echo "$IMAGE"
