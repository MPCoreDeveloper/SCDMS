# ADR-0001: Razor host with TypeScript interaction islands

- Status: Accepted
- Date: 2026-12-03

## Context

SCDMS is a local-first .NET 11 web application with an existing Razor Pages shell, secure headers,
installation flow, Docker and Aspire integration. The current single page must become faster and more
modular without creating a second desktop application or discarding the supported deployment model.

## Decision

Keep ASP.NET Core and Razor Pages as the application host. Extract behavior into versioned HTTP APIs
and introduce small TypeScript interaction islands for the object explorer, editor, result grid and
SharpCoreDB studios. A full SPA migration, React requirement or Blazor Server circuit is not part of
the migration.

The server remains responsible for authentication, session state, database access, capability
detection and safety enforcement. TypeScript owns browser-only interaction state and never receives
database credentials.

## Consequences

- Existing installers, containers, Aspire hosting and `SafeWebCore` headers remain valid.
- UI islands can be delivered and tested independently behind feature flags.
- Endpoint contracts and shared typed models become mandatory.
- The repository needs a small frontend build and browser-test pipeline.
- Long-term consistency depends on avoiding new logic in the monolithic page model.
