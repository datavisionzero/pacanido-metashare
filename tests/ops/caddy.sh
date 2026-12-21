# shellcheck shell=bash disable=SC2034,SC2153
# Bundled Caddy mode with Caddy's local certificate authority (acceptance cases M1-01 restart and replay, M1-07
# invalid codes, M6-01 install and rerun, M6-02 status, exit codes, and secrets). Sourced by run.sh.

scenario_caddy() {
  step "Bundled Caddy: prepare a disposable share from deploy/ and example.env"
  PROJECT="metashare-ops-caddy-$RUN_ID"
  new_share caddy
  local subnet_octet=$((RANDOM % 200 + 20))
  local env="$CURRENT_SHARE/.env"
  set_env "$env" COMPOSE_FILE "compose.yaml:compose.caddy.yaml"
  set_env "$env" COMPOSE_PROJECT_NAME "$PROJECT"
  set_env "$env" METASHARE_IMAGE "$IMAGE"
  set_env "$env" METASHARE_PUBLIC_URL "https://$SHARE_HOST:$CADDY_HTTPS_PORT/"
  set_env "$env" METASHARE_DOMAIN "$SHARE_HOST"
  set_env "$env" CADDY_TLS internal
  set_env "$env" CADDY_BIND_ADDRESS 127.0.0.1
  set_env "$env" CADDY_HTTP_PORT "$CADDY_HTTP_PORT"
  set_env "$env" CADDY_HTTPS_PORT "$CADDY_HTTPS_PORT"
  set_env "$env" METASHARE_EDGE_SUBNET "10.218.$subnet_octet.0/24"
  set_env "$env" METASHARE_CADDY_ADDRESS "10.218.$subnet_octet.10"
  SHARE_PORT=$CADDY_HTTPS_PORT
  SHARE_CA="$WORK/caddy-root.crt"

  capture config dc config --quiet
  expect_rc 0 "docker compose config accepts the bundled Caddy configuration"
  capture services dc config --services
  expect_eq "$(sort "$OUT_DIR/services.out" | tr '\n' ' ')" "app caddy postgres " "services are app, postgres, and caddy"

  step "Start: observe 'starting' before readiness"
  # The application starts first and waits for PostgreSQL, which makes the starting state observable reliably.
  capture up-app dc up -d --no-deps app
  expect_rc 0 "the application container starts"
  capture status-starting cli status --json
  expect_rc 4 "status reports a share that is still starting"
  expect_json status-starting '.state == "starting"' "status --json says state=starting"
  capture setup-code-starting cli setup code
  expect_rc 4 "setup code while the database is unavailable exits 4 (M6-02)"
  expect_eq "$(wc -c <"$OUT_DIR/setup-code-starting.out" | tr -d ' ')" "0" "and prints nothing on standard output"
  local starting_input="$WORK/caddy-starting-input.json"
  jq -n --arg c "STARTING-$(random_secret 8)" --arg p "$(random_secret 16)" \
    '{setupCode: $c, shareName: "Ops Share", administrator: {username: "opsadmin", password: $p}}' >"$starting_input"
  capture_in init-starting "$starting_input" cli setup init --input - --json
  expect_rc 4 "setup init while the database is unavailable exits 4 and changes nothing (M6-02)"
  expect_json init-starting '.error.code == "database_unavailable"' "the JSON error names database_unavailable"

  capture up dc up -d
  expect_rc 0 "docker compose up -d starts PostgreSQL and Caddy"
  wait_for_cli_status 6 180 "status reports awaiting setup once migrations are applied"
  capture status-pending cli status --json
  expect_json status-pending ".state == \"awaiting_setup\" and .setup == \"pending\" and .version == \"$IMAGE_VERSION\"" \
    "status --json says awaiting_setup with the installed version"

  step "Setup code: explicit retrieval only"
  local code_file="$WORK/caddy-setup-code"
  LAST_CAPTURE=setup-code
  set +e
  cli setup code >"$code_file" 2>"$OUT_DIR/setup-code.err"
  RC=$?
  set -e
  expect_rc 0 "metashare setup code prints the generated code"
  if [[ "$(wc -l <"$code_file" | tr -d ' ')" == "1" && $(wc -c <"$code_file") -ge 12 ]]; then pass "the output is exactly one line with the code"; else fail "unexpected setup code output shape"; fi

  capture setup-code-json cli setup code --json
  expect_rc 2 "setup code --json without --output-file refuses to print the code"
  capture setup-code-file cli setup code --json --output-file /tmp/setup-code
  expect_rc 0 "setup code --output-file writes the code to an owner-only file"
  capture setup-code-file-mode dc exec -T app stat -c '%a' /tmp/setup-code
  expect_eq "$(out setup-code-file-mode)" "600" "the code file is readable by its owner only"
  dc exec -T app cat /tmp/setup-code >"$WORK/caddy-setup-code-2"
  if cmp -s "$code_file" "$WORK/caddy-setup-code-2"; then pass "the file holds the same code"; else fail "the code file differs"; fi
  dc exec -T app rm -f /tmp/setup-code

  capture out-status cli status
  capture out-version cli version
  capture out-help cli --help
  capture logs-pending dc logs --no-color app
  assert_no_secret "$code_file" "no other command output, JSON output, or application log contains the setup code" \
    "$OUT_DIR/setup-code-json.out" "$OUT_DIR/setup-code-json.err" "$OUT_DIR/setup-code-file.out" \
    "$OUT_DIR/status-pending.out" "$OUT_DIR/out-status.out" "$OUT_DIR/out-version.out" "$OUT_DIR/out-help.out" \
    "$OUT_DIR/logs-pending.out"

  capture inspect-env docker inspect -f '{{json .Config.Env}}' "$(dc ps -q app)"
  assert_no_secret "$CURRENT_SHARE/secrets/db_password" "the container environment holds secret file paths, not the database password" \
    "$OUT_DIR/inspect-env.out"

  step "HTTPS through Caddy with the locally trusted root certificate"
  local deadline=$((SECONDS + 60))
  until dc cp caddy:/data/caddy/pki/authorities/local/root.crt "$SHARE_CA" >/dev/null 2>&1; do
    ((SECONDS < deadline)) || fail "Caddy did not create its local certificate authority"
    sleep 1
  done
  chmod 0644 "$SHARE_CA"
  deadline=$((SECONDS + 60))
  until share_https -o /dev/null "$(share_url /api/web/bootstrap)" 2>/dev/null; do
    ((SECONDS < deadline)) || fail "HTTPS did not become available on port $SHARE_PORT"
    sleep 1
  done
  capture tls-untrusted curl -sS --max-time 10 --resolve "$SHARE_HOST:$SHARE_PORT:127.0.0.1" "$(share_url /)"
  if [[ $RC -ne 0 ]]; then pass "without the root certificate curl rejects the connection (verification is real)"; else fail "curl accepted an untrusted certificate"; fi
  capture bootstrap-pending share_https "$(share_url /api/web/bootstrap)"
  expect_json bootstrap-pending '.setup == "pending"' "bootstrap over HTTPS reports setup pending"

  step "Published API documentation over HTTPS without sign-in (decision record 0024)"
  local doc type
  for doc in integration-guide.md metadata-source.md contribution-v1.md contribution-v1.openapi.json examples/source/05-hash-index.json examples/contribution/01-m4-08-workflow.json examples/contribution/11-match-observations.json examples/contribution/12-profile-export.json; do
    [[ -f "$REPO_ROOT/docs/api/$doc" ]] || fail "docs/api/$doc is missing from the checkout"
    case "$doc" in
      *.md) type="text/plain; charset=utf-8" ;;
      *) type="application/json" ;;
    esac
    capture api-doc share_https -o "$OUT_DIR/api-doc.body" -w '%{http_code} %{content_type}' "$(share_url "/api-docs/$doc")"
    if [[ $RC -eq 0 && "$(out api-doc)" == "200 $type"* ]] && cmp -s "$OUT_DIR/api-doc.body" "$REPO_ROOT/docs/api/$doc"; then
      pass "/api-docs/$doc is served unchanged as $type before sign-in"
    else
      fail "/api-docs/$doc answered '$(out api-doc)' or differs from docs/api/$doc"
    fi
  done
  capture api-doc-contract share_https "$(share_url /api-docs/contribution-v1.openapi.json)"
  expect_json api-doc-contract '.openapi == "3.1.0" and .info.version == "1.0.0-draft.4"' \
    "the served Contribution API contract is OpenAPI 3.1 at 1.0.0-draft.4"

  step "Invalid setup code before setup (M1-07)"
  local admin_password="$WORK/caddy-admin-password"
  write_secret "$admin_password" "$(random_secret 16)"
  local wrong_input="$WORK/caddy-wrong-input.json"
  jq -n --rawfile p "$admin_password" \
    '{setupCode: "WRONG-CODE-0000", shareName: "Ops Share", administrator: {username: "opsadmin", password: ($p | rtrimstr("\n"))}}' \
    >"$wrong_input"
  capture_in init-wrong "$wrong_input" cli setup init --input - --json
  expect_rc 5 "setup init with a wrong code is rejected"
  expect_json init-wrong '.error.code == "invalid_setup_code"' "the JSON error names invalid_setup_code"
  capture status-still-pending cli status --json
  expect_rc 6 "the share is still awaiting setup"
  local weak_input="$WORK/caddy-weak-input.json"
  jq -n --rawfile c "$code_file" \
    '{setupCode: ($c | rtrimstr("\n")), shareName: "Ops Share", administrator: {username: "opsadmin", password: "short"}}' >"$weak_input"
  capture_in init-weak "$weak_input" cli setup init --input - --json
  expect_rc 2 "setup init with a password that breaks the rules is invalid input (M6-02)"
  expect_json init-weak '.error.fields | length > 0' "the JSON error lists the fields that need attention"
  capture status-after-weak cli status --json
  expect_rc 6 "the share is still awaiting setup after the invalid input"

  step "Unattended setup through docker compose exec with secrets on standard input"
  local input="$WORK/caddy-setup-input.json"
  jq -n --rawfile c "$code_file" --rawfile p "$admin_password" \
    '{setupCode: ($c | rtrimstr("\n")), shareName: "Ops Share", administrator: {username: "opsadmin", password: ($p | rtrimstr("\n"))}}' \
    >"$input"
  capture_in init "$input" cli setup init --input - --json
  expect_rc 0 "metashare setup init --input - completes setup"
  expect_json init ".result == \"configured\" and .administrator == \"opsadmin\" and .signInUrl == \"$(share_url /)\"" \
    "setup init reports the configured share and the public HTTPS sign-in address"
  capture status-ready cli status --json
  expect_rc 0 "status reports ready"
  expect_json status-ready '.state == "ready" and .setup == "complete"' "status --json says ready, setup complete"
  capture setup-code-after cli setup code
  expect_rc 3 "setup code is refused once setup is complete"
  assert_no_secret "$code_file" "the refusal does not print the old code" "$OUT_DIR/setup-code-after.out" "$OUT_DIR/setup-code-after.err"
  capture logs-ready dc logs --no-color
  assert_no_secret "$code_file" "no container log contains the setup code" "$OUT_DIR/logs-ready.out"
  assert_no_secret "$admin_password" "no container log or command output contains the Administrator password" \
    "$OUT_DIR/logs-ready.out" "$OUT_DIR/init.out" "$OUT_DIR/init.err" "$OUT_DIR/init-wrong.out"

  verify_share_over_https opsadmin "$admin_password" caddy

  step "Restart and replace the containers, then replay setup (M1-01, M6-01 rerun)"
  local before="$WORK/caddy-state-before"
  database_state >"$before"
  # A configured code that appears after completion must not reopen setup either.
  local configured_code="$WORK/caddy-configured-code"
  write_secret "$configured_code" "OPS-$(random_secret 8)"
  cp "$configured_code" "$CURRENT_SHARE/secrets/setup_code"
  chmod 0644 "$CURRENT_SHARE/secrets/setup_code"
  capture restart dc restart
  expect_rc 0 "docker compose restart"
  wait_for_cli_status 0 120 "after a restart status reports ready, never awaiting setup" 6
  capture down dc down
  expect_rc 0 "docker compose down (volumes kept)"
  capture up-again dc up -d
  expect_rc 0 "docker compose up -d with new containers on the same volume"
  wait_for_cli_status 0 180 "after replacing the containers status reports ready, never awaiting setup" 6

  capture_in replay-same "$input" cli setup init --input - --json
  expect_rc 3 "replaying setup with the original code changes nothing"
  expect_json replay-same '.error.code == "setup_complete"' "the JSON error names setup_complete"

  # File inputs through `docker compose run`, mounted read-only, as the guide documents.
  local replay_dir="$WORK/caddy-replay"
  install -d -m 0700 "$replay_dir"
  cp "$configured_code" "$replay_dir/code" && chmod 0644 "$replay_dir/code"
  write_secret "$replay_dir/password" "$(random_secret 16)"
  capture replay-configured dc run --rm --no-deps -T \
    -v "$replay_dir/code:/run/setup/code:ro" -v "$replay_dir/password:/run/setup/password:ro" \
    app setup init --setup-code-file /run/setup/code --share-name "Replaced Name" \
    --admin-username intruder --admin-password-file /run/setup/password --json
  expect_rc 3 "replaying with the code now present in the configuration changes nothing"

  write_secret "$replay_dir/code" "WRONG-CODE-1111"
  capture replay-wrong dc run --rm --no-deps -T \
    -v "$replay_dir/code:/run/setup/code:ro" -v "$replay_dir/password:/run/setup/password:ro" \
    app setup init --setup-code-file /run/setup/code --share-name "Replaced Name" \
    --admin-username intruder --admin-password-file /run/setup/password --json
  expect_rc 3 "replaying with a wrong code changes nothing"

  local after="$WORK/caddy-state-after"
  database_state >"$after"
  if cmp -s "$before" "$after"; then
    pass "accounts, password hashes, and settings are identical before and after the reruns"
  else
    fail "the database state changed: $(diff "$before" "$after" | grep -c '^[<>]') differing lines"
  fi
  expect_eq "$(grep -c '^member|' "$after")" "1" "exactly one account exists: the first Administrator"
  verify_signin opsadmin "$admin_password" "the Administrator still signs in with the original password"

  step "Network exposure and logs"
  check_published_ports caddy
  check_postgres_private
  local probe
  probe="ops-access-log-probe-$(random_secret 6)"
  share_https -o /dev/null "$(share_url "/$probe")"
  capture caddy-logs dc logs --no-color caddy
  if grep -q "$probe" "$OUT_DIR/caddy-logs.out" || grep -q 'http.log.access' "$OUT_DIR/caddy-logs.out"; then
    fail "Caddy wrote an access log line"
  else
    pass "Caddy writes no access log by default"
  fi
  capture http-redirect curl -sS --max-time 10 -o /dev/null -w '%{http_code} %{redirect_url}' \
    --resolve "$SHARE_HOST:$CADDY_HTTP_PORT:127.0.0.1" "http://$SHARE_HOST:$CADDY_HTTP_PORT/"
  if [[ "$(out http-redirect)" == 30[18]\ https://* ]]; then pass "plain HTTP redirects to HTTPS"; else fail "HTTP response: $(out http-redirect)"; fi

  step "Client addresses behind Caddy: forged X-Forwarded-For cannot bypass sign-in throttling"
  # Fresh counters: the in-memory throttle starts empty after a restart.
  dc restart app >/dev/null 2>&1
  wait_for_cli_status 0 120 "the application is ready again"
  local caddy_ip
  caddy_ip=$(container_ip caddy edge)
  throttle_from_container "$caddy_ip" "$SHARE_HOST" "Caddy"
  capture host-after-throttle share_https -o /dev/null -w '%{http_code}' -H 'Content-Type: application/json' \
    -d '{"username":"ops-host-probe","password":"wrong password 12345"}' "$(share_url /api/web/session)"
  expect_eq "$(out host-after-throttle)" "401" \
    "another client behind Caddy is not throttled: the app uses the address Caddy forwards, not Caddy's own"

  step "Remove the bundled Caddy share"
  capture down-final dc down --volumes --remove-orphans
  expect_rc 0 "docker compose down --volumes removes the disposable share"
}

# Checks over HTTPS that the share is configured and uses its public address. Signs in as the Administrator.
verify_share_over_https() { # <username> <password-file> <label>
  local username=$1 password_file=$2 label=$3
  capture "bootstrap-$label" share_https "$(share_url /api/web/bootstrap)"
  expect_json "bootstrap-$label" '.setup == "complete" and .share.name == "Ops Share" and .share.registration == "invitation"' \
    "bootstrap over HTTPS reports setup complete with the share name and invitation-only registration"
  local jar="$WORK/$label-cookies" body="$WORK/$label-signin.json"
  signin_body "$username" "$password_file" "$body"
  capture "signin-$label" share_https -c "$jar" -H 'Content-Type: application/json' --data-binary "@$body" \
    "$(share_url /api/web/session)"
  expect_json "signin-$label" ".member.username == \"$username\" and .member.role == \"administrator\"" \
    "the Administrator signs in over HTTPS"
  if grep -q '__Host-metashare_session' "$jar" && awk '$0 ~ /__Host-metashare_session/ { exit ($4 == "TRUE") ? 0 : 1 }' "$jar"; then
    pass "the session cookie is a Secure __Host- cookie"
  else
    fail "the session cookie is not a Secure __Host- cookie"
  fi
  local csrf="$WORK/$label-csrf.header" key="$WORK/$label-own-key"
  jq -er '"X-Metashare-CSRF: " + .csrfToken' "$OUT_DIR/signin-$label.out" >"$csrf"

  # Both minimal installations run the one-key workflow before any invitation or setting change.
  step "Own share ($label): one Administrator and one key after unattended setup (MF1-08)"
  LAST_CAPTURE=""
  share_https -f -b "$jar" -H "@$csrf" -H 'Content-Type: application/json' \
    -d '{"name":"Own share","permissions":["read","contribute","manage_submissions","confirm"]}' \
    "$(share_url /api/web/account/api-keys)" | jq -er '.secret | select(type == "string" and length > 0)' >"$key" \
    || fail "the Administrator could not create the member key"
  expect_eq "$(share_sql "SELECT count(*) FROM api_keys")" "1" "the share has exactly one member key"
  own_call "$label-contribution" "$key" GET contributions/v1/capabilities
  expect_http 200 "the member key reads Contribution API discovery"
  expect_json "$label-contribution" '.member.role == "administrator" and .review.directPublication and
    (.rights.effectivePermissions | sort) == ["confirm", "contribute", "manage_submissions", "read"]' \
    "the Administrator has all four permissions and direct publication is on"
  own_call "$label-source" "$key" GET v1/capabilities
  expect_http 200 "the same key reads Metadata Source discovery"
  expect_json "$label-source" '.syncCollections == ["hashIndex"] and
    (.capabilities | contains(["hashLookup", "batchLookup", "sync", "videoFetch"]))' \
    "discovery offers both lookup modes, hash index sync and video fetch"
  verify_own_publication "$label-own" "$key" "$key" confirm
  expect_eq "$(share_sql "SELECT count(*) FROM invitations")" "0" "the one-member share needed no invitation"

  step "Public URLs ($label)"
  capture "invite-$label" share_https -b "$jar" -H "@$csrf" -H 'Content-Type: application/json' \
    -d '{"role":"reader"}' "$(share_url /api/web/admin/invitations)"
  expect_json "invite-$label" ".link | startswith(\"$(share_url /join#)\")" "the invitation link uses the public HTTPS address"
  capture "keys-$label" share_https -b "$jar" "$(share_url /api/web/account/api-keys)"
  expect_json "keys-$label" ".apiBaseUrl == \"$(share_url /api/)\"" "the API base URL uses the public HTTPS address"
  capture "webapp-$label" share_https -o /dev/null -w '%{http_code} %{content_type}' "$(share_url /catalog)"
  if [[ "$(out "webapp-$label")" == "200 text/html"* ]]; then pass "the web app is served over HTTPS"; else fail "web app: $(out "webapp-$label")"; fi
}

verify_signin() { # <username> <password-file> <description>
  local body="$WORK/verify-signin.json"
  signin_body "$1" "$2" "$body"
  capture verify-signin share_https -o /dev/null -w '%{http_code}' -H 'Content-Type: application/json' \
    --data-binary "@$body" "$(share_url /api/web/session)"
  expect_eq "$(out verify-signin)" "200" "$3"
}

# Accounts with their password hashes, the setup state, and all settings, one line each, for before/after comparison.
database_state() {
  dc exec -T postgres psql -U metashare -d metashare -tA -F '|' -c \
    "SELECT 'member', id, username, role, password_hash, status FROM members ORDER BY id" -c \
    "SELECT 'setting', key, value FROM share_settings ORDER BY key" -c \
    "SELECT 'setup', completed_at, completed_by, code_hash IS NULL FROM setup_state"
}

# Only the proxy publishes ports in Caddy mode; only the application (on a private address) in proxy mode.
check_published_ports() { # <mode>
  local service bindings
  for service in $(dc config --services); do
    bindings=$(docker inspect -f '{{range $port, $b := .NetworkSettings.Ports}}{{range $b}}{{$port}}@{{.HostIp}}:{{.HostPort}} {{end}}{{end}}' "$(dc ps -q "$service")")
    case "$1:$service" in
      caddy:caddy)
        if [[ "$bindings" == *"443/tcp@127.0.0.1:$SHARE_PORT"* ]]; then pass "Caddy publishes the HTTPS port"; else fail "Caddy ports: $bindings"; fi ;;
      proxy:app)
        if [[ "$bindings" == "8080/tcp@127.0.0.1:${SHARE_APP_PORT:-$APP_PORT} " ]]; then
          pass "the application is published only on the private address 127.0.0.1:${SHARE_APP_PORT:-$APP_PORT}"
        else
          fail "application ports: $bindings"
        fi ;;
      *)
        if [[ -z "$bindings" ]]; then pass "$service publishes no port"; else fail "$service publishes $bindings"; fi ;;
    esac
  done
}

check_postgres_private() {
  local networks
  networks=$(docker inspect -f '{{range $name, $n := .NetworkSettings.Networks}}{{$name}} {{end}}' "$(dc ps -q postgres)")
  expect_eq "$networks" "${PROJECT}_backend " "PostgreSQL is attached only to the backend network"
  expect_eq "$(docker network inspect -f '{{.Internal}}' "${PROJECT}_backend")" "true" "the backend network is internal (no outside access)"
  # Parallel queries need more than Docker's default 64 MB of /dev/shm (decision record 0036).
  expect_eq "$(docker inspect -f '{{.HostConfig.ShmSize}}' "$(dc ps -q postgres)")" "268435456" "PostgreSQL has 256 MB of shared memory"
  capture pg-shm dc exec -T postgres df -k /dev/shm
  if [[ "$(out pg-shm)" == *262144* ]]; then pass "/dev/shm in the PostgreSQL container is 256 MB"; else fail "/dev/shm: $(out pg-shm | tail -1)"; fi
  local proxy_service=caddy
  [[ "$(dc config --services)" == *caddy* ]] || proxy_service=""
  if [[ -n "$proxy_service" ]]; then
    capture pg-from-edge dc exec -T caddy sh -c 'nc -z -w 3 postgres 5432'
    if [[ $RC -ne 0 ]]; then pass "the proxy cannot reach PostgreSQL by name"; else fail "Caddy reached postgres:5432"; fi
  fi
  local os
  os=$(docker info --format '{{.OperatingSystem}}')
  if [[ "$os" == *OrbStack* || "$os" == *"Docker Desktop"* ]]; then
    note "direct routing check skipped: $os routes every container address from the host by design"
  else
    local pg_ip
    pg_ip=$(container_ip postgres backend)
    capture pg-from-outside docker run --rm --label "org.pacanido.metashare.ops-run=$RUN_ID" --network bridge \
      --entrypoint sh "$IMAGE" -c "nc -z -w 3 $pg_ip 5432"
    if [[ $RC -ne 0 ]]; then pass "a container outside the backend network cannot connect to PostgreSQL"; else fail "PostgreSQL reachable from the default bridge network"; fi
  fi
}

# Sends 31 failed sign-ins from a throwaway client container through a proxy, each with a different forged
# X-Forwarded-For value. If the forged header were honored, every attempt would count for a different address and
# none would be throttled. The per-address limit is 30 failed attempts in 15 minutes, so the 31st must be refused.
throttle_from_container() { # <proxy-ip> <host> <label>; the proxy listens on 443
  local proxy_ip=$1 host=$2 label=$3
  capture "throttle-$label" docker run --rm --label "org.pacanido.metashare.ops-run=$RUN_ID" \
    --network "${PROJECT}_edge" -v "$SHARE_CA:/tmp/ca.crt:ro" --entrypoint sh "$CURL_IMAGE" -c '
      i=1
      while [ $i -le 31 ]; do
        curl -sS --max-time 10 -o /dev/null -w "%{http_code}\n" --cacert /tmp/ca.crt --resolve "$0:443:$1" \
          -H "Content-Type: application/json" -H "X-Forwarded-For: 198.51.100.$i" \
          -d "{\"username\":\"ops-nobody-$i\",\"password\":\"wrong password 12345\"}" "https://$0/api/web/session"
        i=$((i + 1))
      done' "$host" "$proxy_ip"
  local codes
  codes=$(tr '\n' ' ' <"$OUT_DIR/throttle-$label.out")
  local expected
  expected="$(printf '401 %.0s' $(seq 1 30))429 "
  if [[ "$codes" == "$expected" ]]; then
    pass "through $label, 30 failed sign-ins with forged X-Forwarded-For values count for one client; the 31st is throttled (429)"
  else
    fail "throttling through $label: $codes"
  fi
}
