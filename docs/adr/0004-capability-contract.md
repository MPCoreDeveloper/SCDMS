# ADR-0004: Runtime capability contract for SharpCoreDB features

- Status: Accepted
- Date: 2026-12-03

## Context

SharpCoreDB local and gRPC connections do not automatically expose identical features. Storage mode,
engine version, optional packages, server security and execution location all affect what SCDMS may
offer. Untested assumptions in the UI would produce broken or misleading actions.

## Decision

Every connection exposes a versioned capability contract containing:

- engine and protocol version;
- local/server mode, storage mode and read-only state;
- authenticated role and permission facts supplied by the server;
- supported SQL features and limits;
- available analytics, search, vector, graph and time-series operations;
- administrative operations and whether a preview/confirmation is required;
- reasons and documentation links for unavailable features.

Capabilities come from real engine/client contracts and explicit probes, never only from a version
string. UI actions are disabled with an explanation when unsupported. Capability-gated builders always
show the SQL or code they will execute.

## Consequences

- Local and remote parity becomes an explicit engineering deliverable.
- The UI can be honest without hiding entire feature areas.
- New SharpCoreDB features require an adapter and contract tests.
- Silent fallbacks to local-only execution are forbidden.
