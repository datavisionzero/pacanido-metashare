# shellcheck shell=bash disable=SC2034,SC2153
# Backup and restore with the release image and the Compose files (acceptance case M3-17), the way docs/Deployment.md
# tells an operator to: `backup create` in the running app container, `backup verify`, then `backup restore` through
# `docker compose run` with the server stopped, into a fresh PostgreSQL volume. Sourced by run.sh and called by a share
# scenario once the share is set up and served over HTTPS. The backup holds only the disposable share's synthetic data
# and is removed with the work directory.

check_backup_and_restore() { # <admin-username> <admin-password-file>
  local username=$1 password_file=$2
  local backups="$CURRENT_SHARE/backups"

  step "Backup while the share serves requests (M3-17)"
  # The guide prepares the directory with `sudo install -d -m 0700 -o 1654 -g 1654 backups`. A root container does the
  # same here, so the suite needs no sudo; the EXIT handling gives the directory back before the work directory goes.
  capture backups-owner docker run --rm --label "org.pacanido.metashare.ops-run=$RUN_ID" --user 0 --entrypoint sh \
    -v "$backups:/b" "$IMAGE" -c 'chown 1654:1654 /b && chmod 0700 /b'
  expect_rc 0 "the backup directory belongs to the application user, as after sudo install -o 1654"
  BACKUP_DIRS_TO_RETURN+=("$backups")

  # A session from before the backup: the restore must end it.
  local old_jar="$WORK/backup-old-cookies" body="$WORK/backup-signin.json"
  signin_body "$username" "$password_file" "$body"
  capture backup-old-signin share_https -c "$old_jar" -H 'Content-Type: application/json' --data-binary "@$body" \
    "$(share_url /api/web/session)"
  expect_json backup-old-signin ".member.username == \"$username\"" "the Administrator signs in before the backup"

  # Requests keep arriving while the backup runs.
  local traffic_log="$OUT_DIR/backup-traffic.out"
  (
    for _ in $(seq 1 150); do
      share_https -o /dev/null -w '%{http_code}\n' "$(share_url /api/web/bootstrap)" || echo failed
    done
  ) >"$traffic_log" 2>&1 &
  local traffic=$!
  capture backup-create cli backup create --json
  local create_rc=$RC
  wait "$traffic" || true
  RC=$create_rc
  expect_rc 0 "metashare backup create --json in the running app container"
  expect_json backup-create '(.file | test("^/data/backups/metashare-backup-[0-9]{8}T[0-9]{6}Z\\.zip$")) and (.sha256 | test("^[0-9a-f]{64}$")) and .rows > 0 and .tables > 20' \
    "the JSON result names the file in /data/backups, its SHA-256, and the row counts"
  if [[ "$(sort -u "$traffic_log" | tr '\n' ' ')" == "200 " ]]; then
    pass "the share answered every request during the backup ($(wc -l <"$traffic_log" | tr -d ' ') requests)"
  else
    fail "requests during the backup: $(sort "$traffic_log" | uniq -c | tr '\n' ' ')"
  fi
  assert_no_secret "$CURRENT_SHARE/secrets/db_password" "backup create output contains no database password" \
    "$OUT_DIR/backup-create.out" "$OUT_DIR/backup-create.err"
  assert_no_secret "$password_file" "backup create output contains no account password" \
    "$OUT_DIR/backup-create.out" "$OUT_DIR/backup-create.err"
  local file sha
  file=$(jq -r .file "$OUT_DIR/backup-create.out")
  sha=$(jq -r .sha256 "$OUT_DIR/backup-create.out")
  capture backup-mode dc exec -T app stat -c '%a %u' "$file"
  expect_eq "$(out backup-mode)" "600 1654" "the backup file is readable only by the application user"

  capture backup-create-text cli backup create --output-file /data/backups/ops-text-output.zip
  expect_rc 0 "metashare backup create --output-file without --json"
  if grep -qi "secret" "$OUT_DIR/backup-create-text.out"; then
    pass "the text output tells the operator to store the file as a secret"
  else
    fail "backup create text output lacks the secret notice: $(out backup-create-text)"
  fi

  step "Verify the backup without touching the share"
  capture backup-verify dc run --rm --no-deps -T app backup verify "$file" --sha256 "$sha" --json
  expect_rc 0 "metashare backup verify --sha256 in a separate container"
  expect_json backup-verify ".intact and .restorable and .sha256 == \"$sha\" and .pendingMigrations == []" \
    "verify reports an intact backup this version restores without migrations"
  capture backup-verify-wrong dc run --rm --no-deps -T app backup verify "$file" --sha256 "$(printf '0%.0s' $(seq 1 64))" --json
  expect_rc 8 "verify reports a checksum other than the expected one as damaged"

  step "Restore needs a stopped server and confirmation"
  capture restore-running dc run --rm --no-deps -T app backup restore "$file" --replace-existing --json
  expect_rc 11 "restore refuses while the server is running"
  expect_json restore-running '.error.code == "share_running"' "the refusal names the running server"
  capture stop-app dc stop app
  expect_rc 0 "docker compose stop app"
  capture restore-unconfirmed dc run --rm --no-deps -T app backup restore "$file" --json
  expect_rc 10 "restore into a share with data needs --replace-existing"
  expect_json restore-unconfirmed '.error.code == "confirmation_required"' "the refusal asks for confirmation"

  step "Restore into a fresh database volume"
  capture rm-postgres dc rm --stop --force postgres
  expect_rc 0 "remove the PostgreSQL container"
  capture rm-volume docker volume rm "${PROJECT}_pgdata"
  expect_rc 0 "remove the PostgreSQL volume, as for a new server or a PostgreSQL major upgrade"
  capture up-postgres dc up -d --wait postgres
  expect_rc 0 "start PostgreSQL on an empty volume"
  capture restore-fresh dc run --rm --no-deps -T app backup restore "$file" --json
  expect_rc 0 "metashare backup restore through docker compose run"
  expect_json restore-fresh '.restored and .replacedExisting == false and .migrationsApplied == [] and .access == "administrators_only" and .sessionsEnded >= 1 and (.postRestoreSteps | index("end_sessions") != null)' \
    "the report names the ended sessions, the post-restore steps, and access for Administrators only"
  assert_no_secret "$CURRENT_SHARE/secrets/db_password" "restore output contains no database password" \
    "$OUT_DIR/restore-fresh.out" "$OUT_DIR/restore-fresh.err"
  capture up-app dc up -d app
  expect_rc 0 "docker compose up -d app"
  wait_for_cli_status 0 180 "status reports ready after the restore"

  step "After the restore: sessions ended, Administrators only until reopened"
  capture bootstrap-restored share_https "$(share_url /api/web/bootstrap)"
  expect_json bootstrap-restored '.setup == "complete" and .share.name == "Ops Share"' "setup stays closed and the share keeps its name"
  capture old-session share_https -o /dev/null -w '%{http_code}' -b "$old_jar" "$(share_url /api/web/account/api-keys)"
  expect_eq "$(out old-session)" "401" "the session from before the backup no longer works"
  local jar="$WORK/backup-new-cookies"
  capture backup-new-signin share_https -c "$jar" -H 'Content-Type: application/json' --data-binary "@$body" \
    "$(share_url /api/web/session)"
  expect_json backup-new-signin ".member.username == \"$username\" and .member.role == \"administrator\"" \
    "the Administrator signs in with the password from the backup"
  local csrf
  csrf=$(jq -r .csrfToken "$OUT_DIR/backup-new-signin.out")
  capture review-state share_https -b "$jar" "$(share_url /api/web/admin/restore-review)"
  expect_json review-state '.underReview == true and .lastRestoredAt != null and .backupCreatedAt != null' \
    "the share is under review after the restore"
  capture reopen share_https -o "$OUT_DIR/reopen.body" -w '%{http_code}' -b "$jar" -H "X-Metashare-CSRF: $csrf" \
    -H 'Content-Type: application/json' -d '{}' "$(share_url /api/web/admin/restore-review/reopen)"
  expect_eq "$(out reopen)" "200" "the Administrator reopens the share for all members"
  capture reopen-again share_https -o /dev/null -w '%{http_code}' -b "$jar" -H "X-Metashare-CSRF: $csrf" \
    -H 'Content-Type: application/json' -d '{}' "$(share_url /api/web/admin/restore-review/reopen)"
  expect_eq "$(out reopen-again)" "409" "a second reopening is refused"
}

# Gives directories that a container handed to the application user back to the user running the suite, so the work
# directory can be removed. Called from cleanup.
return_backup_dirs() {
  local dir
  for dir in ${BACKUP_DIRS_TO_RETURN[@]+"${BACKUP_DIRS_TO_RETURN[@]}"}; do
    [[ -d "$dir" ]] || continue
    docker run --rm --label "org.pacanido.metashare.ops-run=$RUN_ID" --user 0 --entrypoint sh -v "$dir:/b" "$IMAGE" \
      -c "rm -rf /b/* /b/.[!.]* 2>/dev/null; chown $(id -u):$(id -g) /b" >/dev/null 2>&1
  done
}
