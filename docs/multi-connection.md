# Multi-connection registry

SCDMS keeps every open local/server connection in a session-scoped registry. The active connection
still drives the classic query page, execution API, metadata service and capability contract, while
Studio can switch between connections without re-entering credentials.

## Model

- `IConnectionRegistry` persists the registry in the server-side ASP.NET session under
  `Scdms.ConnectionRegistry`.
- Each entry has a stable `Guid`, the full `ViewerSessionState`, and a last-used timestamp.
- `ViewerSessionState` contains credentials, so it is **never** returned by an API. Clients receive
  `ConnectionDescriptor`: id, name, mode, display target, storage/read-only flags and the
  per-connection `CapabilityContract`.
- The legacy `Scdms.ActiveConnection` key is migrated automatically on first read and then removed.
- Connecting to the same credential-free target key replaces the existing entry instead of adding a
  duplicate. The stable id is retained.
- `SCDMS:MaxConnections` (default 12) caps the registry. Reaching the cap returns a clear error; the
  registry never silently evicts an open connection.

## Switching and removal

`StudioConnectionService` coordinates registry changes:

1. verify the target connection exists;
2. clear the active transaction for the current session;
3. activate or remove the registry entry;
4. when the active entry is removed, select the most-recently-used remaining connection;
5. build safe descriptors with capabilities for the response.

Transactions are session-scoped, not connection-scoped, so they are always cleared before switching.
The connection picker and close button reload `/studio`, which rehydrates tables, capabilities and the
target-specific tab storage.

## API

| Method | Path | Purpose |
|---|---|---|
| `GET` | `/api/connections` | Credential-free descriptors plus `activeConnectionId` |
| `POST` | `/api/connections` | Connect a `ConnectionRequest` and make it active |
| `POST` | `/api/connections/{id}/activate` | Switch the active connection |
| `DELETE` | `/api/connections/{id}` | Remove a connection; selects the next active entry |

`POST` and `DELETE` require the antiforgery header. The response shape is intentionally limited to
`ConnectionDescriptor`; passwords and connection strings never leave the server.

## Studio UI

The header renders a connection picker populated from `/api/connections`. Each option carries the
connection display target, read-only flag and offered-capability count in its tooltip. Selecting an
option posts the activation and reloads the shell; the close button removes the active entry.

## Limits

- The registry is per browser session and per SCDMS process; it is not shared across users or nodes.
- Removing a connection does not delete its database.
- A future connection pool should reuse validated sessions behind this registry rather than opening a
  fresh probe for every switch.
