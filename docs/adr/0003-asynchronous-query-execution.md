# ADR-0003: Asynchronous query execution with streamed progress

- Status: Accepted
- Date: 2026-12-03

## Context

The current page waits for a complete SQL batch, keeps only the final resultset and rerenders the
whole page. This blocks cancellation, progress, multiple resultsets and reliable large-result
export.

## Decision

Model each request as a server-side execution:

1. `POST /api/executions` accepts SQL, a statement selection, parameters and an explicit connection
   id. It returns an execution id immediately.
2. A streamed response reports statement start, columns, row pages, warnings, completion, errors and
   truncation per statement.
3. `DELETE /api/executions/{id}` requests cancellation. The UI reports cancellation only after the
   server confirms it; engine limitations are surfaced honestly.
4. Results are typed, per-statement and paged. Server-side buffering has explicit row/byte/time
   limits and is cleaned up deterministically.
5. Export addresses the complete selected resultset, not the currently rendered DOM rows.
6. A transaction-scoped connection serializes only operations that share that transaction.

The engine/parser contract, not a SCDMS regex, determines whether SQL is safe to classify or split.

## Consequences

- The execution service and APIs can be tested without a browser.
- Long operations receive stable identities and observable states.
- The UI must handle partial, cancelled and failed executions.
- Resource limits and cleanup are part of the API contract.
