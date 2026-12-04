# Object Explorer and Open Anything

Studio exposes a read-only catalog view of the active connection.

## Object tree

- The tree is populated from `GET /api/catalog/objects` and refreshes after each terminal execution,
  so tables created/dropped by the current session appear without a page reload.
- The existing sidebar filter still applies after each refresh.
- Clicking a table opens the inspector; double-clicking opens and runs a 100-row preview.
- While the Data activity is active, clicking a table loads its bounded preview with staged editing instead.
- The current selection is highlighted.

## Inspector

`GET /api/catalog/inspect?name=…` returns:

- table name;
- columns with data type, nullability, hidden flag and primary/unique/auto-increment metadata;
- primary-key columns, unique constraints and the `_rowid` locator for keyless tables;
- index and trigger names;
- approximate DDL.

The inspector offers:

- **Preview 100** — opens a new tab and runs a bounded `SELECT`;
- **Browse data** — opens the Data activity with staged editing on this table;
- **Open SELECT** — opens the unbounded `SELECT` without running it;
- **Count rows** — opens and runs `COUNT(*)`;
- **Open DDL** — opens the approximate `CREATE TABLE` text without running it.

DDL is explicitly marked approximate because the current metadata route does not expose foreign-key
and check constraints.

## Open Anything

Open Anything uses the command palette (`Ctrl+O`, `Ctrl+K`, `Ctrl+Shift+P` or `F1`) and searches:

- commands;
- table names;
- saved queries;
- the latest 25 history entries.

Selecting a table opens the inspector. Selecting a saved query/history entry opens it in a new query
tab. Catalog search returns at most 200 table names; column discovery is performed by the inspector.

## API

| Method | Path | Purpose |
|---|---|---|
| `GET` | `/api/catalog/objects?q=` | Search table names for Open Anything |
| `GET` | `/api/catalog/inspect?name=` | Table columns, indexes, triggers and approximate DDL |

Both endpoints are read-only, session-scoped and return no credentials. They use the existing
`IMetadataService`, so local and server connections share the same mapping.

## Limits

- Views/other object kinds are not yet exposed by the metadata route; only tables are listed.
- Column-level Open Anything results are intentionally deferred; use the inspector.
- Inspector actions that run SQL go through the normal execution API and Safe Mode.
