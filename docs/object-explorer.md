# Object Explorer and Open Anything

Studio exposes a read-only catalog view of the active connection.

## Object tree

- The tree is populated from `GET /api/catalog/objects` and refreshes after each terminal execution,
  so tables, views and procedures created/dropped by the current session appear without a page reload.
- Each item is tagged `kind` = `table`, `view`, `procedure` or `sequence`; views, procedures and sequences get their own icon
  and a `view`/`procedure`/`sequence` badge.
- The existing sidebar filter still applies after each refresh.
- Clicking an object opens the inspector; double-clicking opens and runs a 100-row preview (a
  procedure or sequence has no rows, so its inspector opens instead).
- While the Data activity is active, clicking a table loads its bounded preview with staged editing instead.
- The current selection is highlighted.

## Inspector

`GET /api/catalog/inspect?name=…` returns:

- object name, `kind` (`table`/`view`) and `schema`/`localName` (SharpCoreDB 2.3.17, issue #874);
- for a view: its defining `SELECT` when the active route exposes it;
- columns with data type, nullability, hidden flag and primary/unique/auto-increment metadata, plus
  computed columns (`generationExpression`, `generatedStorage`) and `GENERATED AS IDENTITY` columns
  (`identityGeneration`, `identityStart`, `identityIncrement`) reported by SharpCoreDB 2.3.17;
- primary-key columns, unique constraints and the `_rowid` locator for keyless tables;
- every constraint the engine publishes: `PRIMARY KEY`, `UNIQUE`, `NOT NULL`, `FOREIGN KEY` (with the
  referenced table/columns, referenced constraint and `ON UPDATE`/`ON DELETE` actions) and `CHECK`
  (with its expression) — a declared `CONSTRAINT name` is reported as the constraint's name;
- index and trigger names;
- a `CREATE` script plus `ddlIsApproximate`.

A stored procedure is described by its own route, `GET /api/catalog/procedure?name=…`, because it has
no columns, key or row locator: it returns the declared parameters (`IN`/`OUT`/`INOUT`), the engine's
body and the rebuilt `CREATE PROCEDURE` script (SharpCoreDB 2.3.11, issue #658).

A sequence is described by `GET /api/catalog/sequence?name=...` (SharpCoreDB 2.3.17, issue #874): its
schema, declared `START WITH` / `INCREMENT BY`, the last handed-out value (`null` before the first
`NEXT VALUE FOR`) and the `CREATE SEQUENCE` script.

The inspector offers:

- **Preview 100** — opens a new tab and runs a bounded `SELECT`;
- **Browse data** — opens the Data activity with staged editing on this table;
- **Open SELECT** — opens the unbounded `SELECT` without running it;
- **Count rows** — opens and runs `COUNT(*)`;
- **Open DDL** — opens the `CREATE` script without running it.

## DDL and constraints

SharpCoreDB 2.3.11 publishes a round-trip script (`IMetadataProvider.GetCreateTableScript`, gRPC
`GetSchema(include_create_table_script: true)`) and constraint metadata (issues #574/#570), so SCDMS
shows the engine's own `CREATE TABLE` instead of reconstructing one. `ddlIsApproximate` is now only
`true` when:

- the engine returned no script (an older 2.x engine), in which case SCDMS rebuilds the statement from
  columns, keys, foreign keys and checks and marks it approximate; or
- the object is a view whose definition the active route does not expose (the gRPC route reports views
  but not their defining `SELECT`).

Both former engine limits are gone since SharpCoreDB 2.3.9, and SCDMS reports what the engine actually
returns instead of guessing:

- **CHECK expressions, views, stored procedures and declared indexes are persisted.** They used to be
  session-scoped, so a reopened database reported every other constraint but its `CHECK` and forgot its
  views; since 2.3.9 both storage layouts keep the whole constraint set plus the catalogue (single-file
  mode also enforces `CHECK` for the first time), so the metadata route — one fresh handle per call —
  describes the same object the creating session did.
- **A materialized view is reported as declared.** `CREATE MATERIALIZED VIEW` is a persisted flag
  (`ViewInfo.IsMaterialized` → `isMaterialized`), not a runtime promise: the engine re-runs the
  definition for every query, so no result is cached and there is no `REFRESH`. The inspector says so
  in as many words instead of implying precomputed rows.
- **Indexes carry their definition.** The inspector prints `ix_orders_customer (customer, amount BTREE)`
  from the persisted definition (columns, engine kind, uniqueness) instead of a bare name; the engine
  reports it through `information_schema.indexes` locally and `GetSchema` over gRPC.

## Open Anything

Open Anything uses the command palette (`Ctrl+O`, `Ctrl+K`, `Ctrl+Shift+P` or `F1`) and searches:

- commands;
- table and view names;
- saved queries;
- the latest 25 history entries.

Selecting an object opens the inspector. Selecting a saved query/history entry opens it in a new query
tab. Catalog search returns at most 200 objects; column discovery is performed by the inspector.

## API

| Method | Path | Purpose |
|---|---|---|
| `GET` | `/api/catalog/objects?q=` | Search table, view and procedure names for Open Anything |
| `GET` | `/api/catalog/inspect?name=` | Columns, constraints, indexes, triggers and DDL |
| `GET` | `/api/catalog/procedure?name=` | Parameters, body and `CREATE PROCEDURE` script of a stored procedure |
| `GET` | `/api/database/backups` | Backups of the active connection (see [backups.md](backups.md)) |

These endpoints are read-only, session-scoped and return no credentials. They use the existing
`IMetadataService`, so local and server connections share the same mapping.

## Limits

- Column-level Open Anything results are intentionally deferred; use the inspector.
- Inspector actions that run SQL go through the normal execution API and Safe Mode.
- A view is read-only: the Data activity previews it but refuses staged edits.

