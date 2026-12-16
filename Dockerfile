# syntax=docker/dockerfile:1
#
# Application image of pacanido Metashare.
#
#   docker build -t metashare:local --build-arg METASHARE_VERSION=0.1.0-rc.1 .
#
# Targets:
#   release (default, last stage)  The server binary and the built web app. This is the published image.
#   testhost                       The private fixture host from tests/Metashare.TestHost for suites that need fixtures
#                                  (decision record 0006). Never published and never used for a real share.
#
# The build stages run on the build machine's platform and produce portable output, so building linux/amd64 on an
# arm64 machine (or the reverse) needs no emulation. Only the small runtime stages use the target platform.

ARG NODE_IMAGE=node:24.24.0-alpine3.24
ARG DOTNET_SDK_IMAGE=mcr.microsoft.com/dotnet/sdk:10.0.405-alpine3.24
ARG ASPNET_IMAGE=mcr.microsoft.com/dotnet/aspnet:10.0.16-alpine3.24

# ---------------------------------------------------------------------------------------------------------------------
# Web app
FROM --platform=$BUILDPLATFORM ${NODE_IMAGE} AS web
WORKDIR /src/web
COPY web/package.json web/package-lock.json ./
RUN npm ci --no-audit --no-fund
COPY web/ ./
# The build publishes the API contracts, guides, and examples at /api-docs/ (decision record 0024).
COPY docs/api/ /src/docs/api/
RUN npm run build

# ---------------------------------------------------------------------------------------------------------------------
# .NET restore in locked mode. Only project files and lock files, so the layer is reused until a dependency changes.
FROM --platform=$BUILDPLATFORM ${DOTNET_SDK_IMAGE} AS restore
ENV DOTNET_CLI_TELEMETRY_OPTOUT=1 \
    DOTNET_NOLOGO=1 \
    DOTNET_SKIP_FIRST_TIME_EXPERIENCE=1 \
    DOTNET_CLI_UI_LANGUAGE=en
WORKDIR /src
COPY global.json Directory.Build.props Directory.Packages.props .editorconfig ./
COPY src/Metashare.Core/Metashare.Core.csproj src/Metashare.Core/packages.lock.json src/Metashare.Core/
COPY src/Metashare.Server/Metashare.Server.csproj src/Metashare.Server/packages.lock.json src/Metashare.Server/
RUN dotnet restore src/Metashare.Server/Metashare.Server.csproj --locked-mode

# ---------------------------------------------------------------------------------------------------------------------
# Server publish. The version is baked into the assembly and reported by `metashare version` and /readyz.
FROM restore AS server-build
ARG METASHARE_VERSION=0.1.0-dev
COPY src/ src/
# The pinned pacanido contracts the server embeds to validate published documents.
COPY docs/api/vendor/ docs/api/vendor/
RUN dotnet publish src/Metashare.Server/Metashare.Server.csproj \
      --no-restore --configuration Release --output /out/app \
      -p:Version="${METASHARE_VERSION}" -p:UseAppHost=false

# ---------------------------------------------------------------------------------------------------------------------
# Fixture host publish, only for the testhost target.
FROM restore AS testhost-build
ARG METASHARE_VERSION=0.1.0-dev
COPY tests/Metashare.TestHost/Metashare.TestHost.csproj tests/Metashare.TestHost/packages.lock.json tests/Metashare.TestHost/
RUN dotnet restore tests/Metashare.TestHost/Metashare.TestHost.csproj --locked-mode
COPY src/ src/
COPY docs/api/vendor/ docs/api/vendor/
COPY tests/Metashare.TestHost/ tests/Metashare.TestHost/
RUN dotnet publish tests/Metashare.TestHost/Metashare.TestHost.csproj \
      --no-restore --configuration Release --output /out/testhost \
      -p:Version="${METASHARE_VERSION}" -p:UseAppHost=false

# ---------------------------------------------------------------------------------------------------------------------
# Common runtime: non-root user, backup directory, health check against the app's own readiness endpoint.
FROM ${ASPNET_IMAGE} AS runtime-base
# ASPNETCORE_HTTP_PORTS is cleared because the server binds METASHARE_HTTP_PORT itself. PGGSSENCMODE=disable stops
# the PostgreSQL client from probing for Kerberos libraries, which the image does not need and does not contain.
ENV ASPNETCORE_HTTP_PORTS= \
    DOTNET_CLI_TELEMETRY_OPTOUT=1 \
    DOTNET_NOLOGO=1 \
    METASHARE_HTTP_PORT=8080 \
    METASHARE_WEB_ROOT=/app/wwwroot \
    PGGSSENCMODE=disable
RUN install -d -o "$APP_UID" -g "$APP_UID" -m 0700 /data/backups
WORKDIR /app
EXPOSE 8080
# /readyz answers 200 once migrations are applied (setup pending or complete) and 503 while the database is
# unavailable. The server does not listen before startup succeeds, so a starting container is not yet healthy.
HEALTHCHECK --interval=10s --timeout=5s --start-period=90s --retries=3 \
  CMD wget -q -O /dev/null "http://127.0.0.1:${METASHARE_HTTP_PORT:-8080}/readyz" || exit 1

# ---------------------------------------------------------------------------------------------------------------------
# Test image with the private fixture host. `metashare` runs the CLI from the same assemblies.
FROM runtime-base AS testhost
ARG METASHARE_VERSION=0.1.0-dev
LABEL org.opencontainers.image.title="pacanido Metashare fixture host (tests only)" \
      org.opencontainers.image.version="${METASHARE_VERSION}"
COPY --from=testhost-build /out/testhost /app
COPY --from=web /src/web/dist /app/wwwroot
RUN printf '%s\n' '#!/bin/sh' \
      'exec dotnet exec --runtimeconfig /app/metashare-testhost.runtimeconfig.json --depsfile /app/metashare-testhost.deps.json /app/metashare.dll "$@"' \
      > /usr/local/bin/metashare \
 && chmod 0755 /usr/local/bin/metashare
USER $APP_UID
ENTRYPOINT ["dotnet", "/app/metashare-testhost.dll"]

# ---------------------------------------------------------------------------------------------------------------------
# Release image (default target).
FROM runtime-base AS release
ARG METASHARE_VERSION=0.1.0-dev
LABEL org.opencontainers.image.title="pacanido Metashare" \
      org.opencontainers.image.description="Self-hosted community catalog for video metadata" \
      org.opencontainers.image.source="https://github.com/datavisionzero/pacanido-metashare" \
      org.opencontainers.image.licenses="MIT" \
      org.opencontainers.image.version="${METASHARE_VERSION}"
COPY --from=server-build /out/app /app
COPY --from=web /src/web/dist /app/wwwroot
# `metashare` on the PATH, so `docker compose exec app metashare status` works. Without arguments it serves HTTP.
RUN printf '%s\n' '#!/bin/sh' 'exec dotnet /app/metashare.dll "$@"' > /usr/local/bin/metashare \
 && chmod 0755 /usr/local/bin/metashare
USER $APP_UID
ENTRYPOINT ["/usr/local/bin/metashare"]
