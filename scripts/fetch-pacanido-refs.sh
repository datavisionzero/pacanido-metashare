#!/usr/bin/env bash
# Downloads the pinned pacanido reference files (Metadata Source 1.0.0-draft.8, pacanido 0.1.0-rc.29) into the
# git-ignored .cache/pacanido/<commit>/ and verifies their SHA-256 checksums. No sibling checkout is needed.
# Prints the cache directory on success. Existing files with the right checksum are not downloaded again.
set -euo pipefail

cd "$(dirname "$0")/.."

COMMIT="daa6daba603aa6730abb2e0ded95e8aec8b38c1e"
BASE_URL="https://raw.githubusercontent.com/datavisionzero/pacanido/${COMMIT}"
DEST=".cache/pacanido/${COMMIT}"

# SHA-256 and path of every pinned file.
FILES=(
  "607b0a75183df1a5083dbee5884e3cb21ca9e3ea0cfa955b56df2f750f1f314c contracts/metadata-source-v1.md"
  "cdf8e9a15b8269d22dcc070abfa2e437d12478f4bc77db9ac24de84a8978318c contracts/metadata-source-v1.json"
  "b7eb901f2a6bcf843b0bd027b25bfdac05120a6566c4cc003eabf08d7463f913 contracts/sidecar-v1.schema.json"
  "eb3aa062fe0fbc7c9a859c5c0a00fce2b0c07c4dbe709868ba1b54ec460f11f9 examples/metadata-source/fixture.json"
  "6205f4a21176454f3d751d799eccd02b2a4b98c938652eccbd769e003f6c520c tests/metadata-source-contract.py"
  "516c723e196c125870fa99180b95663e7134daa5845221bf7bf6e9e31e04d671 PLUGINS.md"
  "4afc77ff9f5a4fab7a1798ab95a4dc8e5dd1bc1f8b9fb8a82ee99d9266578767 src/Pacanido/Profiles.cs"
)

sha256() {
  if command -v sha256sum >/dev/null 2>&1; then
    sha256sum "$1" | cut -d' ' -f1
  else
    shasum -a 256 "$1" | cut -d' ' -f1
  fi
}

failed=0
for entry in "${FILES[@]}"; do
  expected="${entry%% *}"
  path="${entry#* }"
  target="${DEST}/${path}"
  if [[ -f "$target" && "$(sha256 "$target")" == "$expected" ]]; then
    continue
  fi
  mkdir -p "$(dirname "$target")"
  curl --fail --silent --show-error --location --retry 3 --output "${target}.tmp" "${BASE_URL}/${path}"
  actual="$(sha256 "${target}.tmp")"
  if [[ "$actual" != "$expected" ]]; then
    echo "Checksum mismatch for ${path}: expected ${expected}, got ${actual}" >&2
    rm -f "${target}.tmp"
    failed=1
    continue
  fi
  mv "${target}.tmp" "$target"
done

if [[ $failed -ne 0 ]]; then
  exit 1
fi
echo "$DEST"
