#!/usr/bin/env bash
# Fast checks: locked restore, build with warnings as errors, formatting and analyzers, unit tests, the web app's lint,
# type check, unit tests, and formatting, and the tests of the release and nightly scripts in scripts/ci. Runs in
# development, in ci.yml, and before every release. Needs no Docker.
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

  # Release tag selection, the pinned Compose file, and the nightly failure issue lifecycle (decision record 0029).
  # Plain Node.js modules with the built-in test runner, formatted with the web app's Prettier settings.
  step "Release and nightly script tests"
  node --test 'scripts/ci/test/*.test.mjs'
  web/node_modules/.bin/prettier --config web/.prettierrc.json --check scripts/ci
fi

printf '\nAll fast checks passed.\n'
