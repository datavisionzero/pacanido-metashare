# 0010 Container image and Compose deployment

**Status** — Accepted

**Date** — 2026-12-14

## Context

The vision asks for a prebuilt image on GHCR, [Docker Compose with PostgreSQL on a private network](../../Vision.md#operating-a-public-share), bundled Caddy or an existing reverse proxy, client addresses taken only from the configured proxy, secrets in protected files, and an [installation an AI agent can verify](../../Vision.md#deployment-by-an-ai-agent) in a disposable local environment. Record [0006](0006-test-tiers-and-fixture-host.md) separates the release image from the fixture host.

## Decision

**Image.** One multi-stage `Dockerfile`. Node and the .NET SDK run on the build platform and produce portable output, so `linux/amd64` builds on arm64 without emulation. The runtime is `mcr.microsoft.com/dotnet/aspnet` on Alpine, all base images pinned by tag. The process runs as the image's non-root user 1654. A shell wrapper puts `metashare` on the `PATH`. The version comes from the build argument `METASHARE_VERSION`. The health check calls `/readyz` with BusyBox `wget`. `PGGSSENCMODE=disable` stops the PostgreSQL client from probing for Kerberos libraries. The default target is `release`. The `testhost` target contains the fixture host and is never published.

**Proxy modes as override files.** `compose.yaml` holds `app` and `postgres`. `compose.caddy.yaml` adds Caddy and `compose.proxy.yaml` publishes the application on a private address. The operator selects one with `COMPOSE_FILE` in `.env`, so every later `docker compose` command needs no flags. Profiles were rejected because a profile cannot change the ports of a service that is always present.

**Trusted proxy by fixed address.** The edge network between proxy and application has a fixed subnet (`10.84.84.0/24` by default, outside Docker's default address pools). Caddy has a fixed address on it, and the application trusts forwarded headers from that address only. In existing-proxy mode `METASHARE_TRUSTED_PROXIES` is required. Resolving a host name at startup was rejected because a recreated proxy container gets a new address.

**Secrets.** Compose secrets from files in a directory readable only by the operator. The files are mode 0644 because the application (UID 1654) and PostgreSQL (UID 70) read them under different users. An empty `setup_code` file means a generated code.

**Ops suite.** `tests/ops` is Bash with Docker, curl, jq, and openssl. It copies `deploy/` like an operator, uses Caddy's internal certificate authority or a throwaway nginx with a throwaway authority, and checks throttling through forged `X-Forwarded-For` headers because the application exposes no client address.

## Consequences

The release image needs no emulation to build and stays small. A subnet clash on a host needs two values changed in `.env`. Operators of an existing proxy must know the address the application sees for it. The guide explains the two common cases. Moving to a distroless runtime would need another health check probe.
