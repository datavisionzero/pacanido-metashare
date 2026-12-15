# shellcheck shell=bash disable=SC2034,SC2153
# Shared helpers of the ops suite. Sourced by run.sh; not executable on its own.
#
# Conventions:
# - Every check calls pass or fail. fail prints diagnostics and ends the run; the EXIT trap removes everything.
# - Secrets (setup codes, passwords) live only in files under $WORK with owner-only permissions. They reach containers
#   through Compose secrets, mounted files, or standard input, never through command arguments, and are never printed.
# - Command output is captured into $OUT_DIR/<name>.out and .err; RC holds the exit code of the last capture.

PASSED=0
CURRENT_SHARE=""
PROJECTS_TO_REMOVE=()
CONTAINERS_TO_REMOVE=()
IMAGES_TO_REMOVE=()
BACKUP_DIRS_TO_RETURN=()

step() { printf '\n--> %s\n' "$*"; printf '\n## %s\n' "$*" >>"$SUMMARY"; }

pass() {
  PASSED=$((PASSED + 1))
  printf '    ok    %s\n' "$*"
  printf 'ok    %s\n' "$*" >>"$SUMMARY"
}

note() {
  printf '    note  %s\n' "$*"
  printf 'note  %s\n' "$*" >>"$SUMMARY"
}

fail() {
  printf '    FAIL  %s\n' "$*" >&2
  printf 'FAIL  %s\n' "$*" >>"$SUMMARY"
  diagnostics
  exit 1
}

# Prints container state and recent logs of the current share. Logs of the app and Caddy contain no secrets by design.
diagnostics() {
  if [[ -n "$CURRENT_SHARE" && -d "$CURRENT_SHARE" ]]; then
    printf '\n---- diagnostics (%s) ----\n' "$CURRENT_SHARE" >&2
    (cd "$CURRENT_SHARE" && docker compose ps -a >&2 2>&1 || true)
    (cd "$CURRENT_SHARE" && docker compose logs --no-color --tail 60 >&2 2>&1 || true)
  fi
  if [[ -n "${LAST_CAPTURE:-}" ]]; then
    printf '\n---- last command (%s): exit %s ----\n' "$LAST_CAPTURE" "${RC:-?}" >&2
    head -c 4000 "$OUT_DIR/$LAST_CAPTURE.out" >&2 2>/dev/null || true
    head -c 4000 "$OUT_DIR/$LAST_CAPTURE.err" >&2 2>/dev/null || true
  fi
}

cleanup() {
  local status=$?
  set +e
  # Standalone containers first: they may be attached to a project network that `down` removes.
  for container in ${CONTAINERS_TO_REMOVE[@]+"${CONTAINERS_TO_REMOVE[@]}"}; do
    docker rm -f "$container" >/dev/null 2>&1
  done
  docker ps -aq --filter "label=org.pacanido.metashare.ops-run=$RUN_ID" | xargs docker rm -f >/dev/null 2>&1
  for project_dir in ${PROJECTS_TO_REMOVE[@]+"${PROJECTS_TO_REMOVE[@]}"}; do
    (cd "$project_dir" && docker compose down --volumes --remove-orphans --timeout 5 >/dev/null 2>&1)
  done
  # Before the images go: it runs the image to give back backup directories owned by the application user.
  return_backup_dirs
  if [[ "${OPS_KEEP_IMAGE:-0}" != "1" ]]; then
    for image in ${IMAGES_TO_REMOVE[@]+"${IMAGES_TO_REMOVE[@]}"}; do
      docker image rm "$image" >/dev/null 2>&1
    done
  fi
  if [[ "${OPS_KEEP_WORK:-0}" != "1" && -n "${WORK:-}" ]]; then
    rm -rf "$WORK"
  fi
  if [[ $status -eq 0 ]]; then
    printf '\nOps suite passed: %s checks.\n' "$PASSED"
  else
    printf '\nOps suite failed after %s passed checks. Summary: %s\n' "$PASSED" "$SUMMARY" >&2
  fi
  exit $status
}

# capture <name> <command...>: runs the command with stdin from /dev/null.
capture() {
  local name=$1
  shift
  LAST_CAPTURE=$name
  set +e
  "$@" </dev/null >"$OUT_DIR/$name.out" 2>"$OUT_DIR/$name.err"
  RC=$?
  set -e
}

# capture_in <name> <stdin-file> <command...>: runs the command with standard input from a file.
capture_in() {
  local name=$1 input=$2
  shift 2
  LAST_CAPTURE=$name
  set +e
  "$@" <"$input" >"$OUT_DIR/$name.out" 2>"$OUT_DIR/$name.err"
  RC=$?
  set -e
}

out() { cat "$OUT_DIR/$1.out"; }

expect_rc() { # expect_rc <expected> <description>
  if [[ "$RC" == "$1" ]]; then pass "$2 (exit $RC)"; else fail "$2: expected exit $1, got $RC"; fi
}

expect_json() { # expect_json <capture-name> <jq-filter that must yield true> <description>
  if jq -e "$2" "$OUT_DIR/$1.out" >/dev/null 2>&1; then pass "$3"; else fail "$3: $(head -c 600 "$OUT_DIR/$1.out")"; fi
}

expect_eq() { # expect_eq <actual> <expected> <description>
  if [[ "$1" == "$2" ]]; then pass "$3"; else fail "$3: expected '$2', got '$1'"; fi
}

# Writes a secret to a file readable by container users (0644) inside the owner-only work directory.
write_secret() { # write_secret <file> <value>
  (umask 022 && printf '%s\n' "$2" >"$1")
}

random_secret() { openssl rand -hex "${1:-24}"; }

# assert_no_secret <secret-file> <description> <file...>: none of the files may contain the secret.
assert_no_secret() {
  local secret_file=$1 description=$2
  shift 2
  if [[ ! -s "$secret_file" ]] || [[ -z "$(tr -d '[:space:]' <"$secret_file")" ]]; then
    fail "$description: the secret file is empty"
  fi
  local file
  for file in "$@"; do
    if [[ -f "$file" ]] && grep -qF -f "$secret_file" "$file"; then
      fail "$description: $(basename "$file") contains the secret"
    fi
  done
  pass "$description"
}

# compose for the current share: runs in its directory so .env and COMPOSE_FILE apply, as for an operator.
dc() { (cd "$CURRENT_SHARE" && docker compose "$@"); }

# metashare CLI inside the running app container.
cli() { dc exec -T app metashare "$@"; }

# wait_for_cli_status <expected-exit> <timeout-seconds> <description> [forbidden-exit]
# Polls `metashare status --json` until it exits with the expected code. Seeing the forbidden code on the way fails.
wait_for_cli_status() {
  local want=$1 timeout=$2 description=$3 forbidden=${4:-} deadline=$((SECONDS + $2))
  while :; do
    capture status-wait cli status --json
    if [[ -n "$forbidden" && "$RC" == "$forbidden" ]]; then
      fail "$description: status exited $RC on the way: $(out status-wait)"
    fi
    if [[ "$RC" == "$want" ]]; then
      pass "$description (exit $RC after $((timeout - (deadline - SECONDS))) s)"
      return 0
    fi
    if ((SECONDS >= deadline)); then
      fail "$description: still exit $RC after $timeout s"
    fi
    sleep 2
  done
}

# share_https <curl args...>: HTTPS request to the current share with the locally trusted root, never --insecure.
share_https() { curl -sS --max-time 20 --cacert "$SHARE_CA" --resolve "$SHARE_HOST:$SHARE_PORT:127.0.0.1" "$@"; }

share_url() { printf 'https://%s:%s%s' "$SHARE_HOST" "$SHARE_PORT" "$1"; }

# set_env <file> <key> <value>: replaces the line KEY=... in an env file (the way an operator edits example.env).
set_env() {
  local file=$1 key=$2 value=$3
  if grep -qE "^#?${key}=" "$file"; then
    awk -v k="$key" -v v="$value" 'BEGIN { done = 0 }
      $0 ~ "^#?" k "=" { if (!done) { print k "=" v; done = 1 }; next }
      { print }' "$file" >"$file.tmp" && mv "$file.tmp" "$file"
  else
    printf '%s=%s\n' "$key" "$value" >>"$file"
  fi
}

# new_share <name>: copies deploy/ into a fresh directory, like an operator copying the release's deploy files, and
# prepares example.env as .env, the secrets directory, and the backup directory.
new_share() {
  local name=$1
  CURRENT_SHARE="$WORK/$name"
  mkdir -p "$CURRENT_SHARE"
  cp -R "$REPO_ROOT/deploy/." "$CURRENT_SHARE/"
  # The suite runs with umask 077. Caddy reads its Caddyfile without CAP_DAC_OVERRIDE, so it must be world-readable,
  # as it is after a normal checkout.
  chmod 0644 "$CURRENT_SHARE"/Caddyfile "$CURRENT_SHARE"/*.yaml "$CURRENT_SHARE"/example.env
  cp "$CURRENT_SHARE/example.env" "$CURRENT_SHARE/.env"
  install -d -m 0700 "$CURRENT_SHARE/secrets"
  mkdir -p "$CURRENT_SHARE/backups"
  write_secret "$CURRENT_SHARE/secrets/db_password" "$(random_secret 24)"
  : >"$CURRENT_SHARE/secrets/setup_code"
  chmod 0644 "$CURRENT_SHARE/secrets/setup_code"
  PROJECTS_TO_REMOVE+=("$CURRENT_SHARE")
}

# The address of a container on a network of the current project.
container_ip() { # container_ip <service> <network-suffix>
  docker inspect -f "{{with index .NetworkSettings.Networks \"${PROJECT}_$2\"}}{{.IPAddress}}{{end}}" "$(dc ps -q "$1")"
}

# Writes a JSON sign-in body from a password file without putting the password on a command line.
signin_body() { # signin_body <username> <password-file> <output-file>
  jq -n --arg u "$1" --rawfile p "$2" '{username: $u, password: ($p | rtrimstr("\n"))}' >"$3"
}
