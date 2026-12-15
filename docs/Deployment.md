# Deploying pacanido Metashare

This guide installs a share with Docker Compose on a VPS or dedicated server and verifies it over HTTPS. An operator or an AI agent with shell access can follow it without a browser or interactive prompts. Every command reads secrets from protected files or standard input and reports machine-readable status with meaningful exit codes.

**Status of this guide** — First version. It covers installation, both proxy modes, object storage for member images, setup, verification, safe reruns, version selection, and backups with restore, rollback, and PostgreSQL major upgrades.

## Contents

- [What gets installed](#what-gets-installed)
- [Prerequisites](#prerequisites)
- [1. Get the deployment files](#1-get-the-deployment-files)
- [2. Configure](#2-configure)
- [3. Create the protected files](#3-create-the-protected-files)
- [4. Choose the proxy mode](#4-choose-the-proxy-mode)
- [Optional: object storage for member images](#optional-object-storage-for-member-images)
- [5. Start](#5-start)
- [6. Wait for the right state](#6-wait-for-the-right-state)
- [7. Complete setup without a browser](#7-complete-setup-without-a-browser)
- [8. Verify over HTTPS](#8-verify-over-https)
- [Emergency Administrator recovery](#emergency-administrator-recovery)
- [Backups and restore](#backups-and-restore)
- [Safe reruns](#safe-reruns)
- [Selecting a version](#selecting-a-version)
- [Building the image locally from a tag](#building-the-image-locally-from-a-tag)
- [Trying it locally without a domain](#trying-it-locally-without-a-domain)
- [Not available yet](#not-available-yet)
- [Verification of this guide](#verification-of-this-guide)

## What gets installed

| Service | Image | Role |
|---|---|---|
| `app` | `ghcr.io/datavisionzero/pacanido-metashare:<version>` | The server, the web app, and the `metashare` command line. Runs as the non-root user 1654 with a read-only root file system |
| `postgres` | `postgres:18-alpine` | The database, on the named volume `pgdata`. **PostgreSQL 18** is pinned. It is attached only to an internal network and publishes no port |
| `caddy` | `caddy:2.11-alpine` | Bundled proxy mode only. Terminates HTTPS with an automatic certificate, forwards to `app`, writes no access log |

The files live in [deploy/](../deploy/):

| File | Purpose |
|---|---|
| `compose.yaml` | `app` and `postgres`, networks, volumes, and secrets |
| `compose.caddy.yaml` | Adds Caddy (bundled proxy mode, the default) |
| `compose.proxy.yaml` | Publishes the application on a private address for an existing reverse proxy |
| `Caddyfile` | Caddy configuration |
| `example.env` | Every input with an explanation. Copy it to `.env` |

The share always runs at the root of a domain or subdomain, such as `https://metashare.example.com/`. A path prefix such as `https://example.com/metashare/` is not supported.

## Prerequisites

- A Linux server with Docker Engine and the Docker Compose plugin (`docker compose version` must work). The ops suite runs with Docker 29 and Compose 5. Capacity figures follow in a later milestone.
- A domain or subdomain whose DNS A record (and AAAA record, if the server has IPv6) points at the server. Set the records before the first start, because Caddy requests the certificate immediately.
- Bundled proxy mode: TCP ports 80 and 443 and UDP port 443 reachable from the internet and not used by another service.
- Existing proxy mode: a reverse proxy on the same server (or one that reaches it over a private network) that terminates HTTPS.
- `openssl` to generate secrets. `jq` is needed only for the standard input variant of unattended setup.
- Shell access as a user who may run `docker`.

## 1. Get the deployment files

Copy the `deploy/` directory of the release you install to a permanent location, for example `/opt/metashare`. The Compose files of each release pin the image to that release's exact version.

```sh
git clone --depth 1 --branch v0.1.0-rc.1 https://github.com/datavisionzero/pacanido-metashare.git /tmp/metashare-src
sudo install -d -m 0755 -o "$USER" /opt/metashare
cp -R /tmp/metashare-src/deploy/. /opt/metashare/
cd /opt/metashare
```

Replace `v0.1.0-rc.1` with the release tag you install. Run every later command in this directory, so Docker Compose finds `.env` and the Compose files.

## 2. Configure

```sh
cp example.env .env
```

Edit `.env`. It holds no secrets. The most important inputs:

| Input | Example | Meaning |
|---|---|---|
| `COMPOSE_FILE` | `compose.yaml:compose.caddy.yaml` | Proxy mode. See [step 4](#4-choose-the-proxy-mode) |
| `COMPOSE_PROJECT_NAME` | `metashare` | Prefix of containers, volumes, and networks. Keep it stable: the database volume is named after it |
| `METASHARE_PUBLIC_URL` | `https://metashare.example.com/` | Public root address. Invitation links, redirects, secure cookies, and the API base URL use it. Include a port only if it is not 443 |
| `METASHARE_DOMAIN` | `metashare.example.com` | Host name of the public address. Caddy requests the certificate for it (bundled mode only) |
| `METASHARE_IMAGE` | unset | Image override. Unset uses the version pinned in `compose.yaml`. See [Selecting a version](#selecting-a-version) |
| `METASHARE_SECRETS_DIR` | `./secrets` | Directory of the protected files |
| `METASHARE_BACKUP_DIR` | `./backups` | Host directory mounted at `/data/backups` for the backup commands |
| `CADDY_TLS` | `acme` | `acme` for a public certificate, `internal` for Caddy's local certificate authority (local trials only) |
| `CADDY_BIND_ADDRESS`, `CADDY_HTTP_PORT`, `CADDY_HTTPS_PORT` | `0.0.0.0`, `80`, `443` | Where Caddy listens on the host |
| `APP_BIND_ADDRESS`, `APP_PORT` | `127.0.0.1`, `8080` | Existing proxy mode: private address of the application |
| `METASHARE_TRUSTED_PROXIES` | `10.84.84.1` | Existing proxy mode: addresses whose forwarded headers the application trusts |
| `METASHARE_EDGE_SUBNET`, `METASHARE_CADDY_ADDRESS` | `10.84.84.0/24`, `10.84.84.10` | Network between proxy and application. Change both only if the subnet overlaps a network on the host |

`example.env` explains every input in place. Compose stops with a message naming the variable when a required input is missing, for example `METASHARE_PUBLIC_URL`.

## 3. Create the protected files

Secrets reach the containers as Compose secrets, which are files mounted at `/run/secrets/`. They never appear in `.env`, in command arguments, in image layers, or in the container environment (`docker inspect` shows only the file paths).

```sh
install -d -m 0700 secrets
(umask 022 && openssl rand -hex 24 > secrets/db_password)
(umask 022 && : > secrets/setup_code)
sudo install -d -m 0700 -o 1654 -g 1654 backups
```

| File | Content |
|---|---|
| `secrets/db_password` | The PostgreSQL password. Generated once. PostgreSQL stores it in its volume at the first start, so changing the file later breaks the connection |
| `secrets/setup_code` | Optional one-time setup code. **Empty** means the server generates a code that you retrieve with `metashare setup code`. To supply your own, write it instead: `(umask 022 && openssl rand -hex 12 > secrets/setup_code)` |

**Why the files are mode 0644 inside a 0700 directory.** Each container reads its secrets under its own user (the application as 1654, PostgreSQL as 70), so the files must be readable by those users. The directory, readable only by you, keeps other users of the host away from them.

Keep `.env` and the `secrets/` directory in your own safe storage as well. A backup of the share does not contain the server configuration: the domain, the database password, the proxy mode, and the object storage credentials. Member images are not part of the backup either; see [object storage](#optional-object-storage-for-member-images).

## 4. Choose the proxy mode

### Bundled Caddy (default)

```sh
COMPOSE_FILE=compose.yaml:compose.caddy.yaml
CADDY_TLS=acme
```

- Caddy is the only service with published ports (80, 443, and 443/UDP for HTTP/3). The application and PostgreSQL publish none.
- Caddy obtains and renews the certificate for `METASHARE_DOMAIN` automatically and redirects HTTP to HTTPS. Its certificates live in the `caddy_data` volume. Keep that volume across updates.
- Caddy writes no access log. The [Caddyfile](../deploy/Caddyfile) has no `log` directive. Do not add one.
- **Client addresses.** Caddy replaces any `X-Forwarded-For` header from the client with the client's real address. The application trusts forwarded headers only from Caddy's fixed address `METASHARE_CADDY_ADDRESS`, so sign-in throttling uses the real client address and a forged header cannot bypass it. Nothing to configure.

### Existing reverse proxy

Use this mode when another proxy (Traefik, Nginx Proxy Manager, nginx, or your own Caddy) already owns ports 80 and 443.

```sh
COMPOSE_FILE=compose.yaml:compose.proxy.yaml
APP_BIND_ADDRESS=127.0.0.1
APP_PORT=8080
METASHARE_TRUSTED_PROXIES=10.84.84.1
```

- The stack publishes no public HTTP or HTTPS port. The application listens on `APP_BIND_ADDRESS:APP_PORT` over plain HTTP for your proxy. Never bind a public address.
- Your proxy terminates HTTPS for the public address and forwards everything under `/` to the application. It must keep the `Host` header, append the client address to `X-Forwarded-For`, and set `X-Forwarded-Proto: https`. An nginx example for a proxy on the same host (the ops suite runs the same directives with `proxy_pass http://app:8080` from a container on the edge network):

  ```nginx
  location / {
    proxy_pass http://127.0.0.1:8080;
    proxy_set_header Host $http_host;
    proxy_set_header X-Forwarded-For $proxy_add_x_forwarded_for;
    proxy_set_header X-Forwarded-Proto https;
  }
  ```

- **`METASHARE_TRUSTED_PROXIES`** lists the addresses or networks (CIDR, comma-separated) whose forwarded headers the application trusts. Every other sender's `X-Forwarded-For` is ignored, so it cannot change the address used for throttling. Set it to the address the application sees for your proxy:
  - A proxy on the same host that connects to `127.0.0.1:APP_PORT` reaches the application through the gateway of the edge network: `10.84.84.1` with the default subnet.
  - A proxy container attached to the edge network (`<COMPOSE_PROJECT_NAME>_edge`) with a fixed address, for example `docker network connect --ip 10.84.84.20 metashare_edge my-proxy`, is trusted with that address. It then forwards to `http://app:8080`. The ops suite uses this setup.
  - Compose refuses to start this mode without the setting and names it.
- Your proxy should not write access logs that contain query strings, or should drop them, because third-party clients may put tokens in URLs.

## Optional: object storage for member images

Catalog artwork and member profile pictures live only in S3-compatible object storage, never on the server's disk. A share runs without it: the share logo is stored in the database and always works, and artwork and profile pictures stay disabled until a connection is configured and verified. You can add the storage before the first start or later, followed by `docker compose up -d`.

**Provider.** Metashare uses only basic S3 object operations (upload, read, list, delete) with AWS Signature Version 4, no multipart uploads, no presigned links, and no provider-specific extensions. [Bunny Storage](https://docs.bunny.net/storage/s3) is the reference provider; other S3-compatible services work without a compatibility assurance. Create a storage zone (a bucket) only for this share:

- **Keep it private.** Do not attach a pull zone, CDN, website hosting, or public access policy. Metashare checks each viewer's permission and streams the image itself; the connection test fails with `bucket_public` when the bucket serves files without a signature.
- **Replicate it across at least two regions.** Member images are not part of the share's backup, which keeps only their IDs and record associations, so the provider's replication is their only safeguard. With Bunny Storage, choose replication regions for the zone.
- Use credentials with read, write, list, and delete rights on this bucket only.

**Configuration.** Add `compose.storage.yaml` to `COMPOSE_FILE` and set the endpoint, region, and bucket in `.env`; the keys go into protected files like the database password:

```sh
# .env
COMPOSE_FILE=compose.yaml:compose.caddy.yaml:compose.storage.yaml
METASHARE_S3_ENDPOINT=https://storage.example.com
METASHARE_S3_REGION=example-region
METASHARE_S3_BUCKET=metashare-images
```

```sh
(umask 022 && printf '%s' 'ACCESS-KEY-FROM-THE-PROVIDER' > secrets/s3_access_key)
(umask 022 && printf '%s' 'SECRET-KEY-FROM-THE-PROVIDER' > secrets/s3_secret_key)
```

Paste the values in an editor rather than on the command line if your shell keeps a history.

| Input | Meaning |
|---|---|
| `METASHARE_S3_ENDPOINT` | HTTPS address of the provider's S3 API, as the provider documents it for the zone |
| `METASHARE_S3_REGION` | Region name used for request signing |
| `METASHARE_S3_BUCKET` | The bucket (storage zone) name |
| `METASHARE_S3_PATH_STYLE` | `true` (default) for `https://endpoint/bucket/key` addresses, `false` for `https://bucket.endpoint/key` |
| `secrets/s3_access_key`, `secrets/s3_secret_key` | The access key and secret key. They reach the application as files (`METASHARE_S3_ACCESS_KEY_FILE`, `METASHARE_S3_SECRET_KEY_FILE`) and never enter the database, the backup, the web app, or the logs |

Compose stops with a message naming the variable when one of the three values is missing. An incomplete configuration in the application environment (for example a key file without an endpoint) stops the application at start with a message that names only the missing variables.

**Verify.** Setup checks the connection with signed requests: upload, read, list, an anonymous read that must fail, and deletion of a test object under `metashare-verification/`. When the check passes, setup enables artwork and profile pictures. Afterwards an Administrator reruns the check and sees the state, the connection details without keys, and the usage through the administration endpoints `POST /api/web/admin/storage/verify` and `GET /api/web/admin/storage` (the web administration page builds on them). `state` is `not_configured`, `unverified`, `available`, or `unreachable`. When the storage is unreachable, records stay readable without images, uploads fail with `storage_unavailable`, and the status reports the failure until a request succeeds again. After changing the endpoint, region, bucket, or keys, run the check again: until it passes for the new connection, artwork and profile pictures cannot be switched on.

**Deletion.** Metashare deletes a stored file 30 days after its last reference ended, so a restore of a backup up to 30 days old finds its images. Replaced and removed profile pictures are deleted at once. A daily sweep also removes files under `images/` and `thumbnails/` that Metashare does not know, 30 days after it first saw them, for example after a restore of an older backup. Do not put other data in this bucket.

## 5. Start

```sh
docker compose pull
docker compose up -d
```

`docker compose up -d` returns once the containers are created. The application then waits for PostgreSQL, applies all pending database migrations, and prepares the setup code before it listens. A failed migration stops the application with a nonzero status and one log line naming the migration and the cause (`docker compose logs app`). Logs never contain secrets, setup codes, or lookup hashes.

## 6. Wait for the right state

`metashare status` reports the state. Run it inside the application container. Use `-T` in scripts so no terminal is allocated.

```sh
docker compose exec -T app metashare status --json
```

| Exit code | `state` in JSON | Meaning | Next step |
|---|---|---|---|
| 4 | `starting` (or `unavailable`) | The server is starting, applying migrations, or cannot reach its database | Wait and repeat. Check `docker compose logs app` if it lasts more than a few minutes |
| 6 | `awaiting_setup` | Ready, but initial setup is pending | [Complete setup](#7-complete-setup-without-a-browser) |
| 0 | `ready` | Configured and ready for sign-in | [Verify](#8-verify-over-https) |

```json
{"state":"starting","version":"0.1.0-rc.1"}
{"state":"awaiting_setup","setup":"pending","version":"0.1.0-rc.1"}
{"state":"ready","setup":"complete","version":"0.1.0-rc.1"}
```

A loop that waits until the server leaves the starting state:

```sh
until docker compose exec -T app metashare status --json; [ $? -ne 4 ]; do sleep 5; done
```

All commands share one table of exit codes: 0 success or ready, 1 failure, 2 invalid input, 3 setup already complete, 4 starting or database unavailable, 5 setup code rejected or not revealable, 6 awaiting setup, 7 not available in this build (no command uses it now), 8 backup damaged, 9 backup incompatible, 10 confirmation required, 11 share in use. [Backups and restore](#backups-and-restore) lists them per backup command. Every command has `--help` and `--json`. JSON output never contains secrets. `docker compose ps` also shows the application as `healthy` once it is ready (setup pending or complete).

## 7. Complete setup without a browser

Setup creates the first Administrator, activates the built-in Standard metadata profile, and invalidates the setup code in one transaction. The defaults are invitation-only registration, optional email addresses, no SMTP needed, and artwork disabled. You can also complete setup in the web wizard at the public address with the same code.

### Get the setup code

With an empty `secrets/setup_code`, retrieve the generated code explicitly. It is printed only by this command, only while setup is pending, and only as a bare line on standard output so a script can capture it.

```sh
umask 077
docker compose exec -T app metashare setup code > setup-code
```

With a code in `secrets/setup_code`, use that file instead. `setup code` never reveals a configured code (exit 5).

### Option A: standard input

Build the setup document from protected files with `jq` and pipe it into `setup init`. Nothing secret appears on a command line.

```sh
umask 077
openssl rand -base64 24 > admin-password
jq -n --rawfile c setup-code --rawfile p admin-password \
  '{setupCode: ($c | rtrimstr("\n")), shareName: "My Share",
    administrator: {username: "admin", password: ($p | rtrimstr("\n"))}}' \
  | docker compose exec -T app metashare setup init --input - --json
```

The document has the same fields as the web wizard: `setupCode`, `shareName`, `administrator` (`username`, `password`, optional `email` and `displayName`), and optional `settings`. Use your own password file instead of generating one if you prefer. Keep `admin-password` in your password manager and delete the local copies afterwards.

### Option B: files

Mount the files read-only into a one-off container. The files must be readable by the container user, so place them, mode 0644, in a directory that only you can read.

```sh
install -d -m 0700 setup-input
install -m 0644 setup-code setup-input/code
(umask 022 && openssl rand -base64 24 > setup-input/password)
docker compose run --rm --no-deps -T \
  -v "$PWD/setup-input/code:/run/setup/code:ro" \
  -v "$PWD/setup-input/password:/run/setup/password:ro" \
  app setup init --setup-code-file /run/setup/code --share-name "My Share" \
  --admin-username admin --admin-password-file /run/setup/password --json
```

Options: `--admin-email`, `--registration` (`invitation`), `--email-policy` (`optional` or `disabled`). Any file option accepts `-` for standard input, once per command.

### Result

```json
{"result":"configured","shareName":"My Share","administrator":"admin","signInUrl":"https://metashare.example.com/"}
```

| Exit code | Meaning |
|---|---|
| 0 | Setup complete |
| 2 | Invalid input. The JSON error lists each field that needs attention |
| 3 | The share is already set up. Nothing was changed |
| 4 | The server is still starting. Wait and retry |
| 5 | The setup code is not valid |

Afterwards `status` exits 0 and `setup code` exits 3. Delete `setup-code` and `setup-input/`.

## 8. Verify over HTTPS

```sh
docker compose exec -T app metashare status
docker compose exec -T app metashare version
curl -fsS https://metashare.example.com/api/web/bootstrap
```

The bootstrap document reports `"setup":"complete"` and the share name. Then sign in at the public address as the Administrator.

**Check the public URLs.** In the web app, create an invitation under **Administration** and open **Account → API keys**: the invitation link must start with `https://metashare.example.com/join#` and the API base URL must be `https://metashare.example.com/api/`. Without a browser, the same check through the web app's own API (private, used here for verification only):

```sh
jq -n --rawfile p admin-password '{username: "admin", password: ($p | rtrimstr("\n"))}' \
  | curl -fsS -c cookies -H 'Content-Type: application/json' --data-binary @- \
      https://metashare.example.com/api/web/session > session.json
curl -fsS -b cookies https://metashare.example.com/api/web/account/api-keys
curl -fsS -b cookies -H "X-Metashare-CSRF: $(jq -r .csrfToken session.json)" -H 'Content-Type: application/json' \
  -d '{"role":"reader"}' https://metashare.example.com/api/web/admin/invitations
rm cookies session.json
```

The second command prints `apiBaseUrl`. The third creates a Reader invitation and prints its `link`. If either shows `http://` or another host, correct `METASHARE_PUBLIC_URL` and run `docker compose up -d`. The invitation is a real one: revoke it under **Administration** or let it expire if you do not use it.

## Emergency Administrator recovery

When an Administrator has lost their password and their recovery codes, and no other Administrator can issue a temporary code, reset the password from the server console. The command works only for an existing Administrator. It never creates an account or changes a role.

```sh
printf '%s\n' 'a new long passphrase' | docker compose exec -T app metashare admin recover --username founder --password-file - --json
```

Standard input keeps the password out of the process list. To keep it out of shell history as well, pipe it from a protected file (`docker compose exec -T app metashare admin recover --username founder --password-file - < new-password`). The command ends every session of that Administrator, invalidates their recovery and backup codes, logs the event with the server console as source, and notifies the other Administrators. Their authenticator stays enrolled. Add `--reset-2fa` only when the authenticator is lost too; the Administrator must then enroll a new one at the next sign-in. Exit codes: 0 recovered, 1 not an existing Administrator, 2 invalid input or a password that breaks the password rules, 6 setup still pending.

## Backups and restore

`backup create` writes one file with a consistent copy of the whole database while the share keeps serving requests: accounts, settings, the profile, the catalog, scheduled deadlines, the administration log, the share logo, and which images each record and member uses. It also contains the application's own keys, which protect sign-in cookies and encrypt 2FA secrets and the SMTP password, so a restore on a new server needs nothing else from the old one. It does not contain `.env`, the `secrets/` directory, the object storage credentials, or the images in object storage; keep those as described in [step 3](#3-create-the-protected-files).

**Treat every backup file as a secret.** It is not encrypted and holds password hashes, 2FA secrets, and email addresses. Metashare creates it readable only by the application user (mode 0600) in `/data/backups`, which is the host directory `backups/` (`METASHARE_BACKUP_DIR`). Encrypt it before it leaves the server, for example with your off-site backup tool, and delete old files with your own retention. Metashare has no built-in scheduler; run the command from cron or a systemd timer.

### Create and verify

```sh
docker compose exec -T app metashare backup create --json
docker compose run --rm --no-deps -T app backup verify /data/backups/metashare-backup-20270301T090000Z.zip \
  --sha256 3f5c...e1 --json
```

`backup create` prints the file name, size, SHA-256, creation time, version, and row counts, and nothing secret. Options: `--output-dir DIR` (default `/data/backups`; the file is named `metashare-backup-<UTC time>.zip`) or `--output-file PATH`; `--output-file -` writes the file to standard output for a pipe into your own tool, with messages on standard error:

```sh
docker compose exec -T app metashare backup create --output-file - | age -r age1... > metashare-$(date +%F).zip.age
```

`backup verify FILE` needs no database and does not touch the share. It checks the seal at the end of the file, a SHA-256 over every byte before it, so any change to the file is detected; then the file structure, every part's checksum and row count, and whether this version can restore it, and lists the migrations a restore would apply. `--sha256 HASH` also compares the whole file with the checksum `backup create` reported, which proves a copy is complete. Run it after every copy to off-site storage. To verify on another machine, run the image directly: `docker run --rm -v "$PWD:/b:ro" ghcr.io/datavisionzero/pacanido-metashare:<version> backup verify /b/<file> --json`.

### Restore

A restore replaces the entire share with the backup and never merges. It needs the server stopped, because the share serves no requests during a restore, and runs through `docker compose run`:

```sh
docker compose stop app
docker compose run --rm --no-deps -T app backup restore /data/backups/metashare-backup-20270301T090000Z.zip --json
docker compose up -d app
docker compose exec -T app metashare status --json
```

- On a database that already holds a share, add `--replace-existing`. Without it the command exits 10 and changes nothing. An empty database, or one where setup is still pending, needs no confirmation.
- The command first warns that **accounts deleted and API keys revoked since the backup was created may reappear**. Review them before reopening the share.
- A backup from an older version restores and is migrated forward in the same step; the report lists `migrationsApplied`. A backup from a newer version, or from a different build of the same version, is refused with exit 9. Update Metashare first.
- If anything fails, the restore changes nothing: it runs in one database transaction.

**After a restore:**

- Setup stays closed and every account keeps its password and second factor.
- Every restored session has ended (`sessionsEnded`).
- Every restored API key is revoked permanently (`apiKeysRevoked`); members create new keys. For a planned move to a new server, add `--keep-api-keys` so integrations keep working.
- The share is **under review**: only Administrators can sign in, with their restored second factor or through [emergency recovery](#emergency-administrator-recovery). Other members, their API keys, and new registrations are refused with the code `share_under_review`. Deadlines that passed while the share was down (account deletions, suspension ends, review timers) run once the server starts, except that automatic approval of members' contributions waits for the reopening.
- After reviewing accounts and credentials, an Administrator reopens the share for all members: `POST /api/web/admin/restore-review/reopen` with an Administrator's web session (`GET /api/web/admin/restore-review` shows the state). The administration log records the restore and the reopening.

The report also names the post-restore steps that ran (`postRestoreSteps`) and the number of stored image files the backup knows (`imageFiles`).

**Images after a restore.** The image files themselves stay in object storage and are not part of the backup. Keep the same bucket and storage credentials in `.env`, then verify the connection again as an Administrator (`POST /api/web/admin/storage/verify`). Stored images are delivered at once, but the restored share shows the connection as not verified until it has checked the connection itself, and switching artwork or profile pictures on waits for that check. Shortly after the server starts, Metashare compares the restored database with the bucket:

- An image the backup knows but the bucket no longer holds, for example because the backup is older than the 30-day deletion delay, is listed for Administrators at `GET /api/web/admin/images/missing` with the records and profile pictures that used it. The records stay readable without it; contributors can upload the image again.
- A file in the bucket that the restored share does not know, for example an image uploaded after the backup was created, is removed 30 days after the check first found it. Restoring a newer backup within that time keeps it.

If object storage is unreachable at that moment, the check retries every hour.

### Move to a new server or a new PostgreSQL major version

1. On the old server, `backup create`, then `backup verify --sha256` on the copied file.
2. On the new server, install as in steps 1 to 5, with the same release, but do not run setup. For a PostgreSQL major upgrade on the same server, keep `.env` and `secrets/`, run `docker compose down`, remove only the database volume (`docker volume rm <project>_pgdata`), update to the release that pins the new major version, and run `docker compose up -d postgres`.
3. Restore as above, with `--keep-api-keys` for a planned move, and start the application.

### Updates and rollback

Before every update, run `backup create` and `backup verify`. There is no in-place downgrade, even when the schema did not change. To return to the earlier release after an update, set the earlier `METASHARE_IMAGE`, stop the application, restore the backup from before the update with `--replace-existing`, and start it again. Everything that changed after the backup is lost. Without such a backup, rollback is impossible.

If an update stops at startup with a failed migration, the failed migration left no trace, because each migration runs in its own transaction, but migrations of the same update that ran before it stay applied, and the previous release refuses a schema it does not know. Keep the new release stopped, report the failure, and either wait for a fixed release or roll back as above with the backup from before the update.

### Exit codes

| Code | `backup create` | `backup verify` | `backup restore` |
|---|---|---|---|
| 0 | Backup written | Intact and restorable by this version | Restored |
| 1 | Database error, or a table this version does not know | — | Database error or failed migration; nothing changed |
| 2 | Invalid options, missing directory, or existing file | Missing or unreadable file | Missing or unreadable file |
| 4 | Database unavailable, or the server is still migrating | — | Database unavailable |
| 8 | — | Damaged: structure, checksum, row count, or `--sha256` mismatch | Damaged file |
| 9 | — | Newer format or version, or a different build | Newer format or version, or a different build |
| 10 | — | — | The target holds a share and `--replace-existing` is missing |
| 11 | A migration or a restore is running | — | The server is running, or another restore or a migration holds the lock |

## Safe reruns

Everything above can be repeated against a configured share without changing it.

- `docker compose up -d` again only recreates containers whose configuration changed. The database volume stays.
- `docker compose restart`, `docker compose down` followed by `docker compose up -d`, or a new image never reopens setup, even when `secrets/setup_code` still holds a code.
- `setup init` against a configured share exits 3 and changes nothing: no second Administrator, no reset credentials, no changed settings or catalog data. This holds with the original code, with a code from the configuration, and with a wrong code.
- `status` exits 0 for a configured share, so an agent can confirm the state before doing anything else.

`docker compose down --volumes` deletes the database. Never use it on a share you want to keep.

## Selecting a version

`compose.yaml` of each release pins `ghcr.io/datavisionzero/pacanido-metashare:<version>` to that release. Image tags carry the version without the leading `v` of the Git tag, for example `0.1.0-rc.1`. The moving tags `latest` (newest stable release) and `rc` (newest release candidate) exist, but pin an exact version in production.

To select another version, set it in `.env` and apply it:

```sh
METASHARE_IMAGE=ghcr.io/datavisionzero/pacanido-metashare:0.1.0-rc.2
```

```sh
docker compose pull app
docker compose up -d
docker compose exec -T app metashare version
```

Startup applies pending migrations automatically. There is no in-place downgrade: returning to an earlier version needs a backup from before the update (see [Updates and rollback](#updates-and-rollback)). Read the release notes first. A release that changes the PostgreSQL major version says so; move as in [Move to a new server or a new PostgreSQL major version](#move-to-a-new-server-or-a-new-postgresql-major-version).

## Building the image locally from a tag

```sh
git clone --depth 1 --branch v0.1.0-rc.1 https://github.com/datavisionzero/pacanido-metashare.git metashare-src
docker build -t metashare:0.1.0-rc.1 --build-arg METASHARE_VERSION=0.1.0-rc.1 metashare-src
```

Then set `METASHARE_IMAGE=metashare:0.1.0-rc.1` in `.env` and run `docker compose up -d`. `metashare version` reports the version given as `METASHARE_VERSION`. The build needs only Docker. It builds the web app and the server inside the build and restores dependencies from the lock files. The default target is the release image. The `testhost` target is a test image with a private fixture host and must never serve a real share.

## Trying it locally without a domain

The same files run on a workstation with a locally trusted certificate from Caddy's internal authority:

```sh
CADDY_TLS=internal
CADDY_BIND_ADDRESS=127.0.0.1
CADDY_HTTP_PORT=18480
CADDY_HTTPS_PORT=18443
METASHARE_DOMAIN=metashare.test
METASHARE_PUBLIC_URL=https://metashare.test:18443/
```

After `docker compose up -d`, copy the root certificate and use it for every request, without `--insecure`:

```sh
docker compose cp caddy:/data/caddy/pki/authorities/local/root.crt ./root.crt
curl -fsS --cacert root.crt --resolve metashare.test:18443:127.0.0.1 https://metashare.test:18443/api/web/bootstrap
```

Before testing a build that has no published image yet, build it from the checkout (`docker build -t metashare:local .`) and set `METASHARE_IMAGE=metashare:local`. Remove the trial with `docker compose down --volumes`.

## Not available yet

| Feature | State in this version |
|---|---|
| SMTP | Not supported yet. Setup works without it |
| Prebuilt image on GHCR | Published by the release workflow from the first release tag. Until then, build locally |

## Verification of this guide

The ops suite (`scripts/extended-tests.sh ops`, in [tests/ops/](../tests/ops/)) performs this installation in disposable Compose projects on a development machine with Docker alone. It copies `deploy/` and `example.env` the way [step 1](#1-get-the-deployment-files) and [step 2](#2-configure) describe, creates the protected files as in [step 3](#3-create-the-protected-files), and runs both proxy modes: bundled Caddy with Caddy's internal authority, and the existing-proxy mode behind a throwaway nginx on the edge network. It executes, as documented: `docker build` of the release and testhost targets, `docker compose config`, `up -d`, `restart`, `down`, `down --volumes`, `exec -T app metashare status --json`, `setup code` (also with `--output-file` and `--json`), `setup init --input -` from standard input, `setup init` with file options through `docker compose run`, `version`, every command's `--help`, and the HTTPS checks of [step 8](#8-verify-over-https) with the locally trusted root certificate. It also checks private PostgreSQL, published ports, the missing access log, forwarded-header trust, secrets in output and logs, and the reruns of [Safe reruns](#safe-reruns). In the existing-proxy share it also runs [Backups and restore](#backups-and-restore): `backup create --json` in the running container while requests arrive, `--output-file`, `backup verify --sha256` through `docker compose run`, the refusals of `backup restore` while the server runs (exit 11) and without `--replace-existing` (exit 10), `docker compose stop app`, removing the database volume, `backup restore` into the fresh volume, `up -d app`, the ended session, and the reopening over HTTPS. The run on 2026-12-14 passed on OrbStack (Docker 29.8, Compose 5.5, arm64).

The remaining commands of this guide were executed by hand on 2026-12-14 with the local values of [Trying it locally](#trying-it-locally-without-a-domain), word for word apart from the domain and the `curl --cacert root.crt --resolve` options: the setup-code capture, Option A, Option B (as a rerun, exit 3), the status wait loop, the `curl` checks of step 8 with `jq` and `--data-binary @-`, `docker build` with `METASHARE_VERSION` and switching `METASHARE_IMAGE` between two locally built versions with `docker compose up -d` and `metashare version`, and `docker network connect --ip` for a proxy container on the edge network.

Not executed yet, because no release exists: `git clone --branch <tag>`, `docker compose pull` from GHCR, and switching between published versions. The `install -d` for `/opt/metashare` ran without `sudo` in a scratch directory. `sudo install -d -o 1654 -g 1654 backups` was not executed because it needs root; the suite gives the directory to user 1654 with a root container instead and then writes backups into it. The ops suite with the backup steps passed on 2026-12-15. Not exercised: the `age` pipe (any tool reading standard input works the same way), verifying with `docker run` on another machine, an actual PostgreSQL major upgrade (no release pins a second major version yet), and rollback between two published releases. Trusting a proxy on the host through the edge gateway address (`10.84.84.1`) is documented but not exercised: the suite trusts a proxy container with a fixed address and sends the untrusted requests from the host. The steps against a real domain with a public certificate (`CADDY_TLS=acme`) need a public server and are outside the local test policy.
