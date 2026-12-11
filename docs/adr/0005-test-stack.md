# ADR-0005: xUnit v3, Stryker.NET and Playwright quality stack

- Status: Accepted
- Date: 2026-12-03

## Context

SCDMS needs unit, integration, mutation and browser-level confidence on .NET 11. Test tooling must
work with the centralized package setup, run on the supported operating systems and remain useful as
the UI grows.

## Decision

- Use **xUnit.net v3** (`xunit.v3.mtp-v2`) on Microsoft.Testing.Platform.
- Use **Stryker.NET 5.2.0** with its MTP runner, pinned in the local tool manifest.
- Keep mutation scope aligned with fully tested product files and fail CI below the measured threshold.
- Use **Playwright** from an xUnit v3 E2E project. The fixture starts the built app on an isolated port
  and temporary data directory.
- Run unit/integration tests on Windows, Linux and macOS. Run Chromium, Firefox and WebKit E2E in a
  dedicated Linux matrix.

## Consequences

- Tests use one framework and one runner model.
- Integration tests exercise the real SharpCoreDB 2.3.11 local engine/provider and persistence; the
  2.3.11 network client/server contract remains covered separately.
- Mutation scores cannot be inflated by untested files outside the configured scope.
- Browser binaries are not needed in the fast unit matrix.
- Microsoft.Testing.Platform 2.x is currently marked Legacy by NuGet but remains the maintained test
  framework dependency; vulnerabilities remain transitively audited and direct deprecations fail CI.
