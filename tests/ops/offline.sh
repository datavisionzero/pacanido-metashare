# shellcheck shell=bash disable=SC2034,SC2153
# Password blocklist without network (M6-03). Sourced by run.sh as part of the cli scenario.
#
# PostgreSQL runs with --network none and the application joins its network namespace, so both containers have only a
# loopback interface: no DNS, no route, no outbound connection is possible. Setup with a listed common password must
# still be refused with common_password, and a strong password must still complete setup. A blocklist that needed an
# outside service would fail or hang here instead.

scenario_offline() {
  step "Password blocklist in containers without any network (M6-03)"
  local dir="$WORK/offline"
  install -d -m 0755 "$dir"
  write_secret "$dir/db_password" "$(random_secret 24)"
  : >"$dir/setup_code"
  chmod 0644 "$dir/db_password" "$dir/setup_code"

  local postgres="metashare-ops-offline-db-$RUN_ID" app="metashare-ops-offline-app-$RUN_ID"
  CONTAINERS_TO_REMOVE+=("$app" "$postgres")
  capture offline-db docker run -d --name "$postgres" --label "org.pacanido.metashare.ops-run=$RUN_ID" \
    --network none -e POSTGRES_USER=metashare -e POSTGRES_DB=metashare \
    -e POSTGRES_PASSWORD_FILE=/run/secrets/db_password -v "$dir/db_password:/run/secrets/db_password:ro" \
    postgres:18-alpine
  expect_rc 0 "PostgreSQL starts with --network none"
  local deadline=$((SECONDS + 90))
  until docker exec "$postgres" pg_isready -q -h 127.0.0.1 -U metashare -d metashare >/dev/null 2>&1; do
    ((SECONDS < deadline)) || fail "PostgreSQL without network did not become ready in 90 s"
    sleep 2
  done

  capture offline-app docker run -d --name "$app" --label "org.pacanido.metashare.ops-run=$RUN_ID" \
    --network "container:$postgres" --read-only --tmpfs /tmp --cap-drop ALL --security-opt no-new-privileges:true \
    -e METASHARE_PUBLIC_URL=https://metashare.test/ -e METASHARE_DATABASE_HOST=127.0.0.1 \
    -e METASHARE_DATABASE_PASSWORD_FILE=/run/secrets/db_password -e METASHARE_SETUP_CODE_FILE=/run/secrets/setup_code \
    -v "$dir/db_password:/run/secrets/db_password:ro" -v "$dir/setup_code:/run/secrets/setup_code:ro" "$IMAGE"
  expect_rc 0 "the application starts in the network namespace of PostgreSQL"

  capture offline-interfaces docker exec "$app" cat /proc/net/dev
  local interfaces
  interfaces=$(awk -F: 'NR > 2 { gsub(/ /, "", $1); print $1 }' "$OUT_DIR/offline-interfaces.out" | sort | tr '\n' ' ')
  expect_eq "$interfaces" "lo " "the application container has only the loopback interface"
  capture offline-route docker exec "$app" sh -c 'awk "NR > 1 && \$2 == \"00000000\"" /proc/net/route'
  expect_eq "$(out offline-route)" "" "the application container has no default route"
  capture offline-probe docker exec "$app" wget -q -T 5 -O /dev/null http://1.1.1.1/
  if [[ $RC -ne 0 ]]; then pass "an outbound request from the application container fails"; else fail "an outbound request succeeded"; fi

  deadline=$((SECONDS + 120))
  while :; do
    capture offline-status docker exec "$app" metashare status --json
    [[ $RC -eq 6 ]] && break
    ((SECONDS < deadline)) || fail "the share without network did not reach awaiting setup (status exit $RC)"
    sleep 2
  done
  pass "the share without network is awaiting setup"

  local code_file="$dir/code"
  LAST_CAPTURE=offline-code
  set +e
  docker exec "$app" metashare setup code >"$code_file" 2>"$OUT_DIR/offline-code.err"
  RC=$?
  set -e
  expect_rc 0 "metashare setup code without network"

  # password1234 is on the bundled list. It is not a secret: the check must refuse it.
  local common_input="$dir/common.json"
  jq -n --rawfile c "$code_file" \
    '{setupCode: ($c | rtrimstr("\n")), shareName: "Offline Share", administrator: {username: "offlineadmin", password: "password1234"}}' \
    >"$common_input"
  local started=$SECONDS
  capture_in offline-common "$common_input" docker exec -i "$app" metashare setup init --input - --json
  expect_rc 2 "setup init with a common password is invalid input"
  expect_json offline-common '[.. | strings] | any(. == "common_password")' \
    "the refusal names common_password, decided from the bundled list"
  note "the refusal took $((SECONDS - started)) s without network"
  capture offline-still-pending docker exec "$app" metashare status --json
  expect_rc 6 "the refused setup changed nothing"

  local password_file="$dir/admin_password" strong_input="$dir/strong.json"
  write_secret "$password_file" "$(random_secret 16)"
  jq -n --rawfile c "$code_file" --rawfile p "$password_file" \
    '{setupCode: ($c | rtrimstr("\n")), shareName: "Offline Share", administrator: {username: "offlineadmin", password: ($p | rtrimstr("\n"))}}' \
    >"$strong_input"
  capture_in offline-strong "$strong_input" docker exec -i "$app" metashare setup init --input - --json
  expect_rc 0 "setup init with a strong password completes without network"
  capture offline-logs docker logs "$app"
  assert_no_secret "$password_file" "the application log of the offline share holds no password" \
    "$OUT_DIR/offline-logs.out" "$OUT_DIR/offline-logs.err" "$OUT_DIR/offline-strong.out"

  docker rm -f "$app" "$postgres" >/dev/null 2>&1 || true
}
