# shellcheck shell=bash disable=SC2034,SC2153
# Existing reverse proxy mode with a throwaway nginx in front (acceptance case M6-01, existing proxy). The share uses a
# setup code from the deployment configuration and file inputs through `docker compose run`. Sourced by run.sh.

scenario_proxy() {
  step "Existing reverse proxy: prepare a disposable share without Caddy"
  PROJECT="metashare-ops-proxy-$RUN_ID"
  new_share proxy
  local subnet_octet=$((RANDOM % 200 + 20))
  local proxy_ip="10.219.$subnet_octet.20"
  local env="$CURRENT_SHARE/.env"
  set_env "$env" COMPOSE_FILE "compose.yaml:compose.proxy.yaml"
  set_env "$env" COMPOSE_PROJECT_NAME "$PROJECT"
  set_env "$env" METASHARE_IMAGE "$IMAGE"
  set_env "$env" METASHARE_PUBLIC_URL "https://$SHARE_HOST:$PROXY_HTTPS_PORT/"
  set_env "$env" APP_BIND_ADDRESS 127.0.0.1
  set_env "$env" APP_PORT "$APP_PORT"
  set_env "$env" METASHARE_EDGE_SUBNET "10.219.$subnet_octet.0/24"
  set_env "$env" METASHARE_TRUSTED_PROXIES "$proxy_ip"
  local configured_code="$WORK/proxy-setup-code"
  write_secret "$configured_code" "OPS-$(random_secret 10)"
  cp "$configured_code" "$CURRENT_SHARE/secrets/setup_code"
  chmod 0644 "$CURRENT_SHARE/secrets/setup_code"
  SHARE_PORT=$PROXY_HTTPS_PORT
  SHARE_CA="$WORK/proxy-tls/ca.crt"

  capture services dc config --services
  expect_eq "$(sort "$OUT_DIR/services.out" | tr '\n' ' ')" "app postgres " "services are app and postgres, without Caddy"
  capture config-missing-proxies env METASHARE_TRUSTED_PROXIES= sh -c 'cd "$1" && docker compose config --quiet' _ "$CURRENT_SHARE"
  if [[ $RC -ne 0 ]] && grep -q METASHARE_TRUSTED_PROXIES "$OUT_DIR/config-missing-proxies.err"; then
    pass "without METASHARE_TRUSTED_PROXIES Compose stops with an actionable message"
  else
    fail "missing METASHARE_TRUSTED_PROXIES was accepted (exit $RC)"
  fi

  step "Start and wait for setup"
  capture up dc up -d
  expect_rc 0 "docker compose up -d"
  wait_for_cli_status 6 180 "status reports awaiting setup"
  capture setup-code-configured cli setup code
  expect_rc 5 "setup code refuses to show a code from the deployment configuration"
  assert_no_secret "$configured_code" "the refusal does not contain the configured code" \
    "$OUT_DIR/setup-code-configured.out" "$OUT_DIR/setup-code-configured.err"

  step "Throwaway nginx as the operator's existing proxy"
  make_test_tls "$WORK/proxy-tls"
  local proxy_name="$PROJECT-nginx"
  CONTAINERS_TO_REMOVE+=("$proxy_name")
  capture nginx docker run -d --name "$proxy_name" --label "org.pacanido.metashare.ops-run=$RUN_ID" \
    --network "${PROJECT}_edge" --ip "$proxy_ip" -p "127.0.0.1:$PROXY_HTTPS_PORT:443" \
    -v "$OPS_ROOT/proxy/nginx.conf:/etc/nginx/nginx.conf:ro" \
    -v "$WORK/proxy-tls/server.crt:/etc/nginx/tls/server.crt:ro" \
    -v "$WORK/proxy-tls/server.key:/etc/nginx/tls/server.key:ro" \
    "$NGINX_IMAGE"
  expect_rc 0 "nginx starts on the edge network at $proxy_ip"
  local deadline=$((SECONDS + 30))
  until share_https -o /dev/null "$(share_url /api/web/bootstrap)" 2>/dev/null; do
    ((SECONDS < deadline)) || fail "nginx did not serve HTTPS"
    sleep 1
  done
  pass "HTTPS through nginx works with the throwaway root certificate"

  step "Unattended setup through docker compose run with file inputs"
  local input_dir="$WORK/proxy-input"
  install -d -m 0700 "$input_dir"
  cp "$configured_code" "$input_dir/code" && chmod 0644 "$input_dir/code"
  write_secret "$input_dir/password" "$(random_secret 16)"
  capture init dc run --rm --no-deps -T \
    -v "$input_dir/code:/run/setup/code:ro" -v "$input_dir/password:/run/setup/password:ro" \
    app setup init --setup-code-file /run/setup/code --share-name "Ops Share" \
    --admin-username proxyadmin --admin-password-file /run/setup/password --json
  expect_rc 0 "metashare setup init with --setup-code-file and --admin-password-file completes setup"
  expect_json init ".signInUrl == \"$(share_url /)\"" "setup init reports the public HTTPS address"
  capture status-ready cli status --json
  expect_rc 0 "status reports ready"

  verify_share_over_https proxyadmin "$input_dir/password" proxy

  step "Exposure in existing proxy mode"
  check_published_ports proxy
  check_postgres_private

  step "Forwarded headers: trusted only from the configured proxy"
  # (1) Directly at the application's private port the sender is not a trusted proxy: forged headers are ignored.
  capture direct-throttle sh -c '
    i=1
    while [ $i -le 31 ]; do
      curl -sS --max-time 10 -o /dev/null -w "%{http_code}\n" -H "Host: $0" -H "Content-Type: application/json" \
        -H "X-Forwarded-For: 203.0.113.$i" -H "X-Forwarded-Proto: https" \
        -d "{\"username\":\"ops-direct-$i\",\"password\":\"wrong password 12345\"}" "http://127.0.0.1:$1/api/web/session"
      i=$((i + 1))
    done' "$SHARE_HOST" "$APP_PORT"
  local expected
  expected="$(printf '401 %.0s' $(seq 1 30))429 "
  expect_eq "$(tr '\n' ' ' <"$OUT_DIR/direct-throttle.out")" "$expected" \
    "an untrusted sender's forged X-Forwarded-For values are ignored: the 31st failed sign-in is throttled"

  dc restart app >/dev/null 2>&1
  wait_for_cli_status 0 120 "the application is ready again with fresh throttle counters"

  # (2) Through the trusted proxy, forged values are still useless because the proxy appends the real address.
  throttle_from_container "$proxy_ip" "$SHARE_HOST" "nginx"
  # (3) A different client behind the same proxy keeps its own allowance.
  capture host-after-throttle share_https -o /dev/null -w '%{http_code}' -H 'Content-Type: application/json' \
    -d '{"username":"ops-host-probe","password":"wrong password 12345"}' "$(share_url /api/web/session)"
  expect_eq "$(out host-after-throttle)" "401" \
    "another client behind nginx is not throttled: the app uses the address the trusted proxy forwards"

  check_backup_and_restore proxyadmin "$input_dir/password"

  step "Remove the existing proxy share"
  docker rm -f "$proxy_name" >/dev/null 2>&1
  capture down-final dc down --volumes --remove-orphans
  expect_rc 0 "docker compose down --volumes removes the disposable share"
}

# A throwaway certificate authority and a server certificate for metashare.test, valid for two days. Each request has
# its own configuration file because LibreSSL ignores -subj when the configuration sets prompt = no. The serial file is
# named explicitly: LibreSSL derives its default name by cutting the CA path at the first dot, which put it next to the
# work directory (metashare-ops.srl in $TMPDIR) where the cleanup never removed it.
make_test_tls() { # <dir>
  local dir=$1
  install -d -m 0700 "$dir"
  printf '%s\n' '[req]' 'distinguished_name = dn' 'prompt = no' '[dn]' 'CN = Metashare ops suite throwaway CA' \
    '[v3_ca]' 'basicConstraints = critical, CA:TRUE' 'keyUsage = critical, keyCertSign, cRLSign' \
    'subjectKeyIdentifier = hash' >"$dir/ca.cnf"
  printf '%s\n' '[req]' 'distinguished_name = dn' 'prompt = no' '[dn]' 'CN = metashare.test' \
    '[v3_server]' 'basicConstraints = CA:FALSE' 'keyUsage = critical, digitalSignature, keyEncipherment' \
    'extendedKeyUsage = serverAuth' 'subjectAltName = DNS:metashare.test' >"$dir/server.cnf"
  LAST_CAPTURE=tls
  {
    openssl req -x509 -new -nodes -newkey rsa:2048 -days 2 -config "$dir/ca.cnf" -extensions v3_ca \
      -keyout "$dir/ca.key" -out "$dir/ca.crt" &&
      openssl req -new -nodes -newkey rsa:2048 -config "$dir/server.cnf" \
        -keyout "$dir/server.key" -out "$dir/server.csr" &&
      openssl x509 -req -in "$dir/server.csr" -CA "$dir/ca.crt" -CAkey "$dir/ca.key" -CAserial "$dir/ca.srl" -CAcreateserial -days 2 \
        -extfile "$dir/server.cnf" -extensions v3_server -out "$dir/server.crt"
  } >"$OUT_DIR/tls.out" 2>&1 || fail "creating the throwaway certificates failed"
  chmod 0644 "$dir/ca.crt" "$dir/server.crt" "$dir/server.key"
}
