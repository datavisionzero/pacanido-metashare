# shellcheck shell=bash disable=SC2034,SC2153
# Updates, failed migrations, rollback, and the PostgreSQL major move (acceptance case M6-04). Sourced by run.sh; the
# extended suite `upgrade` runs the scenarios `upgrade` and `pgmajor`.
#
# No release exists yet, so earlier releases are built honestly from earlier commits of this repository: the release
# image from `git archive` of the commit, and the deployment files from the same commit. Two commits stand in, because
# no single commit both leaves migrations pending and writes sealed backups (decision record 0030):
# - OPS_UPGRADE_FROM, by default the M4 milestone commit, for the update, the failed migration, the refused downgrade, and
#   the rollback. Its backups predate the seal: the current build refuses them as damaged, and only it restores them.
# - OPS_SEALED_FROM, by default the commit that introduced the seal, for the PostgreSQL major move, in which the current
#   build verifies and restores a backup of an earlier release. Only the scenario pgmajor builds it.
# The failed migration needs nothing in any image: the suite creates, directly in PostgreSQL, the table that the last
# pending migration of the update creates, so that real migration fails the way a conflicting object left by an operator
# would make it fail.

# The migration advisory lock of MigrationRunner.AdvisoryLockKey (0x4D534D4947520001).
MIGRATION_LOCK_KEY=5571882141111943169

psql_q() { dc exec -T postgres psql -U metashare -d metashare -v ON_ERROR_STOP=1 -tA -c "$1"; }

migration_count() { psql_q "SELECT count(*) FROM schema_migrations"; }

# Builds the release image and extracts the deployment files of an earlier commit, the stand-in for an earlier release.
# Sets REL_COMMIT, REL_VERSION, REL_IMAGE, REL_DEPLOY, REL_MIGRATIONS (count), and REL_PENDING (the checkout's migrations
# that the commit lacks, one per line). Fails when the commit has a migration that the checkout lacks.
build_release_from() { # <commit> <name>
  local commit=$1 name=$2
  step "Build the earlier release '$name' from commit $commit"
  if ! git -C "$REPO_ROOT" cat-file -e "$commit^{commit}" 2>/dev/null; then
    capture "fetch-$name" git -C "$REPO_ROOT" fetch --no-tags --depth 1 origin "$commit"
    [[ $RC -eq 0 ]] || fail "commit $commit is not in the checkout and could not be fetched: $(head -c 400 "$OUT_DIR/fetch-$name.err")"
  fi
  REL_COMMIT=$(git -C "$REPO_ROOT" rev-parse --short=7 "$commit^{commit}")
  REL_VERSION="0.0.0-old.$REL_COMMIT"
  REL_IMAGE="metashare-ops-$name:$RUN_ID"
  LAST_CAPTURE="build-$name"
  if ! git -C "$REPO_ROOT" archive --format=tar "$REL_COMMIT" |
    docker build --target release --build-arg "METASHARE_VERSION=$REL_VERSION" -t "$REL_IMAGE" - >"$OUT_DIR/build-$name.out" 2>&1; then
    tail -n 60 "$OUT_DIR/build-$name.out" >&2
    fail "building the release image of commit $REL_COMMIT failed"
  fi
  IMAGES_TO_REMOVE+=("$REL_IMAGE")
  capture "$name-version" docker run --rm "$REL_IMAGE" version
  expect_eq "$(out "$name-version")" "$REL_VERSION" "the earlier release ($REL_COMMIT) builds from git archive and reports version $REL_VERSION"
  REL_DEPLOY="$WORK/$name-deploy"
  mkdir -p "$REL_DEPLOY"
  git -C "$REPO_ROOT" archive --format=tar "$REL_COMMIT" deploy | tar -x -C "$REL_DEPLOY" --strip-components=1
  [[ -f "$REL_DEPLOY/compose.yaml" ]] || fail "commit $REL_COMMIT has no deploy/compose.yaml"
  pass "the deployment files come from the same commit"

  local old_list="$WORK/$name-migrations" new_list="$WORK/new-migrations"
  git -C "$REPO_ROOT" ls-tree --name-only "$REL_COMMIT" src/Metashare.Server/Data/Migrations/ | sed -n 's|.*/||; /\.sql$/p' | sort >"$old_list"
  (cd "$REPO_ROOT/src/Metashare.Server/Data/Migrations" && ls ./*.sql | sed 's|^\./||' | sort) >"$new_list"
  REL_MIGRATIONS=$(wc -l <"$old_list" | tr -d ' ')
  NEW_MIGRATIONS=$(wc -l <"$new_list" | tr -d ' ')
  REL_PENDING=$(comm -13 "$old_list" "$new_list")
  if comm -23 "$old_list" "$new_list" | grep -q .; then fail "the checkout lacks migrations of commit $REL_COMMIT"; fi
}

# The earlier release for the update itself (OPS_UPGRADE_FROM): it must leave migrations pending, so the update can fail
# in one of them and can be held before readiness. Its backups predate the seal, so only it can read them.
prepare_old_release() {
  build_release_from "$UPGRADE_FROM" old
  OLD_COMMIT=$REL_COMMIT OLD_VERSION=$REL_VERSION OLD_IMAGE=$REL_IMAGE OLD_DEPLOY=$REL_DEPLOY
  OLD_MIGRATIONS=$REL_MIGRATIONS PENDING_MIGRATIONS=$REL_PENDING
  local pending_count
  pending_count=$(printf '%s\n' "$PENDING_MIGRATIONS" | grep -c . || true)
  ((pending_count >= 2)) || fail "the update from $OLD_COMMIT must apply at least two migrations (found $pending_count); choose an earlier OPS_UPGRADE_FROM"
  pass "the update applies $pending_count migrations ($OLD_MIGRATIONS to $NEW_MIGRATIONS)"
  # The update is made to fail in the latest pending migration that creates a table, by creating a table of that name
  # first. Later migrations need not create one; they are simply never reached.
  FAILING_MIGRATION="" CONFLICT_TABLE=""
  local candidate table
  while IFS= read -r candidate; do
    [[ -n "$candidate" ]] || continue
    table=$(sed -n 's/^CREATE TABLE \([a-z_][a-z0-9_]*\).*/\1/p' "$REPO_ROOT/src/Metashare.Server/Data/Migrations/$candidate" | head -n 1)
    if [[ -n "$table" ]]; then FAILING_MIGRATION=$candidate CONFLICT_TABLE=$table; fi
  done <<<"$PENDING_MIGRATIONS"
  [[ -n "$CONFLICT_TABLE" ]] || fail "no pending migration after $OLD_COMMIT creates a table the suite can pre-empt; choose an earlier OPS_UPGRADE_FROM"
  # Migrations apply in name order and stop at the first failure, so exactly those sorted before it stay applied.
  APPLIED_BEFORE_FAILING=$(awk -v stop="$FAILING_MIGRATION" '$0 < stop' "$WORK/new-migrations" | grep -c . || true)
  pass "the failing update will stop at $FAILING_MIGRATION, which creates table $CONFLICT_TABLE, after $APPLIED_BEFORE_FAILING applied migrations"
}

# The earlier release whose backups the current build must read (OPS_SEALED_FROM): the first commit that writes sealed
# backups (decision record 0018). It may have no migrations pending; the restore then applies none.
prepare_sealed_release() {
  build_release_from "$SEALED_FROM" sealed
  SEALED_COMMIT=$REL_COMMIT SEALED_VERSION=$REL_VERSION SEALED_IMAGE=$REL_IMAGE SEALED_DEPLOY=$REL_DEPLOY
  SEALED_MIGRATIONS=$REL_MIGRATIONS SEALED_PENDING=$REL_PENDING
  if git -C "$REPO_ROOT" cat-file -e "$SEALED_COMMIT:src/Metashare.Server/Features/Backup/BackupSeal.cs" 2>/dev/null; then
    pass "commit $SEALED_COMMIT writes sealed backups"
  else
    fail "commit $SEALED_COMMIT predates the backup seal; choose a later OPS_SEALED_FROM"
  fi
  pass "a restore from it applies $(printf '%s\n' "$SEALED_PENDING" | grep -c . || true) migrations ($SEALED_MIGRATIONS to $NEW_MIGRATIONS)"
}

# Installs a share in Caddy mode through the guide's blocks with the given deployment files and image, and sets it up.
upgrade_install() { # <name> <deploy-dir> <image> <http-port> <https-port>
  local name=$1 deploy=$2 image=$3
  local GUIDE_HTTP_PORT=$4
  PROJECT="metashare-ops-$name-$RUN_ID"
  new_guide_share "$name" "$deploy"
  GUIDE_EDGE_PREFIX="10.$((RANDOM % 30 + 220)).$((RANDOM % 200 + 20))"
  SHARE_HOST="metashare.test"
  SHARE_PORT=$5
  SHARE_CA="$CURRENT_SHARE/root.crt"
  guide_run "$name-configure" configure
  expect_rc 0 "block 'configure'"
  guide_env env-caddy
  guide_env env-local
  guide_overrides caddy
  set_env "$CURRENT_SHARE/.env" METASHARE_IMAGE "$image"
  guide_run "$name-protected" protected-files
  expect_rc 0 "block 'protected-files'"
  guide_run "$name-start" start
  expect_rc 0 "block 'start'"
  guide_run "$name-wait" wait 240
  expect_rc 0 "block 'wait'"
  guide_run "$name-trust" trust-local-ca 90
  expect_rc 0 "block 'trust-local-ca'"
  chmod 0644 "$SHARE_CA"
  guide_run "$name-setup-code" setup-code
  expect_rc 0 "block 'setup-code'"
  guide_run "$name-admin-password" admin-password
  expect_rc 0 "block 'admin-password'"
  guide_run "$name-setup" setup-stdin
  expect_rc 0 "block 'setup-stdin' completes setup"
}

# Fills the share through its public interfaces: a Reader invited and registered with a personal key, an
# Administrator key for the Contribution API, and a video the Administrator publishes directly.
populate_share() { # <label>
  local label=$1 dir="$WORK/$1-data"
  install -d -m 0700 "$dir"
  POP_DIR=$dir
  json_body "$dir/admin-signin.json" '{username: "admin", password: ($p | rtrimstr("\n"))}' --rawfile p "$CURRENT_SHARE/admin-password"
  web "$label-admin" "$dir/admin.jar" POST /api/web/session "$dir/admin-signin.json"
  expect_status "$label-admin" 200 "the Administrator signs in over HTTPS"
  json_body "$dir/invite.json" '{role: "reader"}'
  web "$label-invite" "$dir/admin.jar" POST /api/web/admin/invitations "$dir/invite.json"
  expect_status "$label-invite" 201 "the Administrator invites a Reader"
  write_secret "$dir/reader-password" "$(random_secret 16)"
  json_body "$dir/register.json" '{invitationToken: $t, username: "opsreader", password: ($p | rtrimstr("\n"))}' \
    --arg t "$(jq -r '.link | split("#")[1]' "$OUT_DIR/$label-invite.out")" --rawfile p "$dir/reader-password"
  : >"$OUT_DIR/$label-invite.out"
  web "$label-register" "$dir/reader.jar" POST /api/web/registration "$dir/register.json"
  expect_status "$label-register" 201 "the Reader registers through the invitation"
  json_body "$dir/reader-key.json" '{name: "Library", permissions: ["read"]}'
  web "$label-reader-key" "$dir/reader.jar" POST /api/web/account/api-keys "$dir/reader-key.json"
  expect_status "$label-reader-key" 201 "the Reader creates a personal API key"
  (umask 077 && printf 'Authorization: Bearer %s\n' "$(jq -r .secret "$OUT_DIR/$label-reader-key.out")" >"$dir/reader-key.header")
  : >"$OUT_DIR/$label-reader-key.out"
  json_body "$dir/admin-key.json" '{name: "Editor", permissions: ["read", "contribute", "manage_submissions"]}'
  web "$label-admin-key" "$dir/admin.jar" POST /api/web/account/api-keys "$dir/admin-key.json"
  expect_status "$label-admin-key" 201 "the Administrator creates a key for the Contribution API"
  (umask 077 && printf 'Authorization: Bearer %s\n' "$(jq -r .secret "$OUT_DIR/$label-admin-key.out")" >"$dir/admin-key.header")
  : >"$OUT_DIR/$label-admin-key.out"
  capture "$label-video" share_https -H "@$dir/admin-key.header" -H "Idempotency-Key: $(uuidgen 2>/dev/null || random_secret 16)" \
    -H 'Content-Type: application/json' -d '{"items":[{"ref":"v","type":"video","action":"create","document":{"title":"Harbor Lights","publishedOn":"2026-03-14"}}]}' \
    "$(share_url /api/contributions/v1/proposals)"
  expect_json "$label-video" '.outcome == "published"' "the Administrator publishes a video through the Contribution API"
  # One file version with a random OSHash, so the update and the restore have a hash index entry to build (0049).
  jq -n --arg h "$(random_secret 8)" '{oshash: $h, label: "1080p"}' >"$dir/version.json"
  capture "$label-version" share_https -H "@$dir/admin-key.header" -H "Idempotency-Key: $(uuidgen 2>/dev/null || random_secret 16)" \
    -H 'Content-Type: application/json' --data-binary "@$dir/version.json" \
    "$(share_url "/api/contributions/v1/videos/$(jq -r '.recordIds.v' "$OUT_DIR/$label-video.out")/versions")"
  expect_json "$label-version" '.outcome == "added"' "the Administrator adds a file version to the video"
  rm -f "$dir/version.json"
  : >"$OUT_DIR/$label-version.out"
  expect_catalog "$dir/reader-key.header" "$label-catalog" "the Reader's key reads the video from the Metadata Source API"
}

# The hash index journal of the current build (decision record 0049): filled from the catalog at the first start after
# an update or a restore, not stale, with the populated video and its one file version.
expect_hash_index() { # <description>
  expect_eq "$(psql_q "SELECT (SELECT stale FROM hash_index_state) || ' ' || count(*) || ' ' || coalesce(sum(jsonb_array_length(versions)), 0) FROM hash_index_items WHERE to_seq IS NULL")" \
    "false 1 1" "$1"
  expect_eq "$(psql_q "SELECT count(*) FROM hash_index_items i JOIN hash_associations a ON a.video_id = i.video_id AND a.state = 'live' AND i.versions @> jsonb_build_array(jsonb_build_object('id', a.version_id, 'oshash', a.hash, 'confidence', 'exact')) WHERE i.to_seq IS NULL")" \
    "1" "the item holds the version's ID and OSHash as an exact match"
}

expect_catalog() { # <key-header-file> <capture> <description>
  capture "$2" share_https -H "@$1" -H 'Content-Type: application/json' -d '{"collection":"videos","limit":10}' "$(share_url /api/v1/catalog)"
  expect_json "$2" '[.items[].video.title] == ["Harbor Lights"]' "$3"
}

# Writes the statements of a data digest: one md5 per table over the columns the table has now, in a stable order.
# Run later with digest_run, the same statements ignore columns that a newer schema adds.
digest_statements() { # <output-file>
  dc exec -T postgres psql -U metashare -d metashare -v ON_ERROR_STOP=1 -tA >"$1" <<'SQL'
SELECT format(
  'SELECT %L || ''|'' || md5(coalesce(string_agg(t::text, E''\n'' ORDER BY t::text), '''')) FROM (SELECT %s FROM public.%I) t;',
  c.table_name,
  string_agg(quote_ident(c.column_name), ', ' ORDER BY c.ordinal_position),
  c.table_name)
FROM information_schema.columns c
JOIN information_schema.tables t
  ON t.table_schema = c.table_schema AND t.table_name = c.table_name AND t.table_type = 'BASE TABLE'
WHERE c.table_schema = 'public'
GROUP BY c.table_name
ORDER BY c.table_name;
SQL
}

digest_run() { # <statements-file> <output-file>
  dc exec -T postgres psql -U metashare -d metashare -v ON_ERROR_STOP=1 -tA <"$1" >"$2"
}

# compare_digests <before> <after> <allowed-tables> <description>: every table outside the allowed list is identical.
compare_digests() {
  local before=$1 after=$2 allowed=" $3 " table differing=()
  while IFS='|' read -r table _; do
    [[ "$allowed" == *" $table "* ]] && continue
    if [[ "$(grep "^$table|" "$before")" != "$(grep "^$table|" "$after")" ]]; then differing+=("$table"); fi
  done <"$before"
  if [[ ${#differing[@]} -eq 0 ]]; then
    pass "$4 ($(wc -l <"$before" | tr -d ' ') tables compared)"
  else
    fail "$4: tables differ: ${differing[*]}"
  fi
}

# The tables that BackupTables.Excluded leaves out of every backup, read from the source so the list cannot drift.
backup_excluded_tables() {
  awk '/IReadOnlyDictionary<string, string> Excluded/ { on = 1; next } on && /^    };/ { exit }
    on && match($0, /\["[a-z_]+"\]/) { print substr($0, RSTART + 2, RLENGTH - 4) }' \
    "$REPO_ROOT/src/Metashare.Server/Features/Backup/BackupFormat.cs" | tr '\n' ' '
}

app_state() { docker inspect -f '{{.State.Status}} {{.State.ExitCode}} {{.RestartCount}}' "$(dc ps -aq app)"; }

# Every file in the backup directory with its size and modification time. Fails when the directory has no backup.
backup_listing() {
  local listing
  listing=$(docker run --rm --label "org.pacanido.metashare.ops-run=$RUN_ID" --user 0 --entrypoint sh \
    -v "$CURRENT_SHARE/backups:/b:ro" "$IMAGE" -c 'find /b -mindepth 1 -exec stat -c "%n %s %Y" {} + | sort') ||
    fail "listing the backup directory failed"
  [[ "$listing" == *metashare-backup-*.zip* ]] || fail "the backup directory holds no backup: $listing"
  printf '%s\n' "$listing"
}

# Waits until the application container has failed at least twice in a row with a nonzero exit code.
wait_for_failed_start() { # <description>
  local deadline=$((SECONDS + 150)) state
  while :; do
    state=$(app_state)
    read -r status code restarts <<<"$state"
    if [[ "$code" != 0 && "$restarts" -ge 2 ]]; then
      pass "$1 (container $status, exit code $code, $restarts restarts)"
      return 0
    fi
    ((SECONDS < deadline)) || fail "$1: container state '$state' after 150 s"
    sleep 2
  done
}

# Asserts that the share does not serve requests: the proxy has no application to forward to.
expect_unavailable() { # <label> <description>
  local i code codes=""
  for i in 1 2 3 4 5; do
    code=$(share_https -o /dev/null -w '%{http_code}' "$(share_url /readyz)" 2>/dev/null || echo 000)
    codes+="$code "
    code=$(share_https -o /dev/null -w '%{http_code}' "$(share_url /api/web/bootstrap)" 2>/dev/null || echo 000)
    codes+="$code "
    sleep 2
  done
  if [[ "$codes" =~ ^(502\ )+$ ]]; then pass "$2: /readyz and /api/web/bootstrap answer 502 throughout ($codes)"; else fail "$2: $codes"; fi
}

scenario_upgrade() {
  local source_key
  source_key=$(sed -n 's/.*AdvisoryLockKey = 0x\([0-9A-Fa-f_]*\);.*/\1/p' "$REPO_ROOT/src/Metashare.Server/Data/Migrations/MigrationRunner.cs")
  expect_eq "$((16#${source_key//_/}))" "$MIGRATION_LOCK_KEY" "the suite holds the same advisory lock key as MigrationRunner"
  prepare_old_release
  step "Upgrade: install the earlier release ($OLD_VERSION) with its own deployment files"
  upgrade_install upgrade "$OLD_DEPLOY" "$OLD_IMAGE" "$UPGRADE_HTTP_PORT" "$UPGRADE_HTTPS_PORT"
  capture up-version cli version
  expect_eq "$(out up-version)" "$OLD_VERSION" "the share runs the earlier release"
  expect_eq "$(migration_count)" "$OLD_MIGRATIONS" "the database has the earlier release's $OLD_MIGRATIONS migrations"

  step "Upgrade: populate the share"
  populate_share up
  local data=$POP_DIR

  step "Upgrade: back up before the update, with the guide's block 'backup'"
  guide_run up-backup backup
  expect_rc 0 "block 'backup' creates and verifies a backup with the earlier release"
  [[ -s "$CURRENT_SHARE/backup.json" ]] || fail "backup.json is missing"
  expect_json up-backup ".intact and .restorable" "the earlier release verifies its own backup as intact and restorable"
  cp "$CURRENT_SHARE/backup.json" "$WORK/upgrade-backup-old.json"

  # Backups of builds before the seal are not an older format: the current build reports them as damaged (decision
  # records 0018 and 0030). Only the earlier release itself restores them, as the rollback below does.
  step "Boundary: the current build refuses the unsealed backup of $OLD_COMMIT and changes nothing"
  local unsealed
  unsealed=$(jq -r .file "$CURRENT_SHARE/backup.json")
  capture new-verifies-unsealed docker run --rm --label "org.pacanido.metashare.ops-run=$RUN_ID" -v "$CURRENT_SHARE/backups:/data/backups:ro" \
    "$IMAGE" backup verify "$unsealed" --json
  expect_rc 8 "backup verify of the current build reports the unsealed backup as damaged"
  expect_json new-verifies-unsealed '.error.code == "backup_damaged"' "the error code is backup_damaged"
  capture unsealed-stop dc stop app
  expect_rc 0 "docker compose stop app (the restore needs a stopped share)"
  local unsealed_sql="$WORK/unsealed-digest.sql" unsealed_before="$WORK/unsealed-digest-before" unsealed_after="$WORK/unsealed-digest-after"
  digest_statements "$unsealed_sql"
  digest_run "$unsealed_sql" "$unsealed_before"
  local unsealed_sha
  unsealed_sha=$(jq -r .sha256 "$CURRENT_SHARE/backup.json")
  capture new-restores-unsealed env METASHARE_IMAGE="$IMAGE" bash -c 'cd "$1" && shift && docker compose "$@"' _ "$CURRENT_SHARE" \
    run --rm --no-deps -T app backup restore "$unsealed" --replace-existing --json
  expect_rc 8 "backup restore of the current build refuses the unsealed backup as damaged"
  expect_json new-restores-unsealed '.error.code == "backup_damaged"' "the error code is backup_damaged"
  digest_run "$unsealed_sql" "$unsealed_after"
  compare_digests "$unsealed_before" "$unsealed_after" "" "the refused restore changed no table"
  expect_eq "$(migration_count)" "$OLD_MIGRATIONS" "the schema is still the earlier release's"
  capture unsealed-sha docker run --rm --label "org.pacanido.metashare.ops-run=$RUN_ID" --entrypoint sha256sum \
    -v "$CURRENT_SHARE/backups:/data/backups:ro" "$IMAGE" "$unsealed"
  expect_eq "$(out unsealed-sha | cut -d' ' -f1)" "$unsealed_sha" "the backup file is unchanged"
  capture unsealed-start dc start app
  wait_for_cli_status 0 180 "the earlier release runs again"
  local listing_before="$WORK/upgrade-backups-before"
  backup_listing >"$listing_before"

  step "Failed update: a conflicting object stops migration $FAILING_MIGRATION"
  capture plant psql_q "CREATE TABLE $CONFLICT_TABLE (ops_conflicting_object integer)"
  expect_rc 0 "a table named $CONFLICT_TABLE exists before the update, as if an operator had created it"
  # The update replaces the deployment files with the new release's, keeping .env, secrets/, and backups/.
  cp "$REPO_ROOT/deploy/compose.yaml" "$REPO_ROOT/deploy/compose.caddy.yaml" "$REPO_ROOT/deploy/compose.proxy.yaml" \
    "$REPO_ROOT/deploy/compose.storage.yaml" "$REPO_ROOT/deploy/Caddyfile" "$REPO_ROOT/deploy/example.env" "$CURRENT_SHARE/"
  local GUIDE_NEW_IMAGE=$IMAGE GUIDE_OLD_IMAGE=$OLD_IMAGE
  guide_env env-update
  guide_run up-update-fail update 240
  if [[ $RC -ne 0 && $RC -ne 124 ]]; then pass "block 'update' ends with exit $RC instead of reporting a version"; else fail "block 'update' exited $RC"; fi
  if grep -q "The application restarted: see docker compose logs app" "$OUT_DIR/up-update-fail.err"; then
    pass "the block stops because the application restarted, and says so"
  else
    fail "the block did not report the restart: $(tail -n 3 "$OUT_DIR/up-update-fail.err")"
  fi
  if grep -qx "$IMAGE_VERSION" "$OUT_DIR/up-update-fail.out"; then fail "the failed update printed the new version"; else pass "the failed update prints no version"; fi
  wait_for_failed_start "the application exits with a nonzero status and stays down across restarts"
  capture up-fail-logs dc logs --no-color app
  if grep -q "Database migration $FAILING_MIGRATION failed and was rolled back. Cause: 42P07" "$OUT_DIR/up-fail-logs.out"; then
    pass "the log names the failed migration and the cause"
  else
    fail "the log lacks the migration failure: $(grep -i migration "$OUT_DIR/up-fail-logs.out" | tail -n 3)"
  fi
  assert_no_secret "$CURRENT_SHARE/secrets/db_password" "the log of the failed start contains no database password" "$OUT_DIR/up-fail-logs.out"
  assert_no_secret "$CURRENT_SHARE/admin-password" "the log of the failed start contains no account password" "$OUT_DIR/up-fail-logs.out"
  capture up-fail-status cli status --json
  if [[ $RC -ne 0 && $RC -ne 6 ]]; then pass "status does not report the share as ready or awaiting setup (exit $RC)"; else fail "status exited $RC"; fi
  expect_unavailable up-fail "the share serves no requests on the half-migrated database"
  local applied
  applied=$(psql_q "SELECT count(*) FILTER (WHERE name = '$FAILING_MIGRATION') || ' ' || count(*) FROM schema_migrations")
  expect_eq "$applied" "0 $APPLIED_BEFORE_FAILING" "the failed migration left no trace; the migrations before it stay applied"
  backup_listing >"$WORK/upgrade-backups-after-fail"
  if cmp -s "$listing_before" "$WORK/upgrade-backups-after-fail"; then
    pass "the update made no automatic backup ($(wc -l <"$listing_before" | tr -d ' ') files unchanged)"
  else
    fail "the backup directory changed during the update"
  fi

  step "No in-place downgrade: the earlier release refuses the newer schema"
  guide_env env-rollback
  capture up-downgrade dc up -d app
  expect_rc 0 "docker compose up -d with the earlier image"
  wait_for_failed_start "the earlier release exits with a nonzero status on the newer schema"
  capture up-downgrade-logs dc logs --no-color app
  if grep -q "in-place downgrades are not supported" "$OUT_DIR/up-downgrade-logs.out"; then
    pass "its log explains that in-place downgrades are not supported"
  else
    fail "the downgrade refusal is missing from the log"
  fi
  expect_unavailable up-downgrade "the share stays unavailable"

  step "Rollback: the earlier release restores the compatible backup with the guide's block 'rollback'"
  guide_run up-rollback rollback 300
  expect_rc 0 "block 'rollback' restores the backup with the earlier release and starts it"
  if grep -q '"restored":true' "$OUT_DIR/up-rollback.out" && grep -q '"replacedExisting":true' "$OUT_DIR/up-rollback.out" \
    && grep -q '"migrationsApplied":\[\]' "$OUT_DIR/up-rollback.out"; then
    pass "the restore replaced the half-migrated share and applied no migration"
  else
    fail "rollback output: $(head -c 800 "$OUT_DIR/up-rollback.out")"
  fi
  if grep -qx "$OLD_VERSION" "$OUT_DIR/up-rollback.out"; then pass "version reports the earlier release"; else fail "version after the rollback: $(tail -n 1 "$OUT_DIR/up-rollback.out")"; fi
  expect_eq "$(migration_count)" "$OLD_MIGRATIONS" "the schema is the earlier release's again"
  expect_eq "$(psql_q "SELECT to_regclass('public.$CONFLICT_TABLE') IS NULL")" "t" "the conflicting table is gone with the replaced share"
  json_body "$data/admin-signin2.json" '{username: "admin", password: ($p | rtrimstr("\n"))}' --rawfile p "$CURRENT_SHARE/admin-password"
  web up-rb-admin "$data/admin2.jar" POST /api/web/session "$data/admin-signin2.json"
  expect_status up-rb-admin 200 "the Administrator signs in with the password from the backup"
  web up-rb-review "$data/admin2.jar" GET /api/web/admin/restore-review
  expect_json up-rb-review '.underReview == true' "the restored share is under review"
  json_body "$data/empty.json" '{}'
  web up-rb-reopen "$data/admin2.jar" POST /api/web/admin/restore-review/reopen "$data/empty.json"
  expect_status up-rb-reopen 200 "the Administrator reopens the share"
  json_body "$data/reader-signin.json" '{username: "opsreader", password: ($p | rtrimstr("\n"))}' --rawfile p "$data/reader-password"
  web up-rb-reader "$data/reader2.jar" POST /api/web/session "$data/reader-signin.json"
  expect_status up-rb-reader 200 "the Reader from the backup signs in"
  json_body "$data/reader-key2.json" '{name: "Library 2", permissions: ["read"]}'
  web up-rb-reader-key "$data/reader2.jar" POST /api/web/account/api-keys "$data/reader-key2.json"
  expect_status up-rb-reader-key 201 "the Reader creates a new key (the restore revoked the old one)"
  (umask 077 && printf 'Authorization: Bearer %s\n' "$(jq -r .secret "$OUT_DIR/up-rb-reader-key.out")" >"$data/reader-key2.header")
  : >"$OUT_DIR/up-rb-reader-key.out"
  expect_catalog "$data/reader-key2.header" up-rb-catalog "the published video from the backup is in the catalog"

  step "Successful update: migrations finish before readiness"
  capture up-stop dc stop app
  expect_rc 0 "docker compose stop app (a quiescent database for the comparison)"
  local statements="$WORK/upgrade-digest.sql" digest_before="$WORK/upgrade-digest-before" digest_after="$WORK/upgrade-digest-after"
  digest_statements "$statements"
  digest_run "$statements" "$digest_before"
  backup_listing >"$listing_before"
  # Hold the migration lock, so the new release must wait inside its migration step and the waiting is observable.
  (cd "$CURRENT_SHARE" && docker compose exec -T -e PGAPPNAME=ops-migration-lock postgres psql -U metashare -d metashare \
    -c "SELECT pg_advisory_lock($MIGRATION_LOCK_KEY)" -c "SELECT pg_sleep(900)") >/dev/null 2>&1 &
  local holder=$! deadline=$((SECONDS + 30))
  until [[ "$(psql_q "SELECT count(*) FROM pg_locks l JOIN pg_stat_activity a USING (pid) WHERE a.application_name = 'ops-migration-lock' AND l.locktype = 'advisory' AND l.granted")" == 1 ]]; do
    ((SECONDS < deadline)) || fail "the test could not take the migration lock"
    sleep 1
  done
  pass "the test holds the migration lock"
  guide_env env-update
  (
    guide_run up-update update 600
    exit "$RC"
  ) &
  local updater=$!
  deadline=$((SECONDS + 120))
  until [[ "$(docker inspect -f '{{.Config.Image}} {{.State.Running}}' "$(dc ps -aq app)" 2>/dev/null)" == "$IMAGE true" ]]; do
    ((SECONDS < deadline)) || fail "the new release did not start"
    sleep 1
  done
  local i states=""
  for i in 1 2 3 4 5 6; do
    capture up-hold-status cli status --json
    states+="$RC:$(jq -r .state "$OUT_DIR/up-hold-status.out" 2>/dev/null) "
    sleep 2
  done
  if [[ "$states" =~ ^(4:starting\ )+$ ]]; then
    pass "while migrations wait, status reports starting (exit 4) every time: $states"
  else
    fail "status while the migration lock was held: $states"
  fi
  expect_unavailable up-hold "while migrations wait, the share serves no requests"
  expect_eq "$(migration_count)" "$OLD_MIGRATIONS" "no migration has been applied yet"
  capture up-release psql_q "SELECT pg_terminate_backend(pid) FROM pg_stat_activity WHERE application_name = 'ops-migration-lock'"
  wait "$holder" 2>/dev/null || true
  set +e
  wait "$updater"
  RC=$?
  set -e
  LAST_CAPTURE=up-update
  expect_rc 0 "block 'update' finishes once the lock is released"
  if grep -qx "$IMAGE_VERSION" "$OUT_DIR/up-update.out"; then pass "version reports the new release ($IMAGE_VERSION)"; else fail "update output: $(tail -n 3 "$OUT_DIR/up-update.out")"; fi
  expect_eq "$(migration_count)" "$NEW_MIGRATIONS" "all $NEW_MIGRATIONS migrations are applied"
  capture up-logs dc logs --no-color app
  if grep -q "Database schema is current ($((NEW_MIGRATIONS - OLD_MIGRATIONS)) migrations applied now)" "$OUT_DIR/up-logs.out"; then
    pass "the log reports the pending migrations as applied at this start"
  else
    fail "the log lacks the migration summary"
  fi
  # The names of applied migrations may contain the word (202612170100_last_backup_time.sql records when the last backup
  # was made); only a message of the application about a backup of its own counts.
  local backup_lines
  backup_lines=$(grep -i 'backup' "$OUT_DIR/up-logs.out" | grep -v -e 'RequestLogging' -e 'Applying database migration' || true)
  if [[ -n "$backup_lines" ]]; then
    fail "the application log of the update mentions a backup: $(head -n 2 <<<"$backup_lines")"
  else
    pass "the application log of the update mentions no backup"
  fi
  capture up-readyz share_https "$(share_url /readyz)"
  expect_json up-readyz ".status == \"ready\" and .setup == \"complete\" and .version == \"$IMAGE_VERSION\"" "/readyz reports the new release as ready"
  backup_listing >"$WORK/upgrade-backups-after"
  if cmp -s "$listing_before" "$WORK/upgrade-backups-after"; then
    pass "the update made no automatic backup ($(wc -l <"$listing_before" | tr -d ' ') files unchanged)"
  else
    fail "the backup directory changed during the update"
  fi

  step "Successful update: the data survives"
  capture up-stop2 dc stop app
  expect_rc 0 "docker compose stop app right after the update"
  digest_run "$statements" "$digest_after"
  # schema_migrations gains the new rows by definition (checked above), and the new release's worker schedules and runs
  # its own recurring jobs in scheduled_actions as soon as it starts.
  compare_digests "$digest_before" "$digest_after" "schema_migrations scheduled_actions" \
    "every other table keeps exactly its rows in the earlier release's columns across the update"
  capture up-start dc up -d app
  wait_for_cli_status 0 180 "the new release starts again on the migrated database"
  expect_catalog "$data/reader-key2.header" up-new-catalog "the Reader's key from before the update reads the published video"
  expect_hash_index "the update filled the hash index journal from the earlier release's catalog"
  web up-new-admin "$data/admin3.jar" POST /api/web/session "$data/admin-signin2.json"
  expect_status up-new-admin 200 "the Administrator signs in with the same password"
  web up-new-reader "$data/reader3.jar" POST /api/web/session "$data/reader-signin.json"
  expect_status up-new-reader 200 "the Reader signs in with the same password"

  step "A newer backup is incompatible with the earlier release"
  guide_run up-backup-new backup
  expect_rc 0 "block 'backup' with the new release"
  capture old-verifies-new docker run --rm --label "org.pacanido.metashare.ops-run=$RUN_ID" -v "$CURRENT_SHARE/backups:/data/backups:ro" \
    "$OLD_IMAGE" backup verify "$(jq -r .file "$CURRENT_SHARE/backup.json")" --json
  expect_rc 9 "the earlier release refuses a backup of the newer release"

  step "Upgrade: remove the disposable share"
  capture up-down dc down --volumes --remove-orphans
  expect_rc 0 "docker compose down --volumes"
}

# The move crosses releases, as it does for an operator: an earlier release that pinned PostgreSQL 17 writes the backup,
# and the current build, which pins PostgreSQL 18, verifies and restores it. The earlier release writes sealed backups.
scenario_pgmajor() {
  prepare_sealed_release
  step "PostgreSQL major: an earlier release ($SEALED_VERSION) pinned PostgreSQL 17"
  local deploy17="$WORK/pg17-deploy"
  mkdir -p "$deploy17"
  cp -R "$SEALED_DEPLOY/." "$deploy17/"
  local pins
  pins=$(grep -c 'image: postgres:18-alpine' "$deploy17/compose.yaml" || true)
  expect_eq "$pins" "1" "compose.yaml pins exactly one PostgreSQL image, postgres:18-alpine"
  sed -i.orig 's|image: postgres:18-alpine|image: postgres:17-alpine|' "$deploy17/compose.yaml" && rm -f "$deploy17/compose.yaml.orig"
  upgrade_install pgmajor "$deploy17" "$SEALED_IMAGE" "$PGMAJOR_HTTP_PORT" "$PGMAJOR_HTTPS_PORT"
  capture pg-old-version cli version
  expect_eq "$(out pg-old-version)" "$SEALED_VERSION" "the share runs the earlier release"
  capture pg-version-17 psql_q "SHOW server_version_num"
  if [[ "$(out pg-version-17)" == 17* ]]; then pass "the share runs on PostgreSQL $(out pg-version-17)"; else fail "server version: $(out pg-version-17)"; fi

  step "PostgreSQL major: populate and back up"
  populate_share pg
  local data=$POP_DIR
  guide_run pg-backup backup
  expect_rc 0 "block 'backup' creates and verifies the backup with the earlier release"
  local pending_count
  pending_count=$(printf '%s\n' "$SEALED_PENDING" | grep -c . || true)
  capture new-verifies-sealed docker run --rm --label "org.pacanido.metashare.ops-run=$RUN_ID" -v "$CURRENT_SHARE/backups:/data/backups:ro" \
    "$IMAGE" backup verify "$(jq -r .file "$CURRENT_SHARE/backup.json")" --sha256 "$(jq -r .sha256 "$CURRENT_SHARE/backup.json")" --json
  expect_rc 0 "the current build verifies the earlier release's sealed backup"
  expect_json new-verifies-sealed ".intact and .restorable and (.pendingMigrations | length) == $pending_count" \
    "it is intact and restorable, with the $pending_count migrations a restore would apply"
  capture pg-stop dc stop app
  local statements="$WORK/pg-digest.sql" before="$WORK/pg-digest-before" after="$WORK/pg-digest-after"
  digest_statements "$statements"
  digest_run "$statements" "$before"

  step "PostgreSQL major: only switching the image shows an empty share (the guide's warning)"
  # The new release's deployment files and image, keeping .env, secrets/, and backups/.
  cp "$REPO_ROOT/deploy/compose.yaml" "$REPO_ROOT/deploy/compose.caddy.yaml" "$REPO_ROOT/deploy/compose.proxy.yaml" \
    "$REPO_ROOT/deploy/compose.storage.yaml" "$REPO_ROOT/deploy/Caddyfile" "$REPO_ROOT/deploy/example.env" "$CURRENT_SHARE/"
  local GUIDE_NEW_IMAGE=$IMAGE GUIDE_OLD_IMAGE=$SEALED_IMAGE
  guide_env env-update
  capture pg-switch dc up -d
  expect_rc 0 "docker compose up -d with the release that pins PostgreSQL 18, on the old volume"
  wait_for_cli_status 6 180 "status reports awaiting setup: PostgreSQL 18 created a new, empty database next to the old one"

  step "PostgreSQL major: backup, fresh volume, restore with the guide's blocks"
  guide_run pg-remove pg-major-remove 120
  expect_rc 0 "block 'pg-major-remove' stops the share and removes the database volume"
  capture pg-volume docker volume ls -q --filter "name=^${PROJECT}_pgdata$"
  expect_eq "$(out pg-volume)" "" "the database volume is gone"
  guide_run pg-restore pg-major-restore 300
  expect_rc 0 "block 'pg-major-restore' starts PostgreSQL 18 on a fresh volume, restores, and starts the share"
  if grep -q '"restored":true' "$OUT_DIR/pg-restore.out" && grep -q '"replacedExisting":false' "$OUT_DIR/pg-restore.out" \
    && grep -q '"apiKeysRevoked":0' "$OUT_DIR/pg-restore.out"; then
    pass "the restore into the fresh volume needed no confirmation and kept the API keys"
  else
    fail "restore output: $(head -c 800 "$OUT_DIR/pg-restore.out")"
  fi
  local applied
  applied=$(grep -m 1 '"restored"' "$OUT_DIR/pg-restore.out" | jq -r '.migrationsApplied | length')
  expect_eq "$applied" "$pending_count" "the restore applied the $pending_count migrations the earlier release lacked"
  capture pg-new-version cli version
  expect_eq "$(out pg-new-version)" "$IMAGE_VERSION" "the share runs the current build"
  capture pg-status cli status --json
  expect_rc 0 "status reports ready"
  capture pg-version-18 psql_q "SHOW server_version_num"
  if [[ "$(out pg-version-18)" == 18* ]]; then pass "the share now runs on PostgreSQL $(out pg-version-18)"; else fail "server version: $(out pg-version-18)"; fi

  step "PostgreSQL major: the data is the same"
  capture pg-stop2 dc stop app
  digest_run "$statements" "$after"
  # A backup leaves out the tables of BackupTables.Excluded by design (decision record 0018). The restore marks the
  # share for review (setup_state), logs itself (audit_log), and schedules its post-restore checks (scheduled_actions).
  local excluded
  excluded=$(backup_excluded_tables)
  [[ "$excluded" == *sessions* ]] || fail "could not read BackupTables.Excluded from the source"
  compare_digests "$before" "$after" "$excluded setup_state audit_log scheduled_actions" \
    "every table the backup covers is identical after the move, apart from the restore's own review state, log entry, and checks"
  capture pg-start dc up -d app
  wait_for_cli_status 0 180 "the share starts again"
  json_body "$data/admin-signin2.json" '{username: "admin", password: ($p | rtrimstr("\n"))}' --rawfile p "$CURRENT_SHARE/admin-password"
  web pg-admin "$data/admin2.jar" POST /api/web/session "$data/admin-signin2.json"
  expect_status pg-admin 200 "the Administrator signs in"
  json_body "$data/empty.json" '{}'
  web pg-reopen "$data/admin2.jar" POST /api/web/admin/restore-review/reopen "$data/empty.json"
  expect_status pg-reopen 200 "the Administrator reopens the share"
  expect_catalog "$data/reader-key.header" pg-catalog "the Reader's key from before the move still reads the published video"
  expect_hash_index "the restore filled the hash index journal from the restored catalog"

  step "PostgreSQL major: remove the disposable share"
  capture pg-down dc down --volumes --remove-orphans
  expect_rc 0 "docker compose down --volumes"
}
