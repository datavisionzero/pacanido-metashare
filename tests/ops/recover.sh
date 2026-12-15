# shellcheck shell=bash disable=SC2034,SC2153
# Emergency Administrator recovery with the release image (acceptance case M6-02), through the guide's block
# 'admin-recover' and the real web API over HTTPS. Sourced by run.sh and called by the guide scenario in Caddy mode,
# once the share is set up and has object storage.
#
# Two-factor codes are computed here (RFC 6238, HMAC-SHA1, six digits, 30-second steps) from the secret that the
# enrollment returns. The secret belongs to a synthetic account of a disposable share and lives in an owner-only file;
# openssl receives it as a hex key argument, which is acceptable for this throwaway value only.

TOTP_LAST_STEP=0

# base32_hex <base32>: RFC 4648 base32 (without padding) to lower-case hex.
base32_hex() {
  local input=${1%%=*} alphabet=ABCDEFGHIJKLMNOPQRSTUVWXYZ234567 bits="" hex="" char prefix value bit i
  input=$(printf '%s' "$input" | tr '[:lower:]' '[:upper:]')
  for ((i = 0; i < ${#input}; i++)); do
    char=${input:i:1}
    prefix=${alphabet%%"$char"*}
    value=${#prefix}
    for bit in 16 8 4 2 1; do bits+=$(((value & bit) ? 1 : 0)); done
  done
  for ((i = 0; i + 8 <= ${#bits}; i += 8)); do hex+=$(printf '%02x' "$((2#${bits:i:8}))"); done
  printf '%s' "$hex"
}

# totp_at <hex-key> <step>: the six-digit code of a time step.
totp_at() {
  local counter mac offset value
  counter=$(printf '%016x' "$2" | sed 's/../\\x&/g')
  # shellcheck disable=SC2059 # the format is the escaped counter on purpose
  mac=$(printf "$counter" | openssl dgst -sha1 -mac HMAC -macopt "hexkey:$1" -binary | od -An -tx1 | tr -d ' \n')
  offset=$((16#${mac:39:1}))
  value=$(((16#${mac:offset*2:8}) & 0x7fffffff))
  printf '%06d' $((value % 1000000))
}

# totp_next <hex-key-file>: sets TOTP_CODE to a code for a step after the last one used, within the server's drift
# window of one step. Call it directly, not in a command substitution, so the last step is remembered.
totp_next() {
  local now step
  while :; do
    now=$(($(date +%s) / 30))
    step=$((TOTP_LAST_STEP + 1))
    ((step < now - 1)) && step=$((now - 1))
    if ((step <= now + 1)); then break; fi
    sleep 5
  done
  TOTP_LAST_STEP=$step
  TOTP_CODE=$(totp_at "$(cat "$1")" "$step")
}

# web <capture> <jar> <method> <path> [json-body-file]: an HTTPS request to the share's web API with the session cookie
# and, when the jar has one, the CSRF token. Writes the body to <capture>.out and the status to <capture>.status.
web() {
  local name=$1 jar=$2 method=$3 path=$4 body=${5:-} csrf_file="$2.csrf" args=()
  [[ -s "$csrf_file" ]] && args+=(-H "X-Metashare-CSRF: $(cat "$csrf_file")")
  [[ -n "$body" ]] && args+=(-H 'Content-Type: application/json' --data-binary "@$body")
  LAST_CAPTURE=$name
  set +e
  share_https -b "$jar" -c "$jar" -X "$method" -o "$OUT_DIR/$name.out" -w '%{http_code}' ${args[@]+"${args[@]}"} \
    "$(share_url "$path")" >"$OUT_DIR/$name.status" 2>"$OUT_DIR/$name.err"
  RC=$?
  set -e
  [[ $RC -eq 0 ]] || fail "$method $path failed: $(cat "$OUT_DIR/$name.err")"
  # Responses that start a session carry a new CSRF token.
  if jq -e '.csrfToken? // empty' "$OUT_DIR/$name.out" >/dev/null 2>&1; then
    (umask 077 && jq -r .csrfToken "$OUT_DIR/$name.out" >"$csrf_file")
  fi
}

status_of() { cat "$OUT_DIR/$1.status"; }

expect_status() { # <capture> <code> <description>
  expect_eq "$(status_of "$1")" "$2" "$3"
}

# json_body <file> <jq-filter> [jq args...]: writes a request body, reading secrets with --rawfile.
json_body() {
  local file=$1 filter=$2
  shift 2
  (umask 077 && jq -n "$@" "$filter" >"$file")
}

guide_recover() {
  local dir="$WORK/recover" password="$CURRENT_SHARE/admin-password"
  install -d -m 0700 "$dir"
  local jar_a="$dir/a.jar" jar_b="$dir/b.jar" key="$dir/totp.hex"

  step "Emergency recovery (M6-02): prepare an Administrator with 2FA, recovery codes, and two sessions"
  json_body "$dir/signin.json" '{username: "admin", password: ($p | rtrimstr("\n"))}' --rawfile p "$password"
  web rec-signin-a "$jar_a" POST /api/web/session "$dir/signin.json"
  expect_status rec-signin-a 200 "the Administrator signs in (session A)"
  json_body "$dir/confirm.json" '{currentPassword: ($p | rtrimstr("\n"))}' --rawfile p "$password"
  web rec-enroll "$jar_a" POST /api/web/account/two-factor/enrollment "$dir/confirm.json"
  expect_status rec-enroll 200 "2FA enrollment starts"
  (umask 077 && base32_hex "$(jq -r .secret "$OUT_DIR/rec-enroll.out")" >"$key")
  : >"$OUT_DIR/rec-enroll.out"
  totp_next "$key"
  json_body "$dir/code.json" '{code: $c}' --arg c "$TOTP_CODE"
  web rec-enroll-verify "$jar_a" POST /api/web/account/two-factor/enrollment/verify "$dir/code.json"
  expect_status rec-enroll-verify 200 "the authenticator is verified (the suite computes RFC 6238 codes)"
  (umask 077 && jq -r '.backupCodes[0]' "$OUT_DIR/rec-enroll-verify.out" >"$dir/backup-code")
  web rec-codes "$jar_a" POST /api/web/account/recovery-codes "$dir/confirm.json"
  expect_status rec-codes 200 "password recovery codes are created"
  (umask 077 && jq -r '.recoveryCodes[0]' "$OUT_DIR/rec-codes.out" >"$dir/recovery-code")
  : >"$OUT_DIR/rec-codes.out"
  : >"$OUT_DIR/rec-enroll-verify.out"
  web rec-signin-b "$jar_b" POST /api/web/session "$dir/signin.json"
  expect_status rec-signin-b 202 "a second sign-in asks for the second factor"
  totp_next "$key"
  json_body "$dir/code.json" '{code: $c}' --arg c "$TOTP_CODE"
  web rec-signin-b2 "$jar_b" POST /api/web/session/second-factor "$dir/code.json"
  expect_status rec-signin-b2 200 "the second sign-in completes with the authenticator (session B)"
  web rec-a-before "$jar_a" GET /api/web/account/api-keys
  expect_status rec-a-before 200 "session A has regular access before the recovery"

  step "Emergency recovery without --reset-2fa: the guide's block 'admin-recover'"
  capture rec-members-before dc exec -T postgres psql -U metashare -d metashare -tA -c "SELECT count(*), string_agg(username || ':' || role, ',' ORDER BY username) FROM members"
  guide_run rec-recover admin-recover
  expect_rc 0 "block 'admin-recover' resets the password through standard input"
  expect_json rec-recover '.twoFactorReset == false and .sessionsEnded == 2' "the JSON result reports two ended sessions and 2FA left in place"
  local new_password="$CURRENT_SHARE/new-password"
  capture rec-logs dc logs --no-color app
  assert_no_secret "$new_password" "neither the command output nor the application log contains the new password" \
    "$OUT_DIR/rec-recover.out" "$OUT_DIR/rec-recover.err" "$OUT_DIR/rec-logs.out"
  web rec-a-after "$jar_a" GET /api/web/account/api-keys
  expect_status rec-a-after 401 "session A has ended"
  web rec-b-after "$jar_b" GET /api/web/account/api-keys
  expect_status rec-b-after 401 "session B has ended"
  json_body "$dir/use-recovery.json" '{username: "admin", code: ($c | rtrimstr("\n")), newPassword: "another long passphrase 1234"}' \
    --rawfile c "$dir/recovery-code"
  web rec-use-recovery "$dir/visitor.jar" POST /api/web/password-recovery/code "$dir/use-recovery.json"
  expect_status rec-use-recovery 422 "the old password recovery code no longer works"
  json_body "$dir/signin-new.json" '{username: "admin", password: ($p | rtrimstr("\n"))}' --rawfile p "$new_password"
  web rec-signin-new "$dir/c.jar" POST /api/web/session "$dir/signin-new.json"
  expect_status rec-signin-new 202 "the new password signs in and the authenticator is still required"
  json_body "$dir/backup.json" '{backupCode: ($c | rtrimstr("\n"))}' --rawfile c "$dir/backup-code"
  web rec-use-backup "$dir/c.jar" POST /api/web/session/second-factor "$dir/backup.json"
  expect_status rec-use-backup 422 "the old 2FA backup code no longer works"
  totp_next "$key"
  json_body "$dir/code.json" '{code: $c}' --arg c "$TOTP_CODE"
  web rec-signin-new2 "$dir/c.jar" POST /api/web/session/second-factor "$dir/code.json"
  expect_status rec-signin-new2 200 "the existing authenticator completes the sign-in"
  web rec-audit "$dir/c.jar" GET "/api/web/admin/audit?action=admin.recovered"
  expect_json rec-audit '(.items | length) == 1 and .items[0].source == "cli" and .items[0].subject.label == "admin" and .items[0].details.twoFactorReset == false and .items[0].occurredAt != null' \
    "the administration log records the time, the account, the console as source, and no 2FA reset"
  web rec-audit-all "$dir/c.jar" GET /api/web/admin/audit
  assert_no_secret "$new_password" "the administration log contains no password" "$OUT_DIR/rec-audit-all.out"
  assert_no_secret "$dir/recovery-code" "the administration log contains no recovery code" "$OUT_DIR/rec-audit-all.out"
  capture rec-members-after dc exec -T postgres psql -U metashare -d metashare -tA -c "SELECT count(*), string_agg(username || ':' || role, ',' ORDER BY username) FROM members"
  expect_eq "$(out rec-members-after)" "$(out rec-members-before)" "no account was created and no role changed"

  step "Emergency recovery refusals (M6-02)"
  write_secret "$dir/unknown-password" "$(random_secret 16)"
  capture_in rec-unknown "$dir/unknown-password" cli admin recover --username nobody-here --password-file - --json
  expect_rc 1 "an account that does not exist is refused (exit 1)"
  expect_json rec-unknown '.error.code == "administrator_not_found"' "the error names administrator_not_found"
  capture rec-inline cli admin recover --username admin --password "inline passphrase 12345" --json
  expect_rc 2 "a password given as an argument is refused (exit 2)"
  write_secret "$dir/weak-password" "short"
  capture_in rec-weak "$dir/weak-password" cli admin recover --username admin --password-file - --json
  expect_rc 2 "a password that breaks the password rules is refused (exit 2)"

  step "Emergency recovery with --reset-2fa: a new authenticator is required at the next sign-in"
  local newer="$dir/newer-password"
  write_secret "$newer" "$(random_secret 18)"
  capture_in rec-reset "$newer" cli admin recover --username admin --password-file - --reset-2fa --json
  expect_rc 0 "admin recover --reset-2fa succeeds"
  expect_json rec-reset '.twoFactorReset == true and .sessionsEnded >= 1' "the result reports the 2FA reset and the ended session"
  web rec-c-after "$dir/c.jar" GET /api/web/account/api-keys
  expect_status rec-c-after 401 "the session from before has ended"
  json_body "$dir/signin-newer.json" '{username: "admin", password: ($p | rtrimstr("\n"))}' --rawfile p "$newer"
  web rec-signin-reset "$dir/d.jar" POST /api/web/session "$dir/signin-newer.json"
  expect_status rec-signin-reset 200 "the password signs in without the old authenticator"
  web rec-bootstrap-reset "$dir/d.jar" GET /api/web/bootstrap
  expect_json rec-bootstrap-reset '.nextStep == "two_factor_enrollment"' "the next step is enrolling a new authenticator"
  web rec-blocked "$dir/d.jar" GET /api/web/account/api-keys
  expect_status rec-blocked 403 "nothing else is reachable before the new enrollment, although 2FA is optional on this share"
  json_body "$dir/confirm-newer.json" '{currentPassword: ($p | rtrimstr("\n"))}' --rawfile p "$newer"
  web rec-enroll2 "$dir/d.jar" POST /api/web/account/two-factor/enrollment "$dir/confirm-newer.json"
  expect_status rec-enroll2 200 "a new enrollment starts"
  local key2="$dir/totp2.hex"
  (umask 077 && base32_hex "$(jq -r .secret "$OUT_DIR/rec-enroll2.out")" >"$key2")
  : >"$OUT_DIR/rec-enroll2.out"
  if cmp -s "$key" "$key2"; then fail "the new authenticator secret equals the old one"; fi
  pass "the new authenticator has a new secret"
  TOTP_LAST_STEP=0
  totp_next "$key2"
  json_body "$dir/code.json" '{code: $c}' --arg c "$TOTP_CODE"
  web rec-enroll2-verify "$dir/d.jar" POST /api/web/account/two-factor/enrollment/verify "$dir/code.json"
  expect_status rec-enroll2-verify 200 "the new authenticator is verified"
  : >"$OUT_DIR/rec-enroll2-verify.out"
  web rec-after-enroll "$dir/d.jar" GET /api/web/account/api-keys
  expect_status rec-after-enroll 200 "regular access returns after the new enrollment"
  web rec-audit2 "$dir/d.jar" GET "/api/web/admin/audit?action=admin.recovered"
  expect_json rec-audit2 '(.items | length) == 2 and ([.items[].details.twoFactorReset] | sort) == [false, true]' \
    "the administration log records both recoveries and which one reset 2FA"
  rm -f "$new_password"
}
