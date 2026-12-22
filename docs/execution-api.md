# Asynchronous execution API

SCDMS 1.x adds a JSON API for background SQL execution. The classic Razor query page still
exists during migration; the new `/studio` shell uses this API. Every execution is scoped to the
ASP.NET session that started it; another session receives `404` even when it knows the job id.

## Endpoints

| Method | Path | Purpose |
|---|---|---|
| `POST` | `/api/executions` | Start a batch; returns `202 Accepted` with the execution snapshot |
| `GET` | `/api/executions/{id}` | Read the latest immutable snapshot |
| `GET` | `/api/executions/{id}/events` | Server-Sent Events stream of snapshots |
| `DELETE` | `/api/executions/{id}` | Request cancellation |
| `GET` | `/api/exports/{executionId}/{statementIndex}?format=csv\|json` | Spool and download a result |
| `GET` | `/api/data/table?name=…` | Bounded table preview with row identity for staged editing |
| `POST` | `/api/data/table/changes?name=…` | Apply a staged insert/update/delete set atomically |
| `GET` | `/api/connections` | Open connections with per-connection capabilities |
| `POST` | `/api/connections` | Connect and activate a new local/server connection |
| `POST` | `/api/connections/{id}/activate` | Switch the active connection |
| `POST` | `/api/connections/{id}/safe-mode` | Enable/disable Safe Mode for a connection |
| `DELETE` | `/api/connections/{id}` | Close a connection |
| `GET` | `/api/workspace` | Saved queries and history for the active connection scope |
| `POST` | `/api/workspace/queries` | Save or replace a query for the active connection scope |
| `DELETE` | `/api/workspace/queries/{id}` | Delete a saved query |
| `GET` | `/api/transactions` | Current transaction state plus capability support/reason |
| `POST` | `/api/transactions` | Begin a transaction when the capability is offered |
| `POST` | `/api/transactions/commit` | Commit the active transaction |
| `DELETE` | `/api/transactions` | Roll back the active transaction |

`POST` and `DELETE` require the antiforgery token from:

```html
<meta name="scdb-request-verification-token" content="…" />
```

The browser sends it as the `RequestVerificationToken` header. Executions require an active SCDMS
session; without a connection the API returns `409 Conflict`.

## Request

```json
{
  "sql": "SELECT @id AS id; SELECT name FROM people WHERE id = @id;",
  "parametersJson": "{\"@id\": 42}",
  "confirmDestructive": false
}
```

`confirmDestructive` must only be set after the user confirms the `safeMode` findings returned by a
`409 Conflict`. See [safe-mode.md](safe-mode.md).

## Snapshot

```json
{
  "id": "…",
  "status": "Succeeded",
  "statementCount": 2,
  "currentStatement": 2,
  "targetDisplay": "C:\\data\\catalog",
  "canCancel": false,
  "statements": [
    {
      "index": 1,
      "sqlPreview": "SELECT @id AS id",
      "status": "Succeeded",
      "columns": [{ "name": "id", "clrType": "Int64" }],
      "rows": [[42]],
      "affectedRows": 0,
      "truncated": false,
      "durationMs": 4
    }
  ]
}
```

Every statement in the batch has its own status, columns, rows, affected-row count, duration and
error. Values keep their JSON numeric/string/boolean/null types. The current implementation returns
rows as arrays aligned with `columns`.

## Limits and lifecycle

- Maximum 100 statements per batch.
- `SCDMS:QueryTimeoutSeconds` applies per statement.
- `SCDMS:ResultRowLimit` applies per statement; larger result sets are marked `truncated`.
- At most 50 completed jobs are retained; completed jobs expire after 15 minutes.
- Jobs are held in process memory. A future distributed deployment needs an external job store.
- The connection string is retained only while the job runs and is cleared from the job snapshot
  context on completion. It is never serialized into an API response.
- Cancellation is cooperative. The API reports `Cancelling` until the runner reaches a terminal
  `Cancelled` state.

## Transactions

SCDMS wires async executions to the same session transaction connection and serializes execution
against commit/rollback with a per-transaction gate. SharpCoreDB **2.3.11** includes the local ADO.NET
provider commit defect from issue #546 and the real server transactions from 2.3.3; the former canary
`TransactionScope_RunsOnTheLiveConnectionUntilCommit` now runs in CI.

- Local directory and single-file connections advertise `sql.transactions` as offered.
- Read-only local connections keep Studio transactions limited.
- Server connections advertise transactions as offered as well: since SharpCoreDB 2.3.3 `Begin`,
  `Commit` and `Rollback` open and settle a storage transaction, so statements executed through the
  SCDMS session (including the async execution API) are enlisted and a rollback discards them.
  [`tools/ServerProbe`](../tools/ServerProbe/Program.cs) asserts that rollback behaviour against the
  image in use. Since SharpCoreDB 2.3.5 the server also releases a session's storage transaction on
  every removal path — `Disconnect`, the 30-minute expiry sweep, quota cleanup and REST — so a client
  that disappears without disconnecting can no longer block later transactions for the life of the
  process ([#563](https://github.com/MPCoreDeveloper/SharpCoreDB/issues/563) is fixed). Since 2.3.6 the
  client itself ends the session on `CloseAsync`/`DisposeAsync`, so a graceful close also releases the
  transaction immediately instead of waiting for the sweep
  ([#566](https://github.com/MPCoreDeveloper/SharpCoreDB/issues/566) is fixed).
- The staged Data changeset endpoint uses a dedicated connection and one transaction — the provider
  for a local connection, the gRPC client for a server connection; see [data-preview.md](data-preview.md).

## Connection registry

Open connections live in the session-scoped `ConnectionRegistry`. The active entry is what all
existing services use. Switching/removing through `/api/connections` clears the active transaction
first and returns only credential-free descriptors with a capability contract per connection. See
[multi-connection.md](multi-connection.md).

## Safe Mode

Every execution is checked before a job is created. Destructive statements return `409` with a
`safeMode` findings array unless the request carries an explicit `confirmDestructive: true`. See
[safe-mode.md](safe-mode.md).

## Exports

The export endpoint re-executes one successful row-returning statement with its original parameters,
spools CSV or JSON to a temporary file and then streams that file to the browser. It never serializes
the full result into the DOM. See [exports.md](exports.md) for formats, limits and cleanup.

## Workspace API
- History is written server-side after every terminal execution. It stores the full SQL, target,
  status and a preview, but deliberately stores an **empty** `parametersJson` so bound credentials or
  tokens never land in history.
- Saved queries are scoped by connection mode and a credential-free target key. A saved query is
  replaced when the same name is saved for the same target.
- Both lists are filtered to the active target; global entries without a target remain visible.
- Write operations require the antiforgery header shown above.

## Studio shell

`/studio` (the default UI: `/` redirects to it) is the first UI consumer:

- server-rendered session/table bootstrap;
- the existing CSP-safe SQL highlighting script;
- POST/SSE execution with polling fallback;
- Run and Cancel;
- typed result cards per statement;
- multiple persistent query tabs, scoped to the connection target in local storage;
- Objects, Saved and History sidebar panes;
- virtualized grid rendering above 120 rows, with bounded server row limits still authoritative;
- capability-gated transaction controls with the engine reason in the tooltip.
- link to the classic UI (`/classic`).

The page redirects through the classic bootstrap page (`/classic`) when no session exists, so
first-launch connection creation remains in one place. The API and shell will replace the classic
query flow only after transaction, history, saved-query and editing parity exists.
