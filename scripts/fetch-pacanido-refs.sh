#!/usr/bin/env bash
# Downloads the pinned pacanido reference files (Metadata Source 1.0.0-draft.9, pacanido 0.5.0) into the
# git-ignored .cache/pacanido/<commit>/ and verifies their SHA-256 checksums. No sibling checkout is needed.
# Prints the cache directory on success. Existing files with the right checksum are not downloaded again.
set -euo pipefail

cd "$(dirname "$0")/.."

COMMIT="8ce9300a5d618ad9a75e8eccdd2ea29325dc25c2"
BASE_URL="https://raw.githubusercontent.com/datavisionzero/pacanido/${COMMIT}"
DEST=".cache/pacanido/${COMMIT}"

# SHA-256 and path of every pinned file.
FILES=(
  "def2df85dd3bc8a01ec310f697de7b02f7d01e3b8b89a96c63b54d38abb0f557 contracts/metadata-source-v1.md"
  "fc507157aa697f84a0528da7925258ed58a6bcd7eb2c4790ac7de2acdb665b6b contracts/metadata-source-v1.json"
  "707a39abafd5eb61171ffa09925e32c8bea611e7f29c58eacac1376e174c9545 contracts/sidecar-v1.schema.json"
  "eb3aa062fe0fbc7c9a859c5c0a00fce2b0c07c4dbe709868ba1b54ec460f11f9 examples/metadata-source/fixture.json"
  "3e7d52d0faaf1cb262077aeed6195dd9cddb3c32cc8e6713357e458d0e004b76 tests/metadata-source-contract.py"
  "076b68ba463e1d70c931f579f2fabe7f977bece5229ee073349a0be7f83dc89b PLUGINS.md"
  "07a575153d8184a6de591b68aeb37267b7be76a404723f55a0a07e857341d021 src/Pacanido/Profiles.cs"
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
