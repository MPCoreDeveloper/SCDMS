# Data activity and staged editing

Studio's **Data** activity is a bounded table browser with staged cell and row editing. It is the
first end-to-end data workflow built on SharpCoreDB 2.3.10 row identity and local provider
transactions.

## Using it

1. Open `/studio`.
2. Select **Data** in the activity rail.
3. Choose a table, row limit (50/100/200) and click a column header to sort.
4. Double-click an editable cell to stage a value. Press **Enter** to accept it or **Esc** to cancel.
5. Use the row's **×** button to stage a delete.
6. **Save changes** applies the whole set in one transaction; **Discard** reloads the table.

The grid shows typed values as text, `NULL` as a distinct value and a row count/duration. Tables with
more rows than the selected limit show **more rows available**. Primary-key and row-id cells are not
editable. An empty edit input writes `NULL`.

## Read API

`GET /api/data/table?name=welcome&limit=100&orderBy=id&descending=false`

| Parameter | Required | Notes |
|---|---|---|
| `name` | yes | Must match a table from live metadata. |
| `limit` | no | Defaults to 100; clamped to 200 and to `SCDMS:ResultRowLimit`. |
| `orderBy` | no | Must match a visible column; defaults to the primary key or first visible column. |
| `descending` | no | Defaults to `false`. |

Response:

```json
{
  "table": "welcome",
  "columns": [
    { "name": "id", "dataType": "INTEGER", "isNullable": false, "isPrimaryKey": true, "isIdentity": true, "isEditable": false },
    { "name": "message", "dataType": "TEXT", "isNullable": false, "isPrimaryKey": false, "isIdentity": false, "isEditable": true }
  ],
  "rows": [["1", "Welcome to SharpCoreDB!", "2026-01-01 00:00:00"]],
  "identityColumns": ["id"],
  "rowKeys": [{ "id": "1" }],
  "limit": 100,
  "orderBy": "id",
  "descending": false,
  "hasMore": false,
  "durationMs": 3,
  "truncated": false,
  "editingSupported": true,
  "editingReason": null
}
```

`identityColumns` is the declared primary key, or the documented `_rowid` locator for a keyless
directory table. `rowKeys` is parallel to `rows`, so the browser can stage an edit without guessing
from the visible values. The endpoint returns `404` for an unknown table, `400` for invalid input and
`409` when no connection is active. It is session-scoped and sends `Cache-Control: no-store`.

## Changeset API

`POST /api/data/table/changes?name=welcome`

```json
{
  "confirmDestructive": true,
  "changes": [
    {
      "kind": "update",
      "key": { "id": "1" },
      "values": { "message": "Updated welcome" },
      "originalValues": { "message": "Welcome to SharpCoreDB!" }
    },
    {
      "kind": "delete",
      "key": { "id": "3" },
      "originalValues": { "message": "Use the Tools menu …" }
    },
    {
      "kind": "insert",
      "values": { "message": "New row" }
    }
  ]
}
```

`kind` is `insert`, `update` or `delete`. Updates/deletes require `key`; `originalValues` adds
optimistic concurrency checks for the changed columns. Inserts support auto-increment keys by
omitting the key column. The endpoint returns:

```json
{ "table": "welcome", "inserted": 1, "updated": 1, "deleted": 1, "affectedRows": 3, "durationMs": 7 }
```

Safe Mode requires `confirmDestructive: true`; the Studio save flow shows that confirmation. A
concurrent row change produces a `409` and the whole transaction rolls back.

## Safety model

- Table/column/key names are validated against `IMetadataService`, then quoted before they enter SQL.
- The read endpoint only builds a `SELECT`; it never accepts SQL or `WHERE` fragments from the browser.
- The changeset endpoint builds parameterized `INSERT`/`UPDATE`/`DELETE` statements and never
  concatenates user values into SQL.
- Primary-key or `_rowid` identity is mandatory; a table without either is read-only.
- Every changeset runs on one dedicated connection inside one transaction — the embedded provider for a
  local connection, the gRPC client for a server connection. Any validation, concurrency or engine
  failure rolls the whole set back.
- Safe Mode requires explicit confirmation for a changeset.
- Server-mode connections are editable too: SharpCoreDB 2.3.3 made server transactions real, so a
  changeset commits or rolls back as one unit, and `rowsAffected` from the server drives the
  concurrency check. Row identity comes from the server's `GetSchema` (primary key, or the documented
  row locator for a keyless table).

## Engine contract

SharpCoreDB 2.3.10 (issue #546 fixes, the 2.3.3 server work, the #563 session release, the #566
graceful close, the #570/#574 metadata work and the 2.3.9 catalog persistence) provides:

- `ColumnInfo.IsPrimaryKey`, `IsUnique`, `IsAutoIncrement`, `DefaultValue`, `DefaultExpression`;
- `TableInfo.PrimaryKeyColumns`, `UniqueConstraints`, `RowIdColumn` and `Type` (`TABLE`/`VIEW`);
- `IMetadataProvider.GetConstraints` (PK/UNIQUE/NOT NULL/FOREIGN KEY/CHECK) and
  `GetCreateTableScript` (round-trip `CREATE TABLE`), plus `GetViews`;
- working local provider transaction commit/rollback, and real server transactions over gRPC;
- `LIMIT … OFFSET`, quoted `ORDER BY … DESC` and local `PRAGMA table_info`;
- `GetSchema` on the client (columns with types, keys, constraints, indexes, row locator, object type
  and an opt-in `create_table_script`).

SCDMS uses the primary key, or the documented `_rowid` locator for a keyless directory table, and
passes it to the changeset API. The UI still requests a bounded first page; offset paging can be
added on top of the same contract later.

## Limitations

- The Studio UI stages updates and deletes; the changeset API also accepts inserts.
- No filters yet; use a query tab for arbitrary predicates.
- No offset paging in the UI yet; the preview is the first N rows for a chosen order.
- The Data activity lists tables only: a view is previewable from the object tree, but it has no key
  or row locator, so staged editing is refused for it.
- Sorting is single-column and always server-side.
- Editing works on local *and* server connections; only a read-only local connection, or a table
  without a primary key or documented row locator, is refused — with the reason shown in the UI
  ([`tools/ServerProbe`](../tools/ServerProbe/Program.cs) verifies the server path per image).
- Editing works on local *and* server connections; only a read-only local connection, or a table
  without a primary key or documented row locator, is refused — with the reason shown in the UI
  ([`tools/ServerProbe`](../tools/ServerProbe/Program.cs) verifies the server path per image).
