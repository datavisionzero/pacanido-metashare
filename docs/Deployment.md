# Deploying pacanido Metashare

Install an empty share with Docker Compose and either bundled Caddy or an existing reverse proxy. This guide covers the web wizard, unattended setup and recovery. For a community start at [Prerequisites](#prerequisites). For an existing installation see [Updates](#updates) and check [client compatibility](api/integration-guide.md#client-limitations) before changing versions.

## A share of your own

For a private library, run one ordinary share with only the first Administrator account. Keep registration invitation-only and issue no invitations. You need no second account or SMTP server. You can invite members later. The share still needs an HTTPS address that the server container and the Mac can resolve and trust. See [the design decision](decisions/0049-hash-index.md).

1. Check the [prerequisites](#prerequisites) and [client versions](api/integration-guide.md#client-limitations). For local matching with a bound library, use the checkout and compatible clients. Follow [steps 1–4](#1-get-the-deployment-files). Skip [step 5](#5-object-storage-for-member-images) unless you want artwork or profile pictures.
2. [Start the share](#6-start) and wait for `awaiting_setup`. [Retrieve the setup code](#get-the-setup-code). Either open the HTTPS address in your browser and finish the wizard or complete [step 8](#8-complete-setup-without-a-browser) in the shell. Keep the setup defaults below. Save the Administrator credentials securely.
3. Run only the first block of [step 9](#9-verify-over-https). It should report `setup: complete`. Skip the invitation check. The catalog starts empty.
4. [Install the clients](api/integration-guide.md#install-the-clients). Create [two keys](#connect-the-editor-and-server) using the browser **or** the shell. [Bind the server](api/integration-guide.md#bind-the-server), then [contribute a file from the Editor](api/integration-guide.md#editor-workflow). For the walkthrough use the two sample clips on this empty share.
5. Check the new title in the web catalog and **Rescan** in the Editor. Add the other encoding as a version of that title. Leave the server running. At the next successful index update the player should show the published video with both versions, even with the Editor closed.

**Why it works with one account.** The first account is an Administrator. With the setup defaults, ordinary catalog edits publish immediately and file matches are exact. Keep these settings for a one-member share.

| Setting | Keep | In the web app |
|---|---|---|
| `contributions.direct_publication` | on (default) | **Administration → Share settings → Catalog and moderation**, "Direct publication" |
| `matches.minimum_confirmations` | 0 (default) | **Administration → Share settings → Catalog and moderation**, "Minimum confirmations" |

### Limits of a one-member share

| Limit | What to do |
|---|---|
| An archival, a reactivation or a reassignment sent as a proposal needs a decision by another reviewer and stays pending | Use direct moderation in the web app, on the published or archived record. Archive, reactivate, remove a version or transfer a reserved OSHash with a written reason |
| An OSHash reserved for an archived video answers `hash_reserved` to the Editor | Open the archived video in the web app and reactivate it, or transfer the hash to the right video there. A reassignment request would stay pending |
| The Editor's key and the server's key share one daily allowance | Check usage and [raise the daily allowance](#large-libraries) if needed |
| A report on your own incorrect version would have no independent reviewer | Remove the file version through direct moderation and add it to the right video |
| Every match is exact, because its supplier is an Administrator | No confirmation is needed. A second key belonging to the same member cannot add independent evidence |
| Artwork and profile pictures need [object storage](#5-object-storage-for-member-images) | Configure it, or publish without images |

Direct moderation with a key, which would lift the first two limits for the Editor, is planned as a separate topic.

## Contents

- [A share of your own](#a-share-of-your-own) and [its limits](#limits-of-a-one-member-share)
- [What gets installed](#what-gets-installed)
- [Prerequisites](#prerequisites)
- [Inputs to prepare](#inputs-to-prepare)
- [1. Get the deployment files](#1-get-the-deployment-files)
- [2. Configure](#2-configure)
- [3. Create the protected files](#3-create-the-protected-files)
- [4. Choose the proxy mode](#4-choose-the-proxy-mode)
- [5. Object storage for member images](#5-object-storage-for-member-images)
- [6. Start](#6-start)
- [7. Wait for the right state](#7-wait-for-the-right-state)
- [8. Complete setup without a browser](#8-complete-setup-without-a-browser)
- [9. Verify over HTTPS](#9-verify-over-https)
- [Connect the Editor and server](#connect-the-editor-and-server)
- [Checking a share that is already configured](#checking-a-share-that-is-already-configured)
- [Safe reruns](#safe-reruns)
- [When a step fails](#when-a-step-fails)
- [The eight commands](#the-eight-commands)
- [Emergency Administrator recovery](#emergency-administrator-recovery)
- [Personal data requests](#personal-data-requests)
- [Backups and restore](#backups-and-restore)
- [Updates](#updates)
- [Rollback to an earlier release](#rollback-to-an-earlier-release)
- [Moving to a new PostgreSQL major version or a new server](#moving-to-a-new-postgresql-major-version-or-a-new-server)
- [Building the image locally from a tag](#building-the-image-locally-from-a-tag)
- [Trying it locally without a domain](#trying-it-locally-without-a-domain)
- [Verification of this guide](#verification-of-this-guide)

## What gets installed

| Service | Image | Role |
|---|---|---|
| `app` | `ghcr.io/datavisionzero/pacanido-metashare:<version>` or a local build | The server, the web app, and the `metashare` command line. Runs as the non-root user 1654 with a read-only root file system |
| `postgres` | `postgres:18-alpine` | The database, on the named volume `pgdata`. **PostgreSQL 18** is pinned. It is attached only to an internal network and publishes no port. It may use up to 256 MB of memory for `/dev/shm`, which parallel queries need ([decision 0036](decisions/0036-findings-of-the-first-nightly-run.md)) |
| `caddy` | `caddy:2.11-alpine` | Bundled proxy mode only. Terminates HTTPS with an automatic certificate, forwards to `app`, writes no access log |

The files live in [deploy/](../deploy/):

| File | Purpose |
|---|---|
| `compose.yaml` | `app` and `postgres`, networks, volumes, and secrets |
| `compose.caddy.yaml` | Adds Caddy (bundled proxy mode, the default) |
| `compose.proxy.yaml` | Publishes the application on a private address for an existing reverse proxy |
| `compose.storage.yaml` | Optional: connects S3-compatible object storage for member images |
| `Caddyfile` | Caddy configuration |
| `example.env` | Every input with an explanation. Copy it to `.env` |

The share always runs at the root of a domain or subdomain, such as `https://metashare.example.com/`. A path prefix such as `https://example.com/metashare/` is not supported. The web app and both APIs keep their own routes under that address.

## Prerequisites

- A Linux server with Docker Engine and the Docker Compose plugin (`docker compose version` must work). The ops suites run with Docker 29 and Compose 5 on 64-bit ARM and x86. Released images are built for `linux/amd64`. On another architecture [build the image locally](#building-the-image-locally-from-a-tag).
- A domain or subdomain whose DNS A record (and AAAA record, if the server has IPv6) points at the server. Set the records before the first start, because Caddy requests the certificate immediately.
- Bundled proxy mode: TCP ports 80 and 443 and UDP port 443 reachable from the internet and not used by another service.
- Existing proxy mode: a reverse proxy on the same server, or one that reaches it over a private network, that terminates HTTPS.
- Git to fetch the source, `curl` to check HTTPS, `openssl` to generate secrets and `jq` to read and write JSON.
- Shell access as a user who may run `docker`, and `sudo` to prepare the installation and backup directories.

## Inputs to prepare

Collect these before you start. An agent receives them from the operator; nothing else is needed.

| Input | Example in this guide | Where it goes |
|---|---|---|
| Public address | `https://metashare.example.com/` | `.env`: `METASHARE_PUBLIC_URL` and `METASHARE_DOMAIN` |
| Proxy mode | bundled Caddy | `.env`: `COMPOSE_FILE` |
| Share name | `My Share` | Setup |
| Administrator user name | `admin` | Setup |
| Image to install | `metashare:local` from this checkout or a published release | Step 1 and [Updates](#updates) |
| Optional object storage: endpoint, region, bucket | `https://storage.example.com`, `example-region`, `metashare-images` | `.env`, see [step 5](#5-object-storage-for-member-images) |
| Optional object storage keys, as two files | `/path/to/s3-access-key`, `/path/to/s3-secret-key` | Protected files |

The commands below use exactly these example values. Replace them with your own and nothing else. Passwords and the setup code are created on the server and never need to be typed.

**Run each command block as one unit.** A block exits 0 only when every command in it succeeded: its commands are joined with `&&`, and the waiting loops end with a check of the result. Paste a block as a whole or run it with `sh -c`, and act on that one exit status. Do not add `set -e`, which closes an interactive shell at the first error.

## 1. Get the deployment files

Choose one source for a **new** installation. Use a fresh directory, here `/opt/metashare`. Keep it separate from the source checkout. If you have an existing share, follow [Updates](#updates) instead.

### From this checkout

This branch targets 0.1.0-rc.4. You can use its hash index and Contribution draft 4 before the candidate is published. With a clean checkout of this version, run the second block from the repository root. To fetch the development branch first, use a fresh directory.

```sh
git clone --depth 1 https://github.com/datavisionzero/pacanido-metashare.git metashare-src &&
  cd metashare-src
```

```sh
test ! -e /opt/metashare &&
  docker build --tag metashare:local . &&
  sudo install -d -m 0755 -o "$USER" /opt/metashare &&
  cp deploy/Caddyfile deploy/compose.yaml deploy/compose.*.yaml deploy/example.env /opt/metashare/ &&
  cd /opt/metashare
```

The default build reports `0.1.0-dev`. Keep `METASHARE_IMAGE=metashare:local` in step 2 and use the local start command in step 6. Record the source revision with `git rev-parse HEAD` in the checkout for later updates.

### From a published release

Download `metashare-deploy-<version>.tar.gz` and `SHA256SUMS` from the [release you choose](https://github.com/datavisionzero/pacanido-metashare/releases). [Verify the checksum](Releases.md#selecting-a-version-operators) and extract the archive. Its `metashare-<version>/` directory contains the Compose files, `Caddyfile` and `example.env`. The Compose file pins the release image.

Use the deployment guide from the matching Git tag. For example, [Metashare 0.1.0-rc.3](https://github.com/datavisionzero/pacanido-metashare/blob/v0.1.0-rc.3/docs/Deployment.md) uses Remote lookup and Contribution draft 3.

Run the remaining commands in the installation directory so Compose finds `.env` and the Compose files.

## 2. Configure

<!-- ops-test: configure -->
```sh
[ -e .env ] || cp example.env .env
```

Edit `.env` with your [inputs](#inputs-to-prepare). It holds no secrets. Set `METASHARE_PUBLIC_URL` and `METASHARE_DOMAIN` to your own address. **For the checkout build add the following line** so Compose uses the image you just built. For a published release leave this override unset.

```dotenv
METASHARE_IMAGE=metashare:local
```

| Input | Example | Meaning |
|---|---|---|
| `COMPOSE_FILE` | `compose.yaml:compose.caddy.yaml` | Proxy mode and optional object storage. See [step 4](#4-choose-the-proxy-mode) and [step 5](#5-object-storage-for-member-images) |
| `COMPOSE_PROJECT_NAME` | `metashare` | Prefix of containers, volumes, and networks. Keep it stable: the database volume is named after it |
| `METASHARE_PUBLIC_URL` | `https://metashare.example.com/` | Public root address. Invitation links, redirects, secure cookies, and the API base URL use it. Include a port only if it is not 443 |
| `METASHARE_DOMAIN` | `metashare.example.com` | Host name of the public address. Caddy requests the certificate for it (bundled mode only) |
| `METASHARE_IMAGE` | unset | Image override. Unset uses the version pinned in `compose.yaml`. See [Updates](#updates) |
| `METASHARE_SECRETS_DIR` | `./secrets` | Directory of the protected files |
| `METASHARE_BACKUP_DIR` | `./backups` | Host directory mounted at `/data/backups` for the backup commands |
| `CADDY_TLS` | `acme` | `acme` for a public certificate, `internal` for Caddy's local certificate authority (local trials only) |
| `CADDY_BIND_ADDRESS`, `CADDY_HTTP_PORT`, `CADDY_HTTPS_PORT` | `0.0.0.0`, `80`, `443` | Where Caddy listens on the host |
| `APP_BIND_ADDRESS`, `APP_PORT` | `127.0.0.1`, `8080` | Existing proxy mode: private address of the application |
| `METASHARE_TRUSTED_PROXIES` | `10.84.84.1` | Existing proxy mode: addresses whose forwarded headers the application trusts |
| `METASHARE_EDGE_SUBNET`, `METASHARE_CADDY_ADDRESS` | `10.84.84.0/24`, `10.84.84.10` | Network between proxy and application. Change both only if the subnet overlaps a network on the host |

`example.env` explains every input in place. Compose stops with a message naming the variable when a required input is missing, for example `METASHARE_PUBLIC_URL`. Check the result without starting anything:

```sh
docker compose config --quiet
```

## 3. Create the protected files

Secrets reach the containers as Compose secrets, which are files mounted at `/run/secrets/`. They never appear in `.env`, in command arguments, in image layers, or in the container environment (`docker inspect` shows only the file paths).

<!-- ops-test: protected-files -->
```sh
install -d -m 0700 secrets &&
  { [ -s secrets/db_password ] || (umask 022 && openssl rand -hex 24 > secrets/db_password); } &&
  { [ -e secrets/setup_code ] || (umask 022 && : > secrets/setup_code); } &&
  sudo install -d -m 0700 -o 1654 -g 1654 backups
```

Each line leaves an existing file alone, so the block is safe to repeat. Never generate `secrets/db_password` a second time: PostgreSQL stores the password in its volume at the first start, and a new file breaks the connection.

| File | Content |
|---|---|
| `secrets/db_password` | The PostgreSQL password |
| `secrets/setup_code` | Optional one-time setup code. **Empty** means the server generates a code that you retrieve with `metashare setup code`. To supply your own, write it instead: `(umask 022 && openssl rand -hex 12 > secrets/setup_code)` |
| `backups/` | Backup files, owned by the application user 1654 |

**Why the files are mode 0644 inside a 0700 directory.** Each container reads its secrets under its own user (the application as 1654, PostgreSQL as 70), so the files must be readable by those users. The directory, readable only by you, keeps other users of the host away from them.

**Keep the server configuration yourself.** Copy `.env` and the `secrets/` directory to your own safe storage. A backup of the share does not contain them: the domain, the database password, the proxy mode, and the object storage credentials stay outside. Member images are not part of the backup either; see [step 5](#5-object-storage-for-member-images).

## 4. Choose the proxy mode

### Bundled Caddy (default)

<!-- ops-test: env-caddy -->
```sh
COMPOSE_FILE=compose.yaml:compose.caddy.yaml
CADDY_TLS=acme
METASHARE_PUBLIC_URL=https://metashare.example.com/
METASHARE_DOMAIN=metashare.example.com
```

- Caddy is the only service with published ports (80, 443, and 443/UDP for HTTP/3). The application and PostgreSQL publish none.
- Caddy obtains and renews the certificate for `METASHARE_DOMAIN` automatically and redirects HTTP to HTTPS. Its certificates live in the `caddy_data` volume. Keep that volume across updates.
- Caddy writes no access log. The [Caddyfile](../deploy/Caddyfile) has no `log` directive. Do not add one.
- **Client addresses.** Caddy replaces any `X-Forwarded-For` header from the client with the client's real address. The application trusts forwarded headers only from Caddy's fixed address `METASHARE_CADDY_ADDRESS`, so sign-in throttling uses the real client address and a forged header cannot bypass it. Nothing to configure.

### Existing reverse proxy

Use this mode when another proxy (Traefik, Nginx Proxy Manager, nginx, or your own Caddy) already owns ports 80 and 443.

<!-- ops-test: env-proxy -->
```sh
COMPOSE_FILE=compose.yaml:compose.proxy.yaml
METASHARE_PUBLIC_URL=https://metashare.example.com/
APP_BIND_ADDRESS=127.0.0.1
APP_PORT=8080
METASHARE_TRUSTED_PROXIES=10.84.84.1
```

- The stack publishes no public HTTP or HTTPS port. The application listens on `APP_BIND_ADDRESS:APP_PORT` over plain HTTP for your proxy. Never bind a public address.
- Your proxy terminates HTTPS for the public address at the root of the domain and forwards everything under `/` to the application, without a path prefix. It must keep the `Host` header, append the client address to `X-Forwarded-For`, and set `X-Forwarded-Proto: https`. An nginx example for a proxy on the same host (the ops suite runs the same directives with `proxy_pass http://app:8080` from a container on the edge network):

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
  - A proxy container attached to the edge network (`<COMPOSE_PROJECT_NAME>_edge`) with a fixed address, for example `docker network connect --ip 10.84.84.20 metashare_edge my-proxy`, is trusted with that address. It then forwards to `http://app:8080`. The ops suites use this setup.
  - Compose refuses to start this mode without the setting and names it.
- Your proxy should not write access logs that contain query strings, or should drop them, because third-party clients may put tokens in URLs.

## 5. Object storage for member images

Catalog artwork and member profile pictures live only in S3-compatible object storage, never on the server's disk. The storage is optional: without it the share runs, the share logo (stored in the database) works, and artwork and profile pictures stay disabled. You can add it before the first start or later, followed by `docker compose up -d`.

**Provider.** Metashare uses only basic S3 object operations (upload, read, list, delete) with AWS Signature Version 4: no multipart uploads, no presigned links, no object versioning or object lock, and no provider-specific extensions. [Bunny Storage](https://docs.bunny.net/storage/s3) is the reference provider; other S3-compatible services work without a compatibility assurance. Whatever the provider:

- **Keep the bucket private.** Do not attach a CDN, pull zone, website hosting, or public access policy. Metashare is the bucket's only client: it checks each viewer's permission and streams the image itself. The connection test fails with `bucket_public` when the bucket serves files without a signature.
- **Replicate it across at least two regions.** Member images are not part of the share's backup, which keeps only their IDs and record associations, so the provider's replication is their only safeguard.
- **Use it for this share only**, with credentials that can upload, read, list, and delete in this bucket.

### Bunny Storage

Bunny Storage offers its S3-compatible API only on storage zones created with it. Following [Bunny's S3 documentation](https://docs.bunny.net/storage/s3) (a public preview at the time of writing):

1. In the bunny.net dashboard, open **Storage → Add Storage Zone**. Enter a name of at least four letters, digits, or dashes, for example `metashare-images`. The zone name is the bucket name.
2. Turn on **S3 Compatibility**. It can only be chosen when the zone is created; an existing zone without it cannot be switched over.
3. Choose the main region and at least one **replication region**. Replication cannot be added to the S3 API of an existing zone later, so decide now.
4. Do **not** connect a pull zone. A pull zone is Bunny's CDN and would serve the files publicly.
5. Open the zone's **Access** tab. For the S3 API the **access key is the zone name** and the **secret key is the zone password**. Store the password as a file in your password manager or on the server, never in a command line.

The values for `.env`:

| Input | Bunny Storage value |
|---|---|
| `METASHARE_S3_ENDPOINT` | `https://<region>-s3.storage.bunnycdn.com`, with the main region's code, for example `https://de-s3.storage.bunnycdn.com` (Frankfurt). Other codes: `ny`, `la`, `sg`, `syd`, `uk`, `se`, `jh` |
| `METASHARE_S3_REGION` | The same region code, for example `de` |
| `METASHARE_S3_BUCKET` | The zone name |
| `METASHARE_S3_PATH_STYLE` | `true` (the default) |

Bunny limits a zone to 500 requests per second, far above what a community share needs. The live check of the reference provider is described in the [release policy](../Vision.md#releases-and-updates); it runs only with credentials for a dedicated test zone.

### Configuration

Add `compose.storage.yaml` to `COMPOSE_FILE` and set the endpoint, region, and bucket in `.env`:

<!-- ops-test: env-storage -->
```sh
COMPOSE_FILE=compose.yaml:compose.caddy.yaml:compose.storage.yaml
METASHARE_S3_ENDPOINT=https://storage.example.com
METASHARE_S3_REGION=example-region
METASHARE_S3_BUCKET=metashare-images
```

In existing proxy mode the first line is `COMPOSE_FILE=compose.yaml:compose.proxy.yaml:compose.storage.yaml`. Put the two keys into protected files. Copy them from the files you received, so they never appear on a command line or in the shell history:

<!-- ops-test: storage-keys -->
```sh
{ cmp -s /path/to/s3-access-key secrets/s3_access_key || (umask 022 && cp /path/to/s3-access-key secrets/s3_access_key); } &&
  { cmp -s /path/to/s3-secret-key secrets/s3_secret_key || (umask 022 && cp /path/to/s3-secret-key secrets/s3_secret_key); }
```

The block copies a key only when it differs from the protected file, so a rerun leaves the file alone. To type a key instead, run `(umask 022 && cat > secrets/s3_secret_key)`, paste the key, and press Ctrl-D. Both forms write into an existing file in place. Do not replace a secret file with a new one (for example with `install` or `mv`) while the share runs: Docker mounts the file itself, and the running containers keep seeing the old, deleted file. After changing a key, run `docker compose up -d --force-recreate app`.

| Input | Meaning |
|---|---|
| `METASHARE_S3_ENDPOINT` | HTTPS address of the provider's S3 API |
| `METASHARE_S3_REGION` | Region name used for request signing |
| `METASHARE_S3_BUCKET` | The bucket (storage zone) name |
| `METASHARE_S3_PATH_STYLE` | `true` (default) for `https://endpoint/bucket/key` addresses, `false` for `https://bucket.endpoint/key` |
| `secrets/s3_access_key`, `secrets/s3_secret_key` | The keys. They reach the application as files (`METASHARE_S3_ACCESS_KEY_FILE`, `METASHARE_S3_SECRET_KEY_FILE`) and never enter the database, the backup, the web app, or the logs |

Compose stops with a message naming the variable when one of the three values is missing. An incomplete configuration in the application environment (for example a key file without an endpoint) stops the application at start with a message that names only the missing variables.

**Verify.** Setup checks the connection with signed requests: upload, read, list, an anonymous read that must fail, and deletion of a test object under `metashare-verification/`. When the check passes, setup enables artwork and profile pictures. [Step 9](#9-verify-over-https) shows the state. Afterwards an Administrator reruns the check and sees the state, the connection details without keys, and the usage on the administration page, or through `POST /api/web/admin/storage/verify` and `GET /api/web/admin/storage`. `state` is `not_configured`, `unverified`, `available`, or `unreachable`. When the storage is unreachable, records stay readable without images, uploads fail with `storage_unavailable`, and the status reports the failure until a request succeeds again. After changing the endpoint, region, bucket, or keys, run the check again: until it passes for the new connection, artwork and profile pictures cannot be switched on.

**Deletion.** Metashare deletes a stored file 30 days after its last reference ended, so a restore of a backup up to 30 days old finds its images. Replaced and removed profile pictures are deleted at once. A daily sweep also removes files under `images/` and `thumbnails/` that Metashare does not know, 30 days after it first saw them, for example after a restore of an older backup. Do not put other data in this bucket.

## 6. Start

**Local image.** Use this block for the checkout build. Compose will fetch missing dependencies.

<!-- ops-test: start-local -->
```sh
docker compose up -d
```

**Published image.** For a released version, pull the pinned images and start them.

<!-- ops-test: start -->
```sh
docker compose pull && docker compose up -d
```

`docker compose up -d` returns once the containers are created. The application then waits for PostgreSQL, applies all pending database migrations, and prepares the setup code before it listens. A failed migration stops the application with a nonzero status and one log line naming the migration and the cause (`docker compose logs app`). Logs never contain secrets, setup codes, or lookup hashes.

## 7. Wait for the right state

`metashare status` reports the state. Run it inside the application container. Use `-T` in scripts so no terminal is allocated.

<!-- ops-test: wait -->
```sh
app=$(docker compose ps -q app) && restarts=$(docker inspect -f '{{.RestartCount}}' "$app") && rc=4 || rc=1
i=0
while [ "$rc" -eq 4 ] && [ "$i" -lt 120 ]; do
  [ "$i" -eq 0 ] || sleep 5; i=$((i + 1))
  docker compose exec -T app metashare status --json; rc=$?
  [ "$(docker inspect -f '{{.RestartCount}}' "$app")" = "$restarts" ] || { echo "The application restarted: see docker compose logs app" >&2; rc=1; }
done
[ "$rc" -ne 4 ] || echo "Still starting after 10 minutes: see docker compose logs app" >&2
[ "$rc" -eq 0 ] || [ "$rc" -eq 6 ]
```

The block asks every 5 seconds while the server is starting (exit 4), for at most 10 minutes. It exits 0 when the share is ready or awaiting setup. It exits nonzero when the application container restarts, for example after a failed migration, when `status` reports anything else, or when the share is still starting after 10 minutes. The last JSON line shows the state. The examples below use the candidate version. A default checkout build reports `0.1.0-dev`.

| Exit code | `state` in JSON | Meaning | Next step |
|---|---|---|---|
| 4 | `starting` or `unavailable` | The server is starting, applying migrations, or cannot reach its database | Wait and repeat. Check `docker compose logs app` if it lasts more than a few minutes |
| 6 | `awaiting_setup` | Ready, but initial setup is pending | [Complete setup](#8-complete-setup-without-a-browser) |
| 0 | `ready` | Configured and ready for sign-in | [Verify](#9-verify-over-https) |
| 1 | none | The container is not running, for example after a [failed migration](#when-a-step-fails) | `docker compose ps app` and `docker compose logs --tail 50 app` |

```json
{"state":"starting","version":"0.1.0-rc.4"}
{"state":"awaiting_setup","setup":"pending","version":"0.1.0-rc.4"}
{"state":"ready","setup":"complete","version":"0.1.0-rc.4"}
```

**Health and readiness endpoints.** The server answers two unauthenticated endpoints, also through the proxy at the public address. Monitoring can use them.

| Endpoint | Answer |
|---|---|
| `/healthz` | `200 {"status":"alive"}` whenever the server listens |
| `/readyz` | `200 {"status":"ready","setup":"pending"\|"complete","version":…}` after every migration is applied. `503` with `"status":"unavailable"` while PostgreSQL cannot be reached. The server does not listen before its migrations finish, so during startup the proxy answers `502` |

`docker compose ps` shows the application as `healthy` once `/readyz` succeeds (setup pending or complete).

## 8. Complete setup without a browser

Setup creates the first Administrator, activates the built-in Standard metadata profile, and invalidates the setup code in one transaction. The defaults are invitation-only registration, optional email addresses, no SMTP needed, and artwork enabled only with a verified object storage connection. You can also complete setup in the web wizard at the public address with the same code.

### Get the setup code

With an empty `secrets/setup_code`, retrieve the generated code explicitly. It is printed only by this command, only while setup is pending, and only as a bare line on standard output so a script can capture it.

<!-- ops-test: setup-code -->
```sh
umask 077 && docker compose exec -T app metashare setup code > setup-code.new && mv setup-code.new setup-code
```

With a code in `secrets/setup_code`, use that file instead (`cp secrets/setup_code setup-code`). `setup code` never reveals a configured code (exit 5), and after setup it exits 3 and leaves `setup-code` as it was.

### Choose the Administrator password

<!-- ops-test: admin-password -->
```sh
umask 077 && { [ -s admin-password ] || openssl rand -base64 24 > admin-password; }
```

Use your own password file instead if you prefer. Keep the password in your password manager.

### Option A: standard input

Build the setup document from the protected files with `jq` and pipe it into `setup init`. Nothing secret appears on a command line.

<!-- ops-test: setup-stdin -->
```sh
jq -n --rawfile c setup-code --rawfile p admin-password \
  '{setupCode: ($c | rtrimstr("\n")), shareName: "My Share",
    administrator: {username: "admin", password: ($p | rtrimstr("\n"))}}' \
  | docker compose exec -T app metashare setup init --input - --json
```

The document has the same fields as the web wizard: `setupCode`, `shareName`, `administrator` (`username`, `password`, optional `email` and `displayName`), and optional `settings`.

### Option B: files

Mount the files read-only into a one-off container. The files must be readable by the container user, so place them, mode 0644, in a directory that only you can read. Each file is mounted on its own. Docker resolves the path as root, so the directory can stay closed to other users; a mount of the whole directory would need the container user to read the directory itself. The block copies a file only when its content changed, so a rerun mounts files that nothing has touched. A Docker engine that runs in a virtual machine, such as Docker Desktop or OrbStack, may show a file replaced a moment earlier to a new container late.

<!-- ops-test: setup-files -->
```sh
install -d -m 0700 setup-input &&
  { cmp -s setup-code setup-input/code || install -m 0644 setup-code setup-input/code; } &&
  { cmp -s admin-password setup-input/password || install -m 0644 admin-password setup-input/password; } &&
  docker compose run --rm --no-deps -T \
    -v "$PWD/setup-input/code:/run/setup/code:ro" \
    -v "$PWD/setup-input/password:/run/setup/password:ro" \
    app setup init --setup-code-file /run/setup/code --share-name "My Share" \
    --admin-username admin --admin-password-file /run/setup/password --json
```

Options: `--admin-email`, `--registration` (`invitation` or `open`), `--default-role` (`reader` or `contributor`, the role of members who join through open registration), `--email-policy` (`disabled`, `optional`, or `required`), and `--smtp-password-file`. Every other setting of the web wizard goes in the `settings` object of an `--input` document, which the options above extend: `invitationValidityDays`, `smtp` (`host`, `port`, `security`, `username`, `senderAddress`), `minimumConfirmations`, `auditRetentionDays`, `artworkEnabled`, `directPublication`, `automaticApprovalEnabled`, `automaticApprovalHours`, `automaticApprovalWithPotentialDuplicates`, `correctionReminderHours`, `correctionCloseHours`, and `dailyApiLimits` per role (10,000 requests for every role by default). `metashare setup init --help` lists the fields. With `required`, setup sends a test message to the Administrator's email address and exits 2 without creating anything when it fails. Any file option accepts `-` for standard input, once per command.

### Result

```json
{"result":"configured","shareName":"My Share","administrator":"admin","signInUrl":"https://metashare.example.com/","warnings":[]}
```

| Exit code | Meaning |
|---|---|
| 0 | Setup complete |
| 2 | Invalid input. The JSON error lists each field that needs attention |
| 3 | The share is already set up. Nothing was changed |
| 4 | The server is still starting. Wait and retry |
| 5 | The setup code is not valid |

`setup init` checks its input before it looks at the share. A missing or unreadable file, an empty setup code, or an invalid value exits 2, even on a configured share. With complete input, a configured share answers 3 and nothing changes. To learn whether setup is complete, use `status` (exit 0), not `setup init`.

Afterwards `status` exits 0 and `setup code` exits 3. Delete `setup-code`, `setup-code.new`, and `setup-input/` once you have verified the share.

## 9. Verify over HTTPS

<!-- ops-test: verify -->
```sh
docker compose exec -T app metashare status &&
  docker compose exec -T app metashare version &&
  curl -fsS https://metashare.example.com/readyz &&
  curl -fsS https://metashare.example.com/api/web/bootstrap
```

`/readyz` reports `"setup":"complete"` and the bootstrap document the share name. Then sign in at the public address as the Administrator.

**Private library.** Stop here and [connect the Editor and server](#connect-the-editor-and-server). The following optional check creates a real invitation.

**Community only. Check the public URLs and the object storage.** In the web app, create an invitation under **Administration** and open **API access** in the account menu: the invitation link must start with `https://metashare.example.com/join#` and the API base URL must be `https://metashare.example.com/api/`. Without a browser, the same checks go through the web app's own API (private, used here for verification only):

<!-- ops-test: verify-urls -->
```sh
umask 077
jq -n --rawfile p admin-password '{username: "admin", password: ($p | rtrimstr("\n"))}' \
  | curl -fsS -c cookies -H 'Content-Type: application/json' --data-binary @- \
      https://metashare.example.com/api/web/session > session.json &&
  curl -fsS -b cookies https://metashare.example.com/api/web/account/api-keys | jq -e '{apiBaseUrl}' &&
  jq -er '"X-Metashare-CSRF: " + .csrfToken' session.json | curl -fsS -b cookies -H @- -H 'Content-Type: application/json' \
    -d '{"role":"reader"}' https://metashare.example.com/api/web/admin/invitations | jq -e '{link: (.link | split("#")[0] + "#…")}' &&
  curl -fsS -b cookies https://metashare.example.com/api/web/admin/storage | jq -e '{state, artworkEnabled, profilePicturesEnabled}' &&
  jq -er '"X-Metashare-CSRF: " + .csrfToken' session.json | curl -fsS -b cookies -X DELETE -H @- -o /dev/null \
    https://metashare.example.com/api/web/session
rc=$?; rm -f cookies session.json; [ "$rc" -eq 0 ]
```

The second command prints `apiBaseUrl`, the third creates a Reader invitation and prints its link without the secret token, the fourth prints the object storage state and whether artwork and profile pictures are on, and the last signs out again. If an address shows `http://` or another host, correct `METASHARE_PUBLIC_URL` and run `docker compose up -d`. The invitation is a real one: revoke it under **Administration** or let it expire if you do not use it. With object storage, `state` must be `available`; `not_configured` means `compose.storage.yaml` is missing from `COMPOSE_FILE`, and `unverified` or `unreachable` means the [connection](#5-object-storage-for-member-images) needs attention.

## Connect the Editor and server

Use the [compatible client builds](api/integration-guide.md#client-limitations). Server 0.5.0 supports the [standalone index](api/metadata-source.md#standalone-connection) but cannot bind a library or send observations to a draft 4 share. For a new installation first [build the clients and create a library](api/integration-guide.md#install-the-clients).

### Create keys in the browser

Sign in as the first Administrator, open **API access** from the account menu and choose **Create key** for each application. Copy the secret into that client while it is visible. Copy the API base URL ending in `/api/` for both. Then skip the shell blocks and [check the connections](#check-the-connections).

| Application | Permissions |
|---|---|
| pacanido Editor | **Read**, **Contribute**, **Manage submissions** and **Confirm** for match reports |
| pacanido Server | **Read**. Add **Confirm** only for optional [match observations](api/contribution-v1.md#automatic-match-observations). Each library and source also needs a separate opt-in. |

### Create and verify keys without a browser

This alternative assumes the Administrator username and password file from step 8. It uses the web app's own API, writes each secret to a file readable only by you and keeps existing nonempty key files on a rerun. The server key uses Read alone. If you intend to enable observations, change its permissions to `["read","confirm"]` before running this block. You still need to opt in on the server.

<!-- ops-test: own-share-keys -->
```sh
umask 077
jq -n --rawfile p admin-password '{username: "admin", password: ($p | rtrimstr("\n"))}' \
  | curl -fsS -c cookies -H 'Content-Type: application/json' --data-binary @- \
      https://metashare.example.com/api/web/session > session.json &&
  { [ -s editor-key ] || {
      jq -er '"X-Metashare-CSRF: " + .csrfToken' session.json | curl -fsS -b cookies -H @- -H 'Content-Type: application/json' \
        -d '{"name":"pacanido Editor","permissions":["read","contribute","manage_submissions","confirm"]}' \
        https://metashare.example.com/api/web/account/api-keys | jq -er .secret > editor-key.new &&
        mv editor-key.new editor-key; }; } &&
  { [ -s server-key ] || {
      jq -er '"X-Metashare-CSRF: " + .csrfToken' session.json | curl -fsS -b cookies -H @- -H 'Content-Type: application/json' \
        -d '{"name":"pacanido server","permissions":["read"]}' \
        https://metashare.example.com/api/web/account/api-keys | jq -er .secret > server-key.new &&
        mv server-key.new server-key; }; } &&
  jq -er '"X-Metashare-CSRF: " + .csrfToken' session.json | curl -fsS -b cookies -X DELETE -H @- -o /dev/null \
    https://metashare.example.com/api/web/session
rc=$?; rm -f cookies session.json editor-key.new server-key.new; [ "$rc" -eq 0 ]
```

**Check both keys.** The block reads only. Validation creates no proposal. The outcome `publish_now` means this member can publish the example immediately. Each check counts against the daily allowance. The keys reach `curl` through its standard input, never through a command line.

<!-- ops-test: own-share-check -->
```sh
bearer() { printf 'header = "Authorization: Bearer %s"\n' "$(cat "$1")"; }
editor=$(bearer editor-key | curl -fsS -K - https://metashare.example.com/api/contributions/v1/capabilities) &&
  server=$(bearer server-key | curl -fsS -K - https://metashare.example.com/api/contributions/v1/capabilities) &&
  printf '%s\n' "$editor" "$server" | jq -es '
    .[0] as $e | .[1] as $s |
    select($e.shareId == $s.shareId and $e.memberId == $s.memberId and
      $e.contractVersion == "1.0.0-draft.4" and $s.contractVersion == $e.contractVersion and
      $e.member.role == "administrator" and $e.review.directPublication and
      ($e.rights.effectivePermissions | contains(["read","contribute","manage_submissions","confirm"])) and
      ($s.rights.effectivePermissions | contains(["read"]))) |
    {contractVersion: $e.contractVersion, role: $e.member.role,
      permissions: $e.rights.effectivePermissions, serverPermissions: $s.rights.effectivePermissions}' &&
  bearer editor-key | curl -fsS -K - -H 'Content-Type: application/json' \
      -d '{"items":[{"ref":"check","type":"video","action":"create","document":{"title":"Own share check"}}]}' \
      https://metashare.example.com/api/contributions/v1/proposals/validate \
    | jq -e 'select(.valid and .outcome == "publish_now") | {valid, outcome}' &&
  bearer server-key | curl -fsS -K - https://metashare.example.com/api/v1/capabilities | jq -e '
    select(.apiVersion == "1" and .syncCollections == ["hashIndex"] and
      (.capabilities | contains(["hashLookup","batchLookup","sync","videoFetch"]))) |
    {name, apiVersion, capabilities, syncCollections}'
```

On a fresh installation the block prints three JSON results and exits zero. It checks both keys against the same share and Administrator, the Contribution draft and permissions, `publish_now` and Metadata Source support for lookup, index sync and video fetch. A failure can indicate a mismatched client contract, a missing permission, a consumed daily allowance or a policy that requires review. The check creates no records. Resolve failures before entering the keys.

Enter `editor-key` in the Editor and `server-key` in the server's source settings, using their contents as secrets. Use the same HTTPS API base URL, for example `https://metashare.example.com/api/`. Once both connections work, delete the key files. If you lose a secret, revoke that key in **API access** and create a replacement.

### Check the connections

1. [Bind the library](api/integration-guide.md#bind-the-server). Check the share, account, profile and **Local hash index** before confirming. The server matches files locally and checks for new versions every 15 minutes by default. An existing Remote lookup connection keeps its settings until you [switch modes](api/metadata-source.md#connect-pacanido).
2. [Assign a folder in the Editor](api/integration-guide.md#editor-workflow) only when you agree to send its OSHashes, including unmatched ones. Look up a file, search the catalog, and add its version to the right video or propose a new one. Check the [result in the player](api/integration-guide.md#check-the-result). Follow the [outage steps](api/integration-guide.md#if-the-share-is-unreachable) if either client loses contact.

### Large libraries

Both keys count against the one allowance of your account, 10,000 requests per UTC day by default. Each index page covers up to 100 videos. A first snapshot of 100,000 indexed videos costs about 1,000 requests. A batch read fetches up to 50 matched videos or other records per request. Each empty index update costs one request. A Remote lookup batch checks up to 100 files per request. Allow for retries and observations as well. Before importing several hundred thousand files, you can increase **Daily limit for Administrators** under **Administration → Share settings → API access**. The optional block below sets it to 100,000.

<!-- ops-test: own-share-allowance -->
```sh
umask 077
jq -n --rawfile p admin-password '{username: "admin", password: ($p | rtrimstr("\n"))}' \
  | curl -fsS -c cookies -H 'Content-Type: application/json' --data-binary @- \
      https://metashare.example.com/api/web/session > session.json &&
  jq -er '"X-Metashare-CSRF: " + .csrfToken' session.json | curl -fsS -b cookies -X PATCH -H @- -H 'Content-Type: application/json' \
    -d '{"values":{"api.daily_limit.administrator":100000}}' -o /dev/null \
    https://metashare.example.com/api/web/admin/settings &&
  jq -er '"X-Metashare-CSRF: " + .csrfToken' session.json | curl -fsS -b cookies -X DELETE -H @- -o /dev/null \
    https://metashare.example.com/api/web/session
rc=$?; rm -f cookies session.json; [ "$rc" -eq 0 ]
```

**What to expect from the API.** When the Editor submits a valid new video with a file, the share returns `201` with `outcome: "published"` and the permanent `recordIds`. Keep those IDs. A direct publication creates no submission and never appears in the submission list or status feed. A lookup of the file returns `exact` immediately. Add another file to the same video through `POST contributions/v1/videos/{id}/versions`. The server key can read the matched video through `POST contributions/v1/records/batch`. An observation of your own file returns `own_match` and adds no confirmation.

## Checking a share that is already configured

An agent that finds an existing installation, or comes back to one, checks it before it changes anything. The check reads only and is safe to repeat at any time:

<!-- ops-test: check-configured -->
```sh
docker compose ps &&
  docker compose exec -T app metashare status --json &&
  docker compose exec -T app metashare version --json &&
  curl -fsS https://metashare.example.com/readyz
```

`status` exit 0 with `"setup":"complete"` means the share is configured: skip [setup](#8-complete-setup-without-a-browser) entirely. Running it anyway changes nothing (exit 3), but there is no reason to. Exit 6 means setup is still pending; exit 4 means wait. Never run `docker compose down --volumes` to "start fresh": it deletes the database.

## Safe reruns

Every step of this guide can be repeated against a configured share without changing it. The ops suites repeat steps 2 to 9 and compare the accounts, password hashes, settings, and setup state before and after.

- Steps 2, 3, and 5 and the password step keep existing files. Key files and setup input files are copied only when their content changed, so a rerun never replaces a file that a container mounts.
- `docker compose up -d` again only recreates containers whose configuration changed. The database volume stays.
- `docker compose restart`, `docker compose down` followed by `docker compose up -d`, or a new image never reopens setup, even when `secrets/setup_code` still holds a code.
- A restart or a new application container resets the throttle counters, because they live only in the application's memory: failed sign-ins, recovery and verification attempts, registrations, password recovery emails, 2FA codes, and the per-member action limits start from zero. A member locked out for 15 minutes can try again at once, and a restart gives an attacker one more short allowance at most. Daily API allowances are stored in the database and survive restarts.
- `setup code` against a configured share exits 3 and keeps `setup-code` as it was.
- `setup init` against a configured share exits 3 and changes nothing: no second Administrator, no reset credentials, no changed settings or catalog data. This holds with the original code, with a code from the configuration, and with a wrong code. It needs readable input, because `setup init` checks its input first: after you have deleted `setup-code` and `setup-input/`, the setup blocks exit 2. Check with `status` instead.
- The checks of step 9 create one more invitation each time and change nothing else.

`docker compose down --volumes` deletes the database. Never use it on a share you want to keep.

## When a step fails

| Symptom | Cause | What to do |
|---|---|---|
| `docker compose config` or `up` names a variable such as `METASHARE_PUBLIC_URL` | A required input is missing in `.env` | Set it and repeat the command |
| `docker compose up` reports a port already allocated | Another service uses 80/443 (Caddy mode) or `APP_PORT` | Stop that service, use the [existing proxy mode](#existing-reverse-proxy), or change the port |
| `status` keeps exiting 4 with `unavailable`; the log says the database is unavailable | PostgreSQL is not running or rejects the password | `docker compose ps postgres`, `docker compose logs postgres`. A changed `secrets/db_password` does not match the password stored in the volume: put back the original file |
| `status` exits 1 and `docker compose ps app` shows `restarting` or `exited` | Startup stopped, for example after a failed migration or an incomplete object storage configuration | `docker compose logs --tail 50 app` names the cause. For a failed migration see [Updates](#if-an-update-fails) |
| `setup init` exits 5 | Wrong setup code | Retrieve it again with `setup code`, or copy `secrets/setup_code` if you supplied one |
| `setup init` exits 2 | Invalid input, for example a short password | The JSON error lists each field. Fix the input and repeat |
| HTTPS fails or shows a certificate warning in Caddy mode | DNS does not point at the server yet, or ports 80/443 are blocked | Fix DNS or the firewall; Caddy retries on its own. `docker compose logs caddy` shows the ACME errors |
| `curl https://…/readyz` answers 502 | The application is not listening: still migrating, or stopped | Use `status` and the application log as above |
| Invitation link or API base URL shows the wrong address | `METASHARE_PUBLIC_URL` is wrong | Correct it in `.env` and run `docker compose up -d` |
| The storage `state` is `unverified` or `unreachable` | Wrong endpoint, region, bucket, or keys, or the bucket is public (`bucket_public`) | Correct `.env` or the key files, `docker compose up -d`, then rerun the check in **Administration** |
| After an update `status` reports `awaiting_setup` for a share that was configured | The database volume does not hold the share, typically because PostgreSQL was switched to a new major version in place | Do **not** run setup. Stop the application and follow [Moving to a new PostgreSQL major version](#moving-to-a-new-postgresql-major-version-or-a-new-server) |

Every step can be repeated after the fix; see [Safe reruns](#safe-reruns).

## The eight commands

The `metashare` command line runs inside the application container. It has exactly these eight commands. Each has `--help` and `--json`; JSON output never contains secrets, and secrets come only from files or standard input (`-`).

| Command | Purpose | Run it with |
|---|---|---|
| `setup code` | Retrieve the generated one-time code while initial setup is pending | `docker compose exec -T app metashare setup code` |
| `setup init` | Complete initial setup with the code and the supplied settings. Leaves an existing share unchanged | [Step 8](#8-complete-setup-without-a-browser) |
| `status` | Report health, setup status, and readiness for sign-in | `docker compose exec -T app metashare status --json` |
| `version` | Show the installed Metashare version | `docker compose exec -T app metashare version` |
| `backup create` | Write a backup of the share's database and logo | [Backups](#backups-and-restore) |
| `backup verify` | Check a backup's integrity without changing the share | [Backups](#backups-and-restore) |
| `backup restore` | Restore the entire share from a backup | [Restore](#restore) |
| `admin recover` | Restore access to an existing Administrator in an emergency | [Emergency recovery](#emergency-administrator-recovery) |

All commands share one table of exit codes:

| Code | Meaning |
|---|---|
| 0 | Success, or ready |
| 1 | Failure, for example an account that is not an existing Administrator, or a database error |
| 2 | Invalid input: unknown command or option, missing or unreadable file, a password that breaks the rules, a secret given as an argument |
| 3 | Setup is already complete; nothing was changed |
| 4 | The server is starting or the database is unavailable |
| 5 | Setup code rejected, or a code from the configuration that `setup code` does not reveal |
| 6 | Setup is still pending |
| 7 | Reserved, no longer used |
| 8 | Backup damaged |
| 9 | Backup incompatible: from a newer version or another build |
| 10 | Confirmation required (`--replace-existing`) |
| 11 | Share in use: the server is running, or a migration or restore holds the lock |

## Emergency Administrator recovery

When an Administrator has lost their password and their recovery codes, and no other Administrator can issue a temporary code, reset the password from the server console. The command works only for an existing Administrator, even when the share has only one. It never creates an account, changes a role, or reopens setup.

<!-- ops-test: admin-recover -->
```sh
umask 077 && { [ -s new-password ] || openssl rand -base64 24 > new-password; } &&
  docker compose exec -T app metashare admin recover --username admin --password-file - --json < new-password
```

The password travels on standard input, so it stays out of the process list and the shell history. The command:

- ends every session of that Administrator;
- invalidates their password recovery codes and their 2FA backup codes;
- logs the event in the administration log with the time, the account, the server console as source, and whether 2FA was reset, never the password;
- notifies the other Administrators.

The authenticator stays enrolled, so the next sign-in still asks for the second factor. Add `--reset-2fa` only when the authenticator is lost too: the old authenticator stops working and the Administrator must enroll and verify a new one at the next sign-in before reaching anything else, even when 2FA is optional on the share. Exit codes: 0 recovered, 1 not an existing Administrator, 2 invalid input or a password that breaks the password rules, 4 database unavailable, 6 setup still pending. Give the new password to the Administrator through a safe channel and delete `new-password`.

## Personal data requests

Metashare has no self-service export. When a member asks which personal data the share holds about them, an operator with access to the server answers the request with a read-only database query. The query never changes data and works while the share runs.

1. **Confirm who is asking.** Accept the request only from the member themselves: a reply in an administrative conversation, which they can only write while signed in, or a message from the account's verified email address. Never send the result to an address the account has not verified.
2. **Save the query** below as `data-request.sql` in the deployment directory.
3. **Run it** with the member's exact username, and keep the result in a file only you can read:

   ```sh
   umask 077 && docker compose exec -T postgres psql -U metashare -d metashare -v username='carla' -f - \
     < data-request.sql > data-request-carla.txt
   ```

4. **Review the result** before you send it, and deliver it through the channel from step 1. Delete both files afterwards.

The result lists the account row and every row in another table that refers to the account, such as sessions, API keys, saved searches, notifications, drafts, submissions, comments, OSHash submissions and confirmations, content reports, and administrative messages. Each row is shown as JSON under a `table.column` heading. Password, code, token, key, and 2FA secrets are left out; they are stored only as hashes or in protected form and are of no use to the member. The administration log adds the member's security events and the changes made to the account. An entry keeps its IP address only when the member themselves acted while signed in. Where an Administrator acted on the account, or where nobody was signed in, such as a failed sign-in with the member's username, the address is left out: such an attempt may come from anyone, and the export must never hand the member another person's address. The member's profile picture and any images they uploaded are referenced by their image IDs; open them in the web app or fetch them from object storage. A username that does not exist, or a deleted account, prints `No such member.` and nothing else, because a deleted account no longer holds personal data.

<!-- data-request-query -->
```sql
\set ON_ERROR_STOP on
\set QUIET on
\pset tuples_only on
\pset format unaligned
\pset fieldsep '\n'
SELECT count(*) = 1 AS found, min(id::text) AS member FROM members
WHERE username = :'username' AND status <> 'deleted' \gset
\if :found
WITH refs AS (
    SELECT 'members' AS tbl, 'id' AS col
    UNION
    SELECT c.conrelid::regclass::text, a.attname::text
    FROM pg_constraint c
    JOIN pg_attribute a ON a.attrelid = c.conrelid AND a.attnum = ANY (c.conkey)
    WHERE c.contype = 'f' AND c.confrelid = 'members'::regclass
), secrets AS (
    SELECT table_name::text AS tbl, array_agg(column_name::text) AS cols
    FROM information_schema.columns
    WHERE table_schema = current_schema() AND column_name ~ '(_hash(es)?$|password|secret|token|_protected$)'
    GROUP BY table_name
)
SELECT format(
    'SELECT %L, coalesce(jsonb_pretty(jsonb_agg(to_jsonb(t) - %L::text[])), ''[]'') FROM %I t WHERE %I = %L',
    r.tbl || '.' || r.col, coalesce(s.cols, '{}'), r.tbl, r.col, :'member')
FROM refs r LEFT JOIN secrets s ON s.tbl = r.tbl
ORDER BY r.tbl, r.col
\gexec
SELECT 'audit_log', coalesce(jsonb_pretty(jsonb_agg(
    CASE WHEN a.actor_id = :'member' THEN to_jsonb(a) ELSE to_jsonb(a) - 'client_address' END
    ORDER BY a.id)), '[]')
FROM audit_log a
WHERE a.actor_id = :'member' OR (a.subject_type = 'member' AND a.subject_id = :'member');
\else
\echo 'No such member.'
\endif
```

## Backups and restore

`backup create` writes one file with a consistent copy of the whole database while the share keeps serving requests: accounts, settings, the profile, the catalog, scheduled deadlines, the administration log, the share logo, and which images each record and member uses. It also contains the application's own keys, which protect sign-in cookies and encrypt 2FA secrets and the SMTP password, so a restore on a new server needs nothing else from the old one. It does not contain `.env`, the `secrets/` directory, the object storage credentials, or the images in object storage; keep those as described in [step 3](#3-create-the-protected-files).

**Treat every backup file as a secret.** It is not encrypted and holds password hashes, 2FA secrets, and email addresses. Metashare creates it readable only by the application user (mode 0600) in `/data/backups`, which is the host directory `backups/` (`METASHARE_BACKUP_DIR`). Encrypt it before it leaves the server, for example with your off-site backup tool, and delete old files with your own retention. Metashare never makes a backup on its own: it has no scheduler, and updates do not back up. Run the command from cron or a systemd timer if you want regular backups.

### Create and verify

<!-- ops-test: backup -->
```sh
docker compose exec -T app metashare backup create --json > backup.json &&
  docker compose run --rm --no-deps -T app backup verify "$(jq -r .file backup.json)" --sha256 "$(jq -r .sha256 backup.json)" --json
```

`backup create` prints the file name, size, SHA-256, creation time, version, and row counts, and nothing secret; `backup.json` keeps them for the later commands. It also records the creation time in the database, so **Administration → Overview** shows when the last backup was made, or that the share was never backed up. After a restore it shows the creation time of the restored backup. The dashboard does not warn about an old backup, because you schedule backups yourself. If the database cannot be reached once the file is complete, the backup is still valid and the result says `"recorded": false`. Options: `--output-dir DIR` (default `/data/backups`; the file is named `metashare-backup-<UTC time>.zip`) or `--output-file PATH`; `--output-file -` writes the file to standard output for a pipe into your own tool, with messages on standard error:

```sh
docker compose exec -T app metashare backup create --output-file - | age -r age1... > metashare-$(date +%F).zip.age
```

`backup verify FILE` needs no database and does not touch the share. It checks the seal at the end of the file, a SHA-256 over every byte before it, so any change to the file is detected; then the file structure, every part's checksum and row count, and whether this version can restore it, and lists the migrations a restore would apply. `--sha256 HASH` also compares the whole file with the checksum `backup create` reported, which proves a copy is complete. Run it after every copy to off-site storage. To verify on another machine, run the image directly: `docker run --rm -v "$PWD:/b:ro" ghcr.io/datavisionzero/pacanido-metashare:<version> backup verify /b/<file> --json`.

### Restore

A restore replaces the entire share with the backup and never merges. It needs the server stopped, because the share serves no requests during a restore, and runs through `docker compose run`:

<!-- ops-test: restore -->
```sh
docker compose stop app &&
  docker compose run --rm --no-deps -T app backup restore "$(jq -r .file backup.json)" --replace-existing --json &&
  docker compose up -d app
```

Then wait with the loop of [step 7](#7-wait-for-the-right-state); `status` exits 0.

- `--replace-existing` confirms that the database already holds a share. Without it the command exits 10 and changes nothing. An empty database, or one where setup is still pending, needs no confirmation.
- The command first warns that **accounts deleted and API keys revoked since the backup was created may reappear**. Review them before reopening the share. The warning goes to standard error before anything changes; with `--json` it is one JSON line with the code `removed_access_may_reappear`, and the final result repeats it under `warnings`.
- A backup from the same or an older version restores and is migrated forward in the same step; the report lists `migrationsApplied`. A backup from a newer version, or from a different build of the same version, is refused with exit 9. Update Metashare first.
- If anything fails, the restore changes nothing: it runs in one database transaction.

**After a restore:**

- Setup stays closed and every account keeps its password and second factor.
- Every restored session has ended (`sessionsEnded`).
- Every restored API key is revoked permanently (`apiKeysRevoked`); members create new keys. For a planned move to a new server or a PostgreSQL major upgrade, add `--keep-api-keys` so integrations keep working.
- The share is **under review**: only Administrators can sign in, with their restored second factor or through [emergency recovery](#emergency-administrator-recovery). Other members, their API keys, and new registrations are refused with the code `share_under_review`. Deadlines that passed while the share was down (account deletions, suspension ends, review timers) run once the server starts, except that automatic approval of members' contributions waits for the reopening.
- After reviewing accounts and credentials, an Administrator reopens the share for all members in **Administration**, or with `POST /api/web/admin/restore-review/reopen` and an Administrator's web session (`GET /api/web/admin/restore-review` shows the state). The administration log records the restore and the reopening.

The report also names the post-restore steps that ran (`postRestoreSteps`) and the number of stored image files the backup knows (`imageFiles`).

**The hash index after a restore.** The journal behind the hash index for libraries is not part of a backup. The restore fills it from the restored catalog (`rebuild_hash_index` among the post-restore steps) and gives it a new generation, so a library that synchronizes the index receives HTTP 410 for an old cursor or checkpoint and starts again with a full snapshot. The same happens after a catalog change made directly in the database: the server notices it and rebuilds the journal at its next start or in its daily maintenance. Never change catalog tables by hand on a running share.

**Images after a restore.** The image files themselves stay in object storage and are not part of the backup. Keep the same bucket and storage credentials in `.env`, then verify the connection again as an Administrator. Stored images are delivered at once, but the restored share shows the connection as not verified until it has checked the connection itself, and switching artwork or profile pictures on waits for that check. Shortly after the server starts, Metashare compares the restored database with the bucket:

- An image the backup knows but the bucket no longer holds, for example because the backup is older than the 30-day deletion delay, is listed for Administrators at `GET /api/web/admin/images/missing` with the records and profile pictures that used it. The records stay readable without it; contributors can upload the image again.
- A file in the bucket that the restored share does not know, for example an image uploaded after the backup was created, is removed 30 days after the check first found it. Restoring a newer backup within that time keeps it.

If object storage is unreachable at that moment, the check retries every hour.

## Updates

Metashare never checks for updates or installs them on its own. You choose a release, apply it with Docker Compose, and confirm the result. The [release instructions](Releases.md) explain the version numbers, the moving tags, and the pinned deployment files of each release.

**Before every update, back up.** Run [Create and verify](#create-and-verify) and keep `backup.json` and the file. The update itself makes **no** backup, and without one there is no way back: Metashare has no in-place downgrade.

Select the release in `.env` (or replace the deployment files with those of the new release, keeping `.env`, `secrets/`, and `backups/`). Changed settings in the deployment files, such as the shared memory for PostgreSQL that releases after 0.1.0-rc.1 set, arrive only when you replace the files:

<!-- ops-test: env-update -->
```sh
METASHARE_IMAGE=ghcr.io/datavisionzero/pacanido-metashare:0.1.0-rc.2
```

Image tags carry the version without the leading `v` of the Git tag. The moving tags `latest` (newest stable release) and `rc` (newest release candidate) exist, but pin an exact version. Then apply it and wait:

<!-- ops-test: update -->
```sh
docker compose pull app && docker compose up -d &&
  app=$(docker compose ps -q app) && restarts=$(docker inspect -f '{{.RestartCount}}' "$app") && rc=4 || rc=1
i=0
while [ "$rc" -eq 4 ] && [ "$i" -lt 120 ]; do
  [ "$i" -eq 0 ] || sleep 5; i=$((i + 1))
  docker compose exec -T app metashare status --json; rc=$?
  [ "$(docker inspect -f '{{.RestartCount}}' "$app")" = "$restarts" ] || { echo "The application restarted: see docker compose logs app" >&2; rc=1; }
done
[ "$rc" -ne 4 ] || echo "Still starting after 10 minutes: see docker compose logs app" >&2
[ "$rc" -eq 0 ] && docker compose exec -T app metashare version
```

The new container applies every pending migration **before** it listens, so neither `/readyz` nor the web app or the APIs answer until the schema is complete: `status` reports `starting` (exit 4) and the proxy answers 502 meanwhile. Then `status` exits 0 and `version` shows the new version. The block waits for at most 10 minutes. It exits 0 and prints the version only when `status` exits 0. It exits nonzero as soon as the application container restarts, which is what a failed migration causes, and when the share is still starting after 10 minutes. A release that changes the PostgreSQL major version says so in its release notes; follow [Moving to a new PostgreSQL major version](#moving-to-a-new-postgresql-major-version-or-a-new-server) instead.

### If an update fails

When a migration fails, the application stops with a nonzero exit status, and the `update` block exits nonzero with `The application restarted: see docker compose logs app`. Docker restarts the application again and again without success; the share stays unavailable and never serves requests on a half-migrated database. `status` exits 1 because the container is not running, `docker compose ps app` shows `restarting`, and the log names the migration and the cause, without credentials:

```sh
docker compose logs --tail 50 app
```

```text
Database migration 202612152500_community_communication.sql failed and was rolled back. Cause: 42P07: relation "notification_preferences" already exists
```

The failed migration left no trace, because each migration runs in its own transaction, but migrations of the same update that ran before it stay applied. The earlier release therefore refuses this database (see below). Keep the new release stopped, report the failure, and either wait for a fixed release or [roll back](#rollback-to-an-earlier-release) with the backup from before the update.

**No in-place downgrade.** Pointing `METASHARE_IMAGE` back at an earlier release does not work, even when the schema did not change: the earlier release refuses a database that a newer release has migrated, exits with a nonzero status, and logs `in-place downgrades are not supported`.

## Rollback to an earlier release

To return to an earlier release, deploy it and restore a compatible backup from before the update: one created by that release or an earlier one. The restored share reflects the state at backup time; everything that changed afterward is lost. Without such a backup, rollback is impossible.

<!-- ops-test: env-rollback -->
```sh
METASHARE_IMAGE=ghcr.io/datavisionzero/pacanido-metashare:0.1.0-rc.1
```

If you updated by replacing the deployment files, put back those of the earlier release instead (keep `.env`, `secrets/`, and `backups/`). Then:

<!-- ops-test: rollback -->
```sh
docker compose stop app &&
  docker compose run --rm --no-deps -T app backup restore "$(jq -r .file backup.json)" --replace-existing --json &&
  docker compose up -d app &&
  app=$(docker compose ps -q app) && restarts=$(docker inspect -f '{{.RestartCount}}' "$app") && rc=4 || rc=1
i=0
while [ "$rc" -eq 4 ] && [ "$i" -lt 120 ]; do
  [ "$i" -eq 0 ] || sleep 5; i=$((i + 1))
  docker compose exec -T app metashare status --json; rc=$?
  [ "$(docker inspect -f '{{.RestartCount}}' "$app")" = "$restarts" ] || { echo "The application restarted: see docker compose logs app" >&2; rc=1; }
done
[ "$rc" -ne 4 ] || echo "Still starting after 10 minutes: see docker compose logs app" >&2
[ "$rc" -eq 0 ] && docker compose exec -T app metashare version
```

`backup.json` describes the backup from before the update. The earlier release refuses a backup that a newer release created (exit 9). After the restore the share is [under review](#restore) until an Administrator reopens it.

## Moving to a new PostgreSQL major version or a new server

Each release pins the PostgreSQL major version in `compose.yaml`. A release that changes it says so in its release notes, and the data must move through a backup: PostgreSQL cannot open a database volume of an older major version.

**Never only switch the image.** The PostgreSQL 18 image keeps its data in a version-specific directory inside the volume. Started on a volume of PostgreSQL 17, it creates a new, empty database next to the old one, and the share then reports `awaiting_setup` as if it were new. The old data is still in the volume, but do not run setup: stop and follow this procedure.

1. With the running share on the old release, [create and verify a backup](#create-and-verify), and copy the file and `backup.json` off the server.
2. Stop the share and remove the database volume. This deletes the database; the backup is now the only copy.

   <!-- ops-test: pg-major-remove -->
   ```sh
   docker compose down && docker volume rm "$(docker compose config --format json | jq -r .name)_pgdata"
   ```

3. Put the deployment files of the release with the new PostgreSQL version in place (keep `.env`, `secrets/`, and `backups/`), or set its `METASHARE_IMAGE`. Then start PostgreSQL on a fresh volume, restore, and start the share:

   <!-- ops-test: pg-major-restore -->
   ```sh
   docker compose up -d --wait --wait-timeout 300 postgres &&
     docker compose run --rm --no-deps -T app backup restore "$(jq -r .file backup.json)" --keep-api-keys --json &&
     docker compose up -d &&
     app=$(docker compose ps -q app) && restarts=$(docker inspect -f '{{.RestartCount}}' "$app") && rc=4 || rc=1
   i=0
   while [ "$rc" -eq 4 ] && [ "$i" -lt 120 ]; do
     [ "$i" -eq 0 ] || sleep 5; i=$((i + 1))
     docker compose exec -T app metashare status --json; rc=$?
     [ "$(docker inspect -f '{{.RestartCount}}' "$app")" = "$restarts" ] || { echo "The application restarted: see docker compose logs app" >&2; rc=1; }
   done
   [ "$rc" -ne 4 ] || echo "Still starting after 10 minutes: see docker compose logs app" >&2
   [ "$rc" -eq 0 ]
   ```

4. Reopen the share for all members as described under [After a restore](#restore).

The fresh volume needs no `--replace-existing`. `--keep-api-keys` keeps members' integrations working, because the data did not leave your control. **Moving to a new server** works the same way: install the same release on the new server as in steps 1 to 6, without setup, copy `backup.json` and the backup file into its `backups/` directory, and restore as in step 3 (the volume there is already fresh).

## Building the image locally from a tag

Choose a [published version](https://github.com/datavisionzero/pacanido-metashare/releases) and follow that version's guide. For example, to build rc.3 with Remote lookup and Contribution draft 3, run the following commands in a new directory. For local matching use the [checkout build](#from-this-checkout) until a compatible release is available.

```sh
version=0.1.0-rc.3 &&
  git clone --depth 1 --branch "v$version" https://github.com/datavisionzero/pacanido-metashare.git metashare-src &&
  docker build -t "metashare:$version" --build-arg "METASHARE_VERSION=$version" metashare-src
```

Set `METASHARE_IMAGE` in `.env` to the built tag, here `metashare:0.1.0-rc.3`. Use the deployment files from that same tag. The default Docker target builds the web app and server from their lock files. Keep the `testhost` fixture image out of real installations.

## Trying it locally without a domain

The same files run on a workstation with a locally trusted certificate from Caddy's internal authority. In `.env`:

<!-- ops-test: env-local -->
```sh
COMPOSE_FILE=compose.yaml:compose.caddy.yaml
CADDY_TLS=internal
CADDY_BIND_ADDRESS=127.0.0.1
CADDY_HTTP_PORT=18480
CADDY_HTTPS_PORT=18443
METASHARE_DOMAIN=metashare.test
METASHARE_PUBLIC_URL=https://metashare.test:18443/
```

After `docker compose up -d`, copy the root certificate and use it for every request, without `--insecure`:

<!-- ops-test: trust-local-ca -->
```sh
for i in $(seq 60); do docker compose cp caddy:/data/caddy/pki/authorities/local/root.crt ./root.crt 2>/dev/null && break; sleep 1; done
[ -s root.crt ] && curl -fsS --cacert root.crt --resolve metashare.test:18443:127.0.0.1 https://metashare.test:18443/healthz
```

This checks HTTPS from the host only. To connect actual clients, the Mac and the server container must each resolve the configured host, reach it and trust its certificate. The loopback binding above is for a host-side trial. For the full walkthrough use a reachable address and trusted certificate. Remove only a disposable trial with `docker compose down --volumes`. This deletes its database.

## Verification of this guide

Three extended suites perform this guide in disposable Compose projects on a development machine with Docker alone, with a locally trusted certificate and an S3-compatible storage container instead of a VPS, a public domain, and a storage provider. In CI they run only in the nightly workflow.

**Marked blocks run word for word.** Every command block preceded by an `ops-test` marker in the source of this page is extracted and executed by the suites, so the guide and the tests cannot drift apart: a renamed, removed, or broken block fails the run. Each block runs as one script without `set -e`, as `sh -c` runs it for an operator or an agent, so the suites check the block's own exit status. The suites apply only these substitutions, which stand for the operator's inputs and the local environment:

| In the guide | In the test |
|---|---|
| `metashare.example.com`, `https://metashare.example.com` | `metashare.test` and `https://metashare.test:<test port>` |
| `10.84.84.` (edge subnet) | A random private subnet per run |
| `https://storage.example.com`, `example-region`, `metashare-images`, `/path/to/s3-access-key`, `/path/to/s3-secret-key` | An S3-compatible storage container (RustFS) on the edge network with a private bucket and throwaway keys |
| `ghcr.io/datavisionzero/pacanido-metashare:0.1.0-rc.4` and the previous release image | The image built from the checkout and an image built from an earlier commit ([decision record 0030](decisions/0030-deployment-verification-upgrades-and-recovery.md) names the commits) |
| `curl` | `curl` with the throwaway root certificate (`--cacert`) and `--resolve` to 127.0.0.1 |
| `sudo install -d -m 0700 -o 1654 -g 1654 backups` | The same ownership and mode, set by a root container, so the suite needs no `sudo` |
| `docker compose pull` | Pulls every image except the locally built application image |
| `.env` values from the `env-…` blocks | Written with the test's ports, project name, and image as additional overrides |

| Suite | What it runs |
|---|---|
| `ops` scenario `guide` (M6-01, M6-02, MF1-08, MF1-09, MF2-12, MF4-02) | Steps 2 to 9 in **both proxy modes** at a domain root: bundled Caddy with Caddy's internal authority (`env-local`, `trust-local-ca`), and an existing proxy (`env-proxy`, a throwaway nginx on the edge network with a certificate from a throwaway authority). Both with object storage (`env-storage`, `storage-keys`) and private PostgreSQL. Option A first in one mode and Option B first in the other. Then [Checking a share that is already configured](#checking-a-share-that-is-already-configured), and [A share of your own](#a-share-of-your-own) (`own-share-keys`, `own-share-check`, `own-share-allowance`) followed by the path the section describes: a publication and a second file through the Editor's key, lookups, a snapshot, a change set, a complete video fetch, a batch read and a refused observation with the Read-only server key. The suite also compares each served API guide with the source file and checks the local startup command. Then [emergency recovery](#emergency-administrator-recovery) with and without `--reset-2fa`, and a rerun of every block, comparing accounts, password hashes, settings, setup state, and the number of keys before and after |
| `ops` scenarios `caddy` and `proxy` (MF1-08 and MF2-12) | [A share of your own](#a-share-of-your-own) immediately after unattended setup, with one account, one key and the default settings. Both installations complete the workflow before the first invitation, without SMTP or object storage. The test compares the version IDs and OSHashes of the changed index item with the fetched video over HTTPS. |
| `ops` scenarios `image`, `cli`, `caddy`, `proxy` | The release image, the command surface of the eight commands against the [vision](../Vision.md#command-line-setup-and-recovery) and this guide, restarts and replacements of containers, configured setup codes, forwarded-header trust, the missing access log, and [backup and restore](#backups-and-restore) into a fresh volume |
| `upgrade` (M6-04) | A share installed with an image and the deployment files of an earlier commit, populated through the APIs, backed up with the `backup` block, then: the current build's refusal of that backup, which predates the backup seal, a failed [update](#updates) (`env-update`, `update`) stopped by a conflicting database object, the refused in-place downgrade, the [rollback](#rollback-to-an-earlier-release) (`env-rollback`, `rollback`), and a successful update with readiness held back until the migrations finish, after which the hash index journal holds the earlier release's file version. Then, from a later commit whose backups are sealed, the [PostgreSQL major move](#moving-to-a-new-postgresql-major-version-or-a-new-server) from 17 to 18 onto the current build (`pg-major-remove`, `pg-major-restore`) |

Not executed, because they need a public server or have not been run against the published release candidate yet: `git clone --branch <tag>` and `docker compose pull` of the published image from GHCR (`v0.1.0-rc.1` exists since 2026-12-17; the image was pulled on a development machine, but no installation was made from its files), the Bunny Storage dashboard steps (the optional reference provider check exercises the same storage code against a Bunny test zone when its credentials are present), `CADDY_TLS=acme` with a public certificate, trusting a proxy on the host through the edge gateway address (`10.84.84.1`), the `age` pipe, and `docker run … backup verify` on another machine. The exact results are in the [M6 verification record](verification/M6.md).
