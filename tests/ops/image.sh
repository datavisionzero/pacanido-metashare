# shellcheck shell=bash disable=SC2034,SC2153
# Image build and command-surface checks. Sourced by run.sh.

# Builds the release image from the checkout unless OPS_IMAGE names one.
prepare_image() {
  if [[ -n "${OPS_IMAGE:-}" ]]; then
    IMAGE="$OPS_IMAGE"
    IMAGE_VERSION="$(docker run --rm "$IMAGE" version)"
    step "Use the existing image $IMAGE ($IMAGE_VERSION)"
    BUILT_IMAGE=0
    return
  fi
  IMAGE="metashare-ops:$RUN_ID"
  IMAGE_VERSION="$OPS_VERSION"
  BUILT_IMAGE=1
  step "Build the release image from the checkout (version $IMAGE_VERSION)"
  LAST_CAPTURE=build-release
  if ! docker build --target release --build-arg "METASHARE_VERSION=$IMAGE_VERSION" -t "$IMAGE" "$REPO_ROOT" \
    >"$OUT_DIR/build-release.out" 2>&1; then
    tail -n 60 "$OUT_DIR/build-release.out" >&2
    fail "docker build --target release failed"
  fi
  IMAGES_TO_REMOVE+=("$IMAGE")
  pass "release image builds natively ($(docker image inspect -f '{{.Os}}/{{.Architecture}}' "$IMAGE"))"
}

scenario_image() {
  step "Release image contents"
  capture version docker run --rm "$IMAGE" version
  expect_rc 0 "metashare version runs"
  expect_eq "$(out version)" "$IMAGE_VERSION" "metashare version reports the version baked in at build time"

  capture version-json docker run --rm "$IMAGE" version --json
  expect_json version-json ".version == \"$IMAGE_VERSION\"" "metashare version --json reports the same version"

  capture whoami docker run --rm --entrypoint id "$IMAGE" -u
  expect_eq "$(out whoami)" "1654" "the image runs as the non-root user 1654"

  capture which docker run --rm --entrypoint sh "$IMAGE" -c 'command -v metashare'
  expect_eq "$(out which)" "/usr/local/bin/metashare" "metashare is on the PATH"

  capture webroot docker run --rm --entrypoint sh "$IMAGE" -c 'test -f /app/wwwroot/index.html && ls /app/wwwroot/assets | grep -c "\.js$"'
  if [[ $RC -eq 0 && "$(out webroot)" -ge 1 ]]; then pass "the built web app is the web root (/app/wwwroot)"; else fail "web app missing in /app/wwwroot"; fi

  # Decision record 0024: the release image carries docs/api/ unchanged as the web root's api-docs/ folder.
  capture api-docs-files docker run --rm --volume "$REPO_ROOT/docs/api:/expected:ro" --entrypoint sh "$IMAGE" -c \
    'cd /expected && find . -type f -exec cksum {} + | sort >/tmp/expected && cd /app/wwwroot/api-docs \
      && find . -type f -exec cksum {} + | sort >/tmp/served && cmp -s /tmp/expected /tmp/served && wc -l </tmp/served'
  if [[ $RC -eq 0 && "$(out api-docs-files)" -ge 10 ]]; then
    pass "the image carries docs/api/ unchanged in /app/wwwroot/api-docs ($(out api-docs-files) files)"
  else
    fail "the API documentation in /app/wwwroot/api-docs differs from docs/api/ (exit $RC)"
  fi

  capture testhost-files docker run --rm --entrypoint sh "$IMAGE" -c 'find / -xdev -iname "*testhost*" 2>/dev/null | head -5'
  expect_eq "$(out testhost-files)" "" "the release image contains no fixture host"

  local health
  health=$(docker image inspect -f '{{json .Config.Healthcheck.Test}}' "$IMAGE")
  if [[ "$health" == *"/readyz"* ]]; then pass "the image health check uses the app's /readyz endpoint"; else fail "health check: $health"; fi

  capture backups-dir docker run --rm --entrypoint sh "$IMAGE" -c 'stat -c "%u %a" /data/backups'
  expect_eq "$(out backups-dir)" "1654 700" "/data/backups exists and belongs to the app user"

  if [[ "$BUILT_IMAGE" == "1" ]]; then
    step "Test image with the private fixture host (target testhost)"
    local testhost="metashare-ops-testhost:$RUN_ID"
    LAST_CAPTURE=build-testhost
    if ! docker build --target testhost --build-arg "METASHARE_VERSION=$IMAGE_VERSION" -t "$testhost" "$REPO_ROOT" \
      >"$OUT_DIR/build-testhost.out" 2>&1; then
      tail -n 60 "$OUT_DIR/build-testhost.out" >&2
      fail "docker build --target testhost failed"
    fi
    IMAGES_TO_REMOVE+=("$testhost")
    pass "the testhost target builds"
    capture testhost-entry docker image inspect -f '{{json .Config.Entrypoint}}' "$testhost"
    if [[ "$(out testhost-entry)" == *"metashare-testhost.dll"* ]]; then pass "the test image starts the fixture host"; else fail "testhost entrypoint: $(out testhost-entry)"; fi
    capture testhost-version docker run --rm --entrypoint metashare "$testhost" version
    expect_eq "$(out testhost-version)" "$IMAGE_VERSION" "the test image runs the CLI with the same version"
  else
    note "testhost target not built because OPS_IMAGE was given"
  fi
}

# documented_commands <markdown-file>: the commands in the first column of the file's table whose header starts with
# "| Command | Purpose", sorted and comma-terminated like the binary's list. Options and arguments are dropped.
documented_commands() {
  awk '/^\| Command \| Purpose/ { on = 1; next }
    on && /^\|---/ { next }
    on && /^\|/ {
      cell = $0; sub(/^\| *`/, "", cell); sub(/`.*/, "", cell)
      n = split(cell, words, " "); out = ""
      for (i = 1; i <= n && i <= 2; i++) { if (words[i] !~ /^[a-z]+$/) break; out = out (out == "" ? "" : " ") words[i] }
      print out; next
    }
    on { exit }' "$1" | sort | tr '\n' ','
}

scenario_cli() {
  step "Command surface: exactly the eight documented commands, each with help"
  capture help docker run --rm "$IMAGE" --help
  expect_rc 0 "metashare --help"
  local top
  top=$(awk '/^Commands:/ { on = 1; next } on && /^  [a-z]/ { print $1 }' "$OUT_DIR/help.out" | sort | tr '\n' ' ')
  expect_eq "$top" "admin backup setup status version " "top-level commands are setup, status, version, backup, admin"

  local leaves="" group sub
  for group in setup backup admin; do
    capture "help-$group" docker run --rm "$IMAGE" "$group" --help
    for sub in $(awk '/^Commands:/ { on = 1; next } on && /^  [a-z]/ { print $1 }' "$OUT_DIR/help-$group.out"); do
      leaves="$leaves$group $sub,"
    done
  done
  leaves="${leaves}status,version,"
  local sorted
  sorted=$(printf '%s' "$leaves" | tr ',' '\n' | sort | tr '\n' ',')
  expect_eq "$sorted" "admin recover,backup create,backup restore,backup verify,setup code,setup init,status,version," \
    "the leaf commands are exactly the eight commands of the vision"

  local doc listed
  for doc in Vision.md README.md docs/Deployment.md; do
    listed=$(documented_commands "$REPO_ROOT/$doc")
    expect_eq "$listed" "$sorted" "the command table of $doc lists exactly the commands the binary offers"
  done

  local command name
  for command in "setup code" "setup init" "status" "version" "backup create" "backup verify" "backup restore" "admin recover"; do
    name="help-$(printf '%s' "$command" | tr ' ' '-')"
    # shellcheck disable=SC2086 # the command words are split on purpose
    capture "$name" docker run --rm "$IMAGE" $command --help
    if [[ $RC -eq 0 ]] && grep -q '^Usage:' "$OUT_DIR/$name.out" && grep -q -- '--json' "$OUT_DIR/$name.out"; then
      pass "metashare $command --help shows usage and --json"
    else
      fail "metashare $command --help (exit $RC)"
    fi
  done

  capture unknown docker run --rm "$IMAGE" frobnicate
  expect_rc 2 "an unknown command is invalid input"

  step "Backup commands in the image check the file before they need a database"
  if grep -qi "secret" "$OUT_DIR/help-backup-create.out" && grep -qi "secret" "$OUT_DIR/help-backup.out"; then
    pass "the backup help tells the operator to treat the file as a secret"
  else
    fail "the backup help does not mention that the file is a secret"
  fi
  capture backup-both docker run --rm "$IMAGE" backup create --output-dir /data/backups --output-file /tmp/x.zip --json
  expect_rc 2 "backup create refuses --output-dir together with --output-file"
  capture verify-missing docker run --rm "$IMAGE" backup verify /data/backups/missing.zip --json
  expect_rc 2 "backup verify of a missing file is invalid input"
  expect_json verify-missing '.error.code == "file_unreadable"' "the error names the unreadable file"
  capture verify-damaged docker run --rm --entrypoint sh "$IMAGE" -c \
    'printf "not a backup" > /tmp/damaged.zip && metashare backup verify /tmp/damaged.zip --json'
  expect_rc 8 "backup verify reports a file that is not a backup as damaged"
  expect_json verify-damaged '.error.code == "backup_damaged"' "the error code is backup_damaged"
  capture restore-damaged docker run --rm --entrypoint sh "$IMAGE" -c \
    'printf "not a backup" > /tmp/damaged.zip && metashare backup restore /tmp/damaged.zip --replace-existing --json'
  expect_rc 8 "backup restore checks the file before it connects to a database"
}
