#!/usr/bin/env bash
# Fast checks: locked restore, build with warnings as errors, formatting and analyzers, unit tests, and the web
# app's lint, type check, unit tests, and formatting. Runs in development and on every CI event. Needs no Docker.
set -euo pipefail

cd "$(dirname "$0")/.."
export DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1 DOTNET_CLI_UI_LANGUAGE=en
configuration="${CONFIGURATION:-Release}"

step() { printf '\n==> %s\n' "$1"; }

step "Restore .NET packages (locked mode)"
dotnet restore Metashare.slnx --locked-mode

step "Build ($configuration, warnings are errors)"
dotnet build Metashare.slnx --no-restore --configuration "$configuration"

step "Verify formatting and analyzers"
dotnet format Metashare.slnx --no-restore --verify-no-changes

step "Unit tests"
dotnet test tests/Metashare.Core.Tests --no-build --configuration "$configuration"
dotnet test tests/Metashare.Server.Tests --no-build --configuration "$configuration"

if [[ -f web/package.json ]]; then
  if [[ ! -d web/node_modules ]]; then
    step "Install web dependencies"
    npm --prefix web ci
  fi
  step "Web app checks"
  npm --prefix web run check
fi

printf '\nAll fast checks passed.\n'
