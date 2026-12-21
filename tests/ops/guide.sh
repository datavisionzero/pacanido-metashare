# shellcheck shell=bash disable=SC2034,SC2153
# The deployment guide, executed word for word (acceptance cases M6-01 and M6-02). Sourced by run.sh.
#
# docs/Deployment.md marks every command block that the suites execute with an HTML comment on the line before its
# fence:
#
#   <!-- ops-test: setup-code -->
#   ```sh
#   ...
#   ```
#
# guide_block extracts a block, guide_run executes it in the share directory after applying the substitutions that the
# guide's section "Verification of this guide" lists (the operator's inputs and the local environment), and guide_env
# applies an `env-...` block to .env. A missing or empty block fails the run, so the guide and the tests cannot drift.

GUIDE="$REPO_ROOT/docs/Deployment.md"
RUSTFS_IMAGE="rustfs/rustfs:1.0.4"

# guide_block <name>: prints the block's lines without the fence, with the fence's indentation removed.
guide_block() {
  local name=$1 text
  text=$(awk -v marker="<!-- ops-test: $name -->" '
    { line = $0; sub(/^[ \t]+/, "", line) }
    state == 0 && line == marker { state = 1; next }
    state == 1 {
      if (line ~ /^```/) { indent = index($0, "`") - 1; state = 2; next }
      if (line != "") { exit 3 }
      next
    }
    state == 2 {
      if (line ~ /^```/) { found = 1; exit }
      print substr($0, indent + 1)
    }
    END { if (!found) exit 3 }' "$GUIDE") || fail "docs/Deployment.md has no command block marked '$name'"
  [[ -n "${text//[[:space:]]/}" ]] || fail "the guide's block '$name' is empty"
  printf '%s\n' "$text"
}

# The substitutions of the guide's section "Verification of this guide", in order. Values come from the scenario.
guide_substitute() { # <text>
  local text=$1
  text=${text//https:\/\/metashare.example.com/https://$SHARE_HOST:$SHARE_PORT}
  text=${text//metashare.example.com/$SHARE_HOST}
  text=${text//metashare.test:18443/$SHARE_HOST:$SHARE_PORT}
  text=${text//10.84.84./$GUIDE_EDGE_PREFIX.}
  text=${text//https:\/\/storage.example.com/${GUIDE_S3_ENDPOINT:-https://storage.example.com}}
  text=${text//example-region/${GUIDE_S3_REGION:-example-region}}
  text=${text//metashare-images/${GUIDE_S3_BUCKET:-metashare-images}}
  text=${text//\/path\/to\/s3-access-key/${GUIDE_S3_ACCESS_KEY_FILE:-/path/to/s3-access-key}}
  text=${text//\/path\/to\/s3-secret-key/${GUIDE_S3_SECRET_KEY_FILE:-/path/to/s3-secret-key}}
  text=${text//ghcr.io\/datavisionzero\/pacanido-metashare:0.1.0-rc.2/${GUIDE_NEW_IMAGE:-$IMAGE}}
  text=${text//ghcr.io\/datavisionzero\/pacanido-metashare:0.1.0-rc.1/${GUIDE_OLD_IMAGE:-$IMAGE}}
  printf '%s' "$text"
}

# The command shims of the same section. They are defined in the script that runs a block, never in the suite itself.
guide_shims() {
  cat <<'SHIMS'
curl() { command curl --cacert "$OPS_SHIM_CA" --resolve "$OPS_SHIM_RESOLVE" "$@"; }
sudo() {
  if [[ "$*" == "install -d -m 0700 -o 1654 -g 1654 backups" ]]; then
    mkdir -p backups
    command docker run --rm --label "org.pacanido.metashare.ops-run=$OPS_SHIM_RUN" --user 0 --entrypoint sh \
      -v "$PWD/backups:/b" "$OPS_SHIM_IMAGE" -c 'chown 1654:1654 /b && chmod 0700 /b'
  else
    echo "ops shim: unexpected sudo command: $*" >&2
    return 97
  fi
}
docker() {
  if [[ "${1:-} ${2:-}" == "compose pull" ]]; then
    shift 2
    local services="$*" pull=() service
    [[ -n "$services" ]] || services=$(command docker compose config --services)
    for service in $services; do
      [[ "$service" == app ]] || pull+=("$service")
    done
    echo "ops shim: the application image is built locally; pulling only: ${pull[*]:-nothing}" >&2
    [[ ${#pull[@]} -eq 0 ]] || command docker compose pull --quiet ${pull[@]+"${pull[@]}"}
  else
    command docker "$@"
  fi
}
SHIMS
}

# guide_run <capture-name> <block> [timeout-seconds]: runs the block in the share directory as one bash script without
# set -e, -u, or pipefail, the way `sh -c` runs it for an operator or an agent, so RC is the block's own exit status
# (decision record 0030). Output goes to $OUT_DIR/<capture-name>.out and .err.
guide_run() {
  local name=$1 block=$2 timeout=${3:-300} script="$WORK/guide-$1.sh" body
  body=$(guide_block "$block")
  {
    guide_shims
    printf 'cd %q || exit 99\n' "$CURRENT_SHARE"
    guide_substitute "$body"
    printf '\n'
  } >"$script"
  LAST_CAPTURE=$name
  set +e
  OPS_SHIM_CA="$SHARE_CA" OPS_SHIM_RESOLVE="$SHARE_HOST:$SHARE_PORT:127.0.0.1" OPS_SHIM_IMAGE="$IMAGE" OPS_SHIM_RUN="$RUN_ID" \
    run_with_timeout "$timeout" bash "$script" </dev/null >"$OUT_DIR/$name.out" 2>"$OUT_DIR/$name.err"
  RC=$?
  set -e
  BACKUP_DIRS_TO_RETURN+=("$CURRENT_SHARE/backups")
}

# guide_env <block>: writes every KEY=VALUE line of an env block into .env, after the substitutions.
guide_env() {
  local block=$1 line key value count=0
  while IFS= read -r line; do
    [[ "$line" =~ ^([A-Z0-9_]+)=(.*)$ ]] || continue
    key=${BASH_REMATCH[1]}
    value=$(guide_substitute "${BASH_REMATCH[2]}")
    set_env "$CURRENT_SHARE/.env" "$key" "$value"
    count=$((count + 1))
  done < <(guide_block "$block")
  ((count > 0)) || fail "the guide's block '$block' sets no variable"
}

# file_mode <path>: the permission bits in octal, with GNU or BSD stat.
file_mode() { stat -c '%a' "$1" 2>/dev/null || stat -f '%Lp' "$1"; }

# run_with_timeout <seconds> <command...>: ends the command and its children after the timeout (exit 124).
run_with_timeout() {
  local seconds=$1
  shift
  "$@" &
  local pid=$! flag="$WORK/timeout-$RANDOM-$RANDOM"
  (
    sleep "$seconds"
    touch "$flag"
    pkill -TERM -P "$pid" 2>/dev/null
    kill -TERM "$pid" 2>/dev/null
  ) </dev/null >/dev/null 2>&1 &
  local watchdog=$!
  local status=0
  wait "$pid" || status=$?
  kill "$watchdog" 2>/dev/null
  wait "$watchdog" 2>/dev/null
  if [[ -e "$flag" ]]; then
    rm -f "$flag"
    return 124
  fi
  return $status
}

# A fresh share directory with the deployment files, as after step 1. The guide's blocks do the rest.
new_guide_share() { # <name> [deploy-source-dir]
  local name=$1 source=${2:-$REPO_ROOT/deploy}
  CURRENT_SHARE="$WORK/$name"
  mkdir -p "$CURRENT_SHARE"
  cp -R "$source/." "$CURRENT_SHARE/"
  chmod 0644 "$CURRENT_SHARE"/Caddyfile "$CURRENT_SHARE"/*.yaml "$CURRENT_SHARE"/example.env
  PROJECTS_TO_REMOVE+=("$CURRENT_SHARE")
}

# The test's own values that the guide leaves to the operator: project name, image, ports, and subnet.
guide_overrides() { # <mode>
  local env="$CURRENT_SHARE/.env"
  set_env "$env" COMPOSE_PROJECT_NAME "$PROJECT"
  set_env "$env" METASHARE_IMAGE "$IMAGE"
  set_env "$env" METASHARE_EDGE_SUBNET "$GUIDE_EDGE_PREFIX.0/24"
  set_env "$env" METASHARE_CADDY_ADDRESS "$GUIDE_EDGE_PREFIX.10"
  set_env "$env" METASHARE_PUBLIC_URL "https://$SHARE_HOST:$SHARE_PORT/"
  case "$1" in
    caddy)
      set_env "$env" CADDY_HTTP_PORT "$GUIDE_HTTP_PORT"
      set_env "$env" CADDY_HTTPS_PORT "$SHARE_PORT"
      ;;
    proxy)
      set_env "$env" APP_PORT "$GUIDE_APP_PORT"
      # The guide's second variant for METASHARE_TRUSTED_PROXIES: a proxy container with a fixed edge address.
      set_env "$env" METASHARE_TRUSTED_PROXIES "$GUIDE_EDGE_PREFIX.20"
      ;;
  esac
}

scenario_guide() {
  guide_install caddy
  guide_install proxy
}

# guide_install <caddy|proxy>: the guide's steps 2 to 9 in a disposable share, then the configured-share check, the
# emergency recovery (Caddy mode), and a rerun of every step.
guide_install() {
  local mode=$1
  step "Guide ($mode): fresh share with the deployment files"
  PROJECT="metashare-ops-guide-$mode-$RUN_ID"
  new_guide_share "guide-$mode"
  GUIDE_EDGE_PREFIX="10.$((RANDOM % 30 + 220)).$((RANDOM % 200 + 20))"
  SHARE_HOST="metashare.test"
  if [[ "$mode" == caddy ]]; then
    SHARE_PORT=$GUIDE_HTTPS_PORT
    SHARE_CA="$CURRENT_SHARE/root.crt"
  else
    SHARE_PORT=$GUIDE_PROXY_HTTPS_PORT
    SHARE_CA="$WORK/guide-proxy-tls/ca.crt"
  fi
  GUIDE_S3_ENDPOINT="" GUIDE_S3_REGION="" GUIDE_S3_BUCKET="" GUIDE_S3_ACCESS_KEY_FILE="" GUIDE_S3_SECRET_KEY_FILE=""

  step "Guide ($mode), step 2: configure"
  guide_run "guide-$mode-configure" configure
  expect_rc 0 "block 'configure' creates .env from example.env"
  if [[ "$mode" == caddy ]]; then
    guide_env env-caddy
    guide_env env-local
  else
    guide_env env-proxy
  fi
  guide_overrides "$mode"

  step "Guide ($mode), step 3: protected files"
  guide_run "guide-$mode-protected" protected-files
  expect_rc 0 "block 'protected-files' creates the database password, the setup code file, and the backup directory"
  expect_eq "$(file_mode "$CURRENT_SHARE/secrets") $(file_mode "$CURRENT_SHARE/secrets/db_password") $(file_mode "$CURRENT_SHARE/secrets/setup_code")" "700 644 644" \
    "the secrets directory is owner-only and the files are readable by the container users"
  local db_password_before
  db_password_before=$(shasum -a 256 "$CURRENT_SHARE/secrets/db_password" | cut -d' ' -f1)

  step "Guide ($mode), step 5: object storage configuration"
  # The operator's provider: throwaway keys in owner-only files and a bucket name. The storage container itself joins
  # the edge network after the first start, which creates that network.
  guide_prepare_storage_keys
  guide_env env-storage
  if [[ "$mode" == proxy ]]; then
    # The guide's note for the existing proxy mode: the first line names compose.proxy.yaml instead.
    set_env "$CURRENT_SHARE/.env" COMPOSE_FILE "compose.yaml:compose.proxy.yaml:compose.storage.yaml"
  fi
  guide_run "guide-$mode-storage-keys" storage-keys
  expect_rc 0 "block 'storage-keys' copies the object storage keys into protected files"
  capture "guide-$mode-config" dc config --quiet
  expect_rc 0 "docker compose config accepts the configuration from the guide's blocks"
  capture "guide-$mode-services" dc config --services
  if [[ "$mode" == caddy ]]; then
    expect_eq "$(sort "$OUT_DIR/guide-$mode-services.out" | tr '\n' ' ')" "app caddy postgres " "services are app, postgres, and caddy"
  else
    expect_eq "$(sort "$OUT_DIR/guide-$mode-services.out" | tr '\n' ' ')" "app postgres " "services are app and postgres, without Caddy"
  fi

  step "Guide ($mode), step 6: start"
  guide_run "guide-$mode-start" start-local
  expect_rc 0 "block 'start-local' starts the share from the checkout image"
  guide_attach_storage

  step "Guide ($mode), step 7: wait for the right state"
  guide_run "guide-$mode-wait" wait 240
  expect_rc 0 "block 'wait' ends once the server has left the starting state"
  capture "guide-$mode-status-pending" cli status --json
  expect_rc 6 "status reports awaiting setup"
  expect_json "guide-$mode-status-pending" ".state == \"awaiting_setup\" and .version == \"$IMAGE_VERSION\"" \
    "status --json names the state and the installed version"
  if [[ "$mode" == caddy ]]; then
    guide_run "guide-$mode-trust" trust-local-ca 90
    expect_rc 0 "block 'trust-local-ca' copies Caddy's root certificate and reaches /healthz over HTTPS with it"
    chmod 0644 "$SHARE_CA"
  else
    guide_start_nginx
  fi
  capture "guide-$mode-healthz" share_https "$(share_url /healthz)"
  expect_json "guide-$mode-healthz" '.status == "alive"' "/healthz answers over HTTPS at the domain root"
  capture "guide-$mode-readyz-pending" share_https "$(share_url /readyz)"
  expect_json "guide-$mode-readyz-pending" ".status == \"ready\" and .setup == \"pending\" and .version == \"$IMAGE_VERSION\"" \
    "/readyz reports ready with setup pending over HTTPS"

  if [[ "$mode" == caddy ]]; then
    step "Guide (caddy): command failures before setup (M6-02)"
    capture recover-pending cli admin recover --username admin --password-file - --json
    expect_rc 6 "admin recover before setup exits 6 (awaiting setup)"
    expect_json recover-pending '.error.code != null' "the refusal is a JSON error"
    capture backup-verify-none dc run --rm --no-deps -T app backup verify /data/backups/none.zip --json
    expect_rc 2 "backup verify of a missing file exits 2"
  fi

  step "Guide ($mode), step 8: setup without a browser"
  guide_run "guide-$mode-setup-code" setup-code
  expect_rc 0 "block 'setup-code' retrieves the generated code into an owner-only file"
  expect_eq "$(file_mode "$CURRENT_SHARE/setup-code")" "600" "setup-code is readable by its owner only"
  guide_run "guide-$mode-admin-password" admin-password
  expect_rc 0 "block 'admin-password' creates the Administrator password file"
  local first second
  if [[ "$mode" == caddy ]]; then first=setup-stdin second=setup-files; else first=setup-files second=setup-stdin; fi
  guide_run "guide-$mode-$first" "$first"
  expect_rc 0 "block '$first' completes setup"
  expect_json "guide-$mode-$first" ".result == \"configured\" and .shareName == \"My Share\" and .administrator == \"admin\" and .signInUrl == \"$(share_url /)\"" \
    "setup reports the share, the Administrator, and the public HTTPS sign-in address"
  guide_run "guide-$mode-$second" "$second"
  expect_rc 3 "block '$second' afterwards changes nothing (exit 3)"
  expect_json "guide-$mode-$second" '.error.code == "setup_complete"' "the JSON error names setup_complete"
  assert_no_secret "$CURRENT_SHARE/setup-code" "setup output contains no setup code" \
    "$OUT_DIR/guide-$mode-$first.out" "$OUT_DIR/guide-$mode-$first.err" "$OUT_DIR/guide-$mode-$second.out" "$OUT_DIR/guide-$mode-$second.err"
  assert_no_secret "$CURRENT_SHARE/admin-password" "setup output contains no Administrator password" \
    "$OUT_DIR/guide-$mode-$first.out" "$OUT_DIR/guide-$mode-$first.err" "$OUT_DIR/guide-$mode-$second.out" "$OUT_DIR/guide-$mode-$second.err"

  step "Guide ($mode), step 9: verify over HTTPS"
  guide_run "guide-$mode-verify" verify
  expect_rc 0 "block 'verify' runs status, version, /readyz, and the bootstrap document"
  if grep -q "\"setup\":\"complete\"" "$OUT_DIR/guide-$mode-verify.out" && grep -q '"name":"My Share"' "$OUT_DIR/guide-$mode-verify.out" \
    && grep -qx "$IMAGE_VERSION" "$OUT_DIR/guide-$mode-verify.out"; then
    pass "the output shows the version, setup complete, and the share name"
  else
    fail "unexpected verify output: $(head -c 800 "$OUT_DIR/guide-$mode-verify.out")"
  fi
  guide_run "guide-$mode-verify-urls" verify-urls
  expect_rc 0 "block 'verify-urls' signs in and reads the public URLs and the storage state"
  guide_check_urls "guide-$mode-verify-urls"
  if [[ -e "$CURRENT_SHARE/cookies" || -e "$CURRENT_SHARE/session.json" ]]; then fail "verify-urls left the session files behind"; fi
  pass "verify-urls removes its session files"

  step "Guide ($mode): exposure, private PostgreSQL, and object storage"
  SHARE_APP_PORT=$GUIDE_APP_PORT check_published_ports "$mode"
  check_postgres_private
  capture "guide-$mode-s3-env" docker inspect -f '{{json .Config.Env}}' "$(dc ps -q app)"
  assert_no_secret "$GUIDE_S3_SECRET_KEY_FILE" "the container environment holds the storage key file paths, not the keys" \
    "$OUT_DIR/guide-$mode-s3-env.out"
  capture "guide-$mode-logs" dc logs --no-color
  assert_no_secret "$GUIDE_S3_SECRET_KEY_FILE" "no container log contains the object storage secret key" "$OUT_DIR/guide-$mode-logs.out"
  assert_no_secret "$CURRENT_SHARE/admin-password" "no container log contains the Administrator password" "$OUT_DIR/guide-$mode-logs.out"
  assert_no_secret "$CURRENT_SHARE/secrets/db_password" "no container log contains the database password" "$OUT_DIR/guide-$mode-logs.out"

  step "Guide ($mode): check the configured share"
  guide_run "guide-$mode-check" check-configured
  expect_rc 0 "block 'check-configured' succeeds against the configured share"
  if grep -q '"state":"ready","setup":"complete"' "$OUT_DIR/guide-$mode-check.out"; then
    pass "the check reports setup complete and ready for sign-in"
  else
    fail "check output: $(head -c 600 "$OUT_DIR/guide-$mode-check.out")"
  fi

  # MF4-02. Catch fallback HTML, redirects and stale copies in the installed public documentation.
  local guide
  for guide in integration-guide metadata-source contribution-v1; do
    capture "guide-$mode-$guide" share_https "$(share_url "/api-docs/$guide.md")"
    expect_rc 0 "fetch $guide over HTTPS"
    if cmp -s "$REPO_ROOT/docs/api/$guide.md" "$OUT_DIR/guide-$mode-$guide.out"; then
      pass "the served $guide matches this checkout"
    else
      fail "the served $guide differs from docs/api/$guide.md"
    fi
  done
  guide_own_share "$mode"

  step "Guide ($mode): rerun every step of the guide"
  local before="$WORK/guide-$mode-state-before" after="$WORK/guide-$mode-state-after"
  database_state >"$before"
  local block expected
  for block in configure protected-files storage-keys start-local start wait setup-code admin-password setup-stdin setup-files verify verify-urls check-configured \
    own-share-keys own-share-check own-share-allowance; do
    expected=0
    case "$block" in setup-code | setup-stdin | setup-files) expected=3 ;; esac
    guide_run "guide-$mode-rerun-$block" "$block" 240
    expect_rc "$expected" "rerunning block '$block'"
  done
  guide_check_urls "guide-$mode-rerun-verify-urls"
  expect_eq "$(shasum -a 256 "$CURRENT_SHARE/secrets/db_password" | cut -d' ' -f1)" "$db_password_before" \
    "the rerun kept the database password file"
  if [[ -s "$CURRENT_SHARE/setup-code" ]]; then pass "the rerun kept setup-code"; else fail "the rerun emptied setup-code"; fi
  database_state >"$after"
  if cmp -s "$before" "$after"; then
    pass "accounts, password hashes, settings, and the setup state are identical before and after the rerun"
  else
    fail "the database state changed during the rerun: $(diff "$before" "$after" | grep -c '^[<>]') differing lines"
  fi
  expect_eq "$(grep -c '^member|' "$after")" "1" "exactly one account exists: the first Administrator"
  expect_eq "$(share_sql "SELECT count(*) FROM api_keys")" "2" "the rerun created no further key"

  # Last, because it enrolls 2FA and changes the password that the guide's verification blocks use.
  if [[ "$mode" == caddy ]]; then
    guide_recover
  fi

  step "Guide ($mode): remove the disposable share"
  [[ "$mode" == proxy ]] && docker rm -f "$PROJECT-nginx" >/dev/null 2>&1
  docker rm -f "$PROJECT-s3" >/dev/null 2>&1
  capture "guide-$mode-down" dc down --volumes --remove-orphans
  expect_rc 0 "docker compose down --volumes removes the disposable share"
}

# One value from the share's database.
share_sql() { dc exec -T postgres psql -U metashare -d metashare -tA -c "$1" </dev/null; }

# own_call <capture-name> <key-file> <method> <path under /api/> [json] [operation-key]: a request with a member
# key. Send the key and request body to curl through standard input. The response goes to $OUT_DIR/<capture-name>.out, the status to
# OWN_STATUS.
own_call() {
  local name=$1 key=$2 method=$3 path=$4 body=${5:-} operation=${6:-} args=()
  [[ -z "$body" ]] || args+=(-H 'Content-Type: application/json')
  [[ -z "$operation" ]] || args+=(-H "Idempotency-Key: $operation")
  LAST_CAPTURE=$name
  OWN_STATUS=$({
    printf 'header = "Authorization: Bearer %s"\n' "$(cat "$key")"
    if [[ -n "$body" ]]; then printf '%s' "$body" | jq -Rrs '"data-binary = " + @json'; fi
  } | share_https -K - -X "$method" -o "$OUT_DIR/$name.out" -w '%{http_code}' ${args[@]+"${args[@]}"} \
      "$(share_url "/api/$path")" 2>"$OUT_DIR/$name.err") || OWN_STATUS="no answer"
  RC=$OWN_STATUS
}

expect_http() { # expect_http <expected> <description>
  if [[ "$OWN_STATUS" == "$1" ]]; then pass "$2 (HTTP $OWN_STATUS)"; else fail "$2: expected HTTP $1, got $OWN_STATUS"; fi
}

# The guide's section "A share of your own" (MF1-08, MF1-09): its three blocks, then the path they prepare. The
# Editor's key alone publishes a video with a file and adds a second file. The server's key identifies the file, reads
# the record back, and cannot send observations with Read alone. One account takes part. Hashes are never printed.
guide_own_share() { # <mode>
  local mode=$1 p="guide-$1-own" editor="$CURRENT_SHARE/editor-key" server="$CURRENT_SHARE/server-key"
  step "Guide ($mode): a share of your own"
  guide_run "$p-keys" own-share-keys
  expect_rc 0 "block 'own-share-keys' creates one key for the Editor and one for the server"
  expect_eq "$(file_mode "$editor") $(file_mode "$server")" "600 600" "both key files are readable by their owner only"
  assert_no_secret "$editor" "the block prints no Editor key" "$OUT_DIR/$p-keys.out" "$OUT_DIR/$p-keys.err"
  assert_no_secret "$server" "the block prints no server key" "$OUT_DIR/$p-keys.out" "$OUT_DIR/$p-keys.err"
  if [[ -e "$CURRENT_SHARE/cookies" || -e "$CURRENT_SHARE/session.json" ]]; then fail "own-share-keys left the session files behind"; fi
  expect_eq "$(share_sql "SELECT string_agg(name, ',' ORDER BY name) FROM api_keys WHERE revoked_at IS NULL")" \
    "pacanido Editor,pacanido server" "the share holds exactly the two keys"

  guide_run "$p-check" own-share-check
  expect_rc 0 "block 'own-share-check' checks the two identities, both APIs and a proposed publication"
  assert_no_secret "$editor" "the checks print no Editor key" "$OUT_DIR/$p-check.out" "$OUT_DIR/$p-check.err"
  assert_no_secret "$server" "the checks print no server key" "$OUT_DIR/$p-check.out" "$OUT_DIR/$p-check.err"
  if jq -se '
      length == 3 and
      (.[0] | .role == "administrator" and .contractVersion == "1.0.0-draft.4" and .serverPermissions == ["read"] and
        (.permissions | sort) == ["confirm", "contribute", "manage_submissions", "read"])
      and (.[1] | .valid and .outcome == "publish_now")
      and (.[2] | .apiVersion == "1" and .syncCollections == ["hashIndex"] and
        (.capabilities | contains(["hashLookup", "batchLookup", "sync", "videoFetch"])))' \
    "$OUT_DIR/$p-check.out" >/dev/null 2>&1; then
    pass "the Editor's key belongs to the Administrator with four permissions, a proposal would be published at once, and the server's key reads discovery"
  else
    fail "unexpected API versions, permissions, publication outcome or matching capabilities"
  fi
  expect_eq "$(share_sql "SELECT count(*) FROM records")" "0" "the check stored nothing"

  guide_run "$p-allowance" own-share-allowance
  expect_rc 0 "block 'own-share-allowance' raises the Administrator's daily allowance"
  expect_eq "$(share_sql "SELECT value FROM share_settings WHERE key = 'api.daily_limit.administrator'")" "100000" \
    "the setting holds the new allowance"
  expect_eq "$(share_sql "SELECT count(*) FROM share_settings WHERE (key = 'contributions.direct_publication' AND value::text <> 'true') OR (key = 'matches.minimum_confirmations' AND value::text <> '0')")" \
    "0" "direct publication is on and no confirmation is required, as after setup"

  verify_own_publication "$p" "$editor" "$server" read
}

# MF1-08 uses a single key on the minimal installation. The deployment guide exercises the same calls with
# a separate key per application. Neither path sends session cookies after the member has created the keys.
verify_own_publication() { # <capture-prefix> <editor-key-file> <server-key-file> <read|confirm>
  local p=$1 editor=$2 server=$3 permission=$4 first second video version body
  first=$(random_secret 8) second=$(random_secret 8)
  body=$(jq -cn --arg h "$first" '{items: [{ref: "new-video", type: "video", action: "create",
    document: {title: "Harbor Lights", publishedOn: "2026-03-14"}, versions: [{oshash: $h, label: "1080p"}]}]}')
  own_call "$p-validate" "$editor" POST contributions/v1/proposals/validate "$body"
  expect_http 200 "the Editor's key validates the video with its first file"
  expect_json "$p-validate" '.valid and .outcome == "publish_now"' "the proposal can be published at once"
  local operation
  operation=$(random_secret 16)
  own_call "$p-publish" "$editor" POST contributions/v1/proposals "$body" "$operation"
  expect_http 201 "the Editor's key publishes a new video with one file"
  expect_json "$p-publish" '.outcome == "published" and .submissionId == null and (.recordIds["new-video"] | type == "string")' \
    "the answer is a publication with the permanent record ID and no submission"
  video=$(jq -r '.recordIds["new-video"]' "$OUT_DIR/$p-publish.out")
  own_call "$p-publish-again" "$editor" POST contributions/v1/proposals "$body" "$operation"
  expect_eq "$(jq -r '.recordIds["new-video"]' "$OUT_DIR/$p-publish-again.out")" "$video" "a retry with the same Idempotency-Key answers with the same record"
  own_call "$p-submissions" "$editor" GET contributions/v1/submissions
  expect_http 200 "the Editor's key lists its submissions"
  expect_json "$p-submissions" '.items | length == 0' "a direct publication is no submission"
  expect_eq "$(share_sql "SELECT (SELECT count(*) FROM submissions) + (SELECT count(*) FROM submission_events)")" "0" \
    "no submission and no feed entry exist"

  body=$(jq -cn --arg h "$first" '{hashes: {oshash: $h}}')
  own_call "$p-lookup" "$server" POST v1/lookup "$body"
  expect_http 200 "the server's key identifies the file"
  expect_json "$p-lookup" '.confidence == "exact"' "the match is exact"
  # Stream the unknown lookup value directly, even when the caller keeps the test directory after a failure.
  body=$(random_secret 8 | jq -cR --arg a "$first" '{items: [{id: 1, hashes: {oshash: $a}}, {id: 2, hashes: {oshash: .}}]}')
  own_call "$p-batch" "$server" POST v1/lookup/batch "$body"
  expect_http 200 "the server's key identifies a batch"
  expect_json "$p-batch" '(.results | map(select(.id == 1))[0].match.confidence == "exact") and (.results | map(select(.id == 2))[0].status == "missing")' \
    "the known file is an exact match and the unknown file is missing"

  # MF2-12. Take the snapshot before the second file arrives. Keep its opaque checkpoint out of diagnostics.
  own_call "$p-index" "$server" POST v1/sync '{"collection":"hashIndex","limit":100}'
  LAST_CAPTURE=""
  expect_http 200 "the server's key reads the hash index over HTTPS"
  jq -e --arg v "$video" '.mode == "snapshot" and (.checkpoint | length > 0) and
    (.items | length == 1) and .items[0].id == $v and (.items[0].versions | length == 1)' \
    "$OUT_DIR/$p-index.out" >/dev/null || fail "the snapshot lacks the first publication or a checkpoint"
  body=$(jq -cn --arg h "$second" '{oshash: $h, label: "4K"}')
  own_call "$p-version" "$editor" POST "contributions/v1/videos/$video/versions" "$body" "$(random_secret 16)"
  expect_http 201 "the Editor's key adds a second file to the video"
  expect_json "$p-version" '.outcome == "added" and (.version.id | type == "string")' "the second file is added at once"
  version=$(jq -r '.version.id' "$OUT_DIR/$p-version.out")

  body=$(jq -c '{collection:"hashIndex", limit:100, cursor:.checkpoint}' "$OUT_DIR/$p-index.out")
  own_call "$p-changes" "$server" POST v1/sync "$body"
  LAST_CAPTURE=""
  expect_http 200 "the server's key resumes the index from the checkpoint"
  body=$(jq -cn --arg v "$video" '{id:$v}')
  own_call "$p-fetch" "$server" POST v1/video "$body"
  LAST_CAPTURE=""
  expect_http 200 "the server's key fetches one complete video over HTTPS"
  jq -e --arg v "$video" --slurpfile delta "$OUT_DIR/$p-changes.out" '
    def files: map({id, hashes}) | sort_by(.id);
    .video.id == $v and $delta[0].mode == "changes" and ($delta[0].checkpoint | length > 0) and
    $delta[0].deleted == [] and ($delta[0].items | length == 1) and $delta[0].items[0].id == $v and
    ($delta[0].items[0].versions | length == 2 and all(.confidence == "exact")) and
    ((.versions | files) == ($delta[0].items[0].versions | files))' "$OUT_DIR/$p-fetch.out" >/dev/null \
    || fail "the changed index item and the fetched versions disagree"
  pass "the fetched video and the change set agree on both file versions"

  body=$(jq -cn --arg v "$video" '{items: [$v]}')
  own_call "$p-read" "$server" POST contributions/v1/records/batch "$body"
  expect_http 200 "the server's key reads the matched video in a batch"
  expect_json "$p-read" '.items[0] | .status == "published" and .document.title == "Harbor Lights" and (.versions | length == 2 and all(.confidence == "exact"))' \
    "the record is published with both files as exact matches"

  body=$(jq -cn --arg v "$video" --arg i "$version" --arg h "$second" '{items: [{videoId: $v, versionId: $i, oshash: $h}]}')
  own_call "$p-observation" "$server" POST contributions/v1/match-observations "$body" "$(random_secret 16)"
  if [[ "$permission" == confirm ]]; then
    expect_http 200 "the server's key sends its observation"
    expect_json "$p-observation" '.items[0].status == "own_match"' "the observation of the member's own file answers own_match"
  else
    expect_http 403 "a Read-only server key cannot send observations"
    expect_json "$p-observation" '.code == "insufficient_scope"' "an observation requires Confirm"
  fi
  expect_eq "$(share_sql "SELECT (SELECT count(*) FROM members) || ' ' || (SELECT count(*) FROM hash_confirmations)")" "1 0" \
    "one account took part, and the observation counted nothing"
  expect_eq "$(share_sql "SELECT (SELECT stale FROM hash_index_state) || ' ' || count(*) || ' ' || coalesce(sum(jsonb_array_length(versions)), 0) FROM hash_index_items WHERE to_seq IS NULL")" \
    "false 1 2" "the hash index journal holds the video with both files and is not stale"
}

# Creates the operator's storage inputs: throwaway keys in owner-only files, a bucket name, endpoint, and region.
guide_prepare_storage_keys() {
  local keys="$WORK/$PROJECT-s3-keys"
  install -d -m 0700 "$keys"
  write_secret "$keys/access-key" "ops$(random_secret 8)"
  write_secret "$keys/secret-key" "$(random_secret 20)"
  GUIDE_S3_ENDPOINT="http://$PROJECT-s3:9000"
  GUIDE_S3_REGION="us-east-1"
  GUIDE_S3_BUCKET="ops-guide-$(random_secret 4)"
  GUIDE_S3_ACCESS_KEY_FILE="$keys/access-key"
  GUIDE_S3_SECRET_KEY_FILE="$keys/secret-key"
}

# Starts the storage container on the edge network that the first `up` created and creates the private bucket.
guide_attach_storage() {
  local name="$PROJECT-s3" keys="$WORK/$PROJECT-s3-keys"
  printf 'RUSTFS_ACCESS_KEY=%s\nRUSTFS_SECRET_KEY=%s\n' "$(cat "$keys/access-key")" "$(cat "$keys/secret-key")" >"$keys/env"
  CONTAINERS_TO_REMOVE+=("$name")
  capture s3-start docker run -d --name "$name" --label "org.pacanido.metashare.ops-run=$RUN_ID" \
    --network "${PROJECT}_edge" --env-file "$keys/env" "$RUSTFS_IMAGE" /data
  expect_rc 0 "an S3-compatible storage container ($RUSTFS_IMAGE) starts on the edge network"
  printf 'user = "%s:%s"\n' "$(cat "$keys/access-key")" "$(cat "$keys/secret-key")" >"$keys/curl.conf"
  local deadline=$((SECONDS + 60)) code
  while :; do
    code=$(docker run --rm -i --label "org.pacanido.metashare.ops-run=$RUN_ID" --network "${PROJECT}_edge" "$CURL_IMAGE" \
      -sS -o /dev/null -w '%{http_code}' -K - --aws-sigv4 "aws:amz:$GUIDE_S3_REGION:s3" -X PUT \
      "$GUIDE_S3_ENDPOINT/$GUIDE_S3_BUCKET" <"$keys/curl.conf" 2>/dev/null || true)
    [[ "$code" == "200" ]] && break
    ((SECONDS < deadline)) || fail "creating the private test bucket failed (HTTP $code)"
    sleep 1
  done
  capture s3-anonymous docker run --rm --label "org.pacanido.metashare.ops-run=$RUN_ID" --network "${PROJECT}_edge" "$CURL_IMAGE" \
    -sS -o /dev/null -w '%{http_code}' "$GUIDE_S3_ENDPOINT/$GUIDE_S3_BUCKET/"
  if [[ "$(out s3-anonymous)" == 403 ]]; then pass "the test bucket is private (an unsigned request gets 403)"; else fail "unsigned bucket listing: $(out s3-anonymous)"; fi
}

# The operator's existing proxy: a throwaway nginx on the edge network at the address the share trusts.
guide_start_nginx() {
  make_test_tls "$WORK/guide-proxy-tls"
  local name="$PROJECT-nginx"
  CONTAINERS_TO_REMOVE+=("$name")
  capture guide-nginx docker run -d --name "$name" --label "org.pacanido.metashare.ops-run=$RUN_ID" \
    --network "${PROJECT}_edge" --ip "$GUIDE_EDGE_PREFIX.20" -p "127.0.0.1:$SHARE_PORT:443" \
    -v "$OPS_ROOT/proxy/nginx.conf:/etc/nginx/nginx.conf:ro" \
    -v "$WORK/guide-proxy-tls/server.crt:/etc/nginx/tls/server.crt:ro" \
    -v "$WORK/guide-proxy-tls/server.key:/etc/nginx/tls/server.key:ro" \
    "$NGINX_IMAGE"
  expect_rc 0 "the operator's proxy (nginx) starts on the edge network at the trusted address"
  local deadline=$((SECONDS + 30))
  until share_https -o /dev/null "$(share_url /healthz)" 2>/dev/null; do
    ((SECONDS < deadline)) || fail "nginx did not serve HTTPS"
    sleep 1
  done
}

guide_check_urls() { # <capture-name>
  local name=$1
  if jq -se --arg api "$(share_url /api/)" --arg join "$(share_url /join#)" '
      (map(select(has("apiBaseUrl")))[0].apiBaseUrl == $api)
      and (map(select(has("link")))[0].link | startswith($join))
      and (map(select(has("state")))[0] | .state == "available" and .artworkEnabled and .profilePicturesEnabled)' \
    "$OUT_DIR/$name.out" >/dev/null 2>&1; then
    pass "the API base URL and the invitation link use the public HTTPS address, and object storage is available with artwork on"
  else
    fail "public URLs or storage state: $(head -c 800 "$OUT_DIR/$name.out")"
  fi
  if grep -q '#…' "$OUT_DIR/$name.out" && ! grep -qE 'join#[A-Za-z0-9_-]{8,}' "$OUT_DIR/$name.out"; then
    pass "the printed invitation link omits its secret token"
  else
    fail "the verification output shows the invitation token"
  fi
}
