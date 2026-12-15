# 0001 Solution layout and libraries

**Status** — Accepted

**Date** — 2026-12-14

## Context

The [vision](../../Vision.md#operating-a-public-share) fixes ASP.NET Core on .NET 10, React, PostgreSQL, and Docker Compose. Everything else is an engineering choice. Several people or agents work on the code in parallel, so the layout must keep their changes apart.

## Decision

```text
src/Metashare.Core/            Pure rules without I/O: record documents, validation, name matching,
                               comparison and merge, OSHash, policies, SemVer selection
src/Metashare.Server/          ASP.NET Core host: data access, three HTTP surfaces, background worker, CLI
web/                           React, TypeScript, and Vite single-page app
tests/Metashare.Core.Tests/    Fast unit tests
tests/Metashare.Server.Tests/  Fast unit tests for server logic that needs no database
tests/Metashare.Extended.Tests/ Extended tests with PostgreSQL and the in-process server
tests/Metashare.TestHost/      Private fixture host, see record 0006
tests/e2e/                     Playwright browser suite
tests/conformance/             Runner for the pinned pacanido conformance suite
tests/ops/                     Installation, upgrade, restore, and load scenarios
deploy/                        Compose files, Caddyfile, example configuration
scripts/                       check.sh for fast checks, extended-tests.sh for extended suites
docs/api/                      Published contracts and examples
```

**One server binary.** `Metashare.Server` builds the assembly `metashare`. Without arguments it serves HTTP. With arguments it runs one of the [eight CLI commands](../../Vision.md#command-line-setup-and-recovery) through System.CommandLine. The CLI and the web app call the same application services.

**Feature modules.** Server code lives in `Features/<Area>/`. Each area implements `IFeatureModule` with `ConfigureServices` and `MapEndpoints`. The host discovers modules by scanning the assembly, so a new feature edits no shared registration file. Endpoints are minimal APIs that delegate to application services. Authorization, validation, moderation, and publication live in those services, never in an endpoint, so the web and API entry points share them.

**Routes.** The API base URL is `/api/`.

| Prefix | Surface | Authentication |
|---|---|---|
| `/api/v1/` | Metadata Source API | Personal bearer key |
| `/api/contributions/v1/` | Contribution API | Personal bearer key |
| `/api/web/` | First-party API of the web app. Not a public contract | Session cookie and request forgery token |
| `/healthz`, `/readyz` | Liveness and readiness | None |

Every other path serves the built web app with a fallback to `index.html`.

**Libraries.** EF Core 10 with Npgsql and snake_case naming for mapping and queries, raw SQL where locking or search needs it. xUnit and Testcontainers for .NET tests. React 19, React Router, TanStack Query, lucide-react icons, and plain CSS with design tokens. Vitest, ESLint, Prettier, and Playwright for the web app. Central package management with lock files for NuGet and `package-lock.json` for npm. Nullable reference types, analyzers, and warnings as errors are on for all projects.

Added with M2: `react-markdown` with `remark-gfm` renders community documents and the landing text from Markdown without raw HTML, and `qrcode-generator` draws the two-factor enrollment code in the browser so the secret never leaves the page.

Alternatives considered: a single project (rejected because pure rules need fast tests without a database), ASP.NET Core Identity stores (rejected in record 0004), a component library (rejected because the [UI study](../../design/concept/README.md) needs few custom components).

## Consequences

Pure rules are testable in milliseconds. Parallel work on separate features rarely touches the same file. The web app's private API can change freely, while the two public APIs follow their contracts. A second server binary would need the application services extracted from `Metashare.Server`.
