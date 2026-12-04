# Data activity and staged editing

Studio's **Data** activity is a bounded table browser with staged cell and row editing. It is the
first end-to-end data workflow built on SharpCoreDB 2.3.2 row identity and local provider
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
- Every changeset runs on a dedicated local connection inside one provider transaction. Any
  validation, concurrency or engine failure rolls the whole set back.
- Safe Mode requires explicit confirmation for a changeset.
- Server-mode connections are browsable but not editable: the 2.3.2 server exposes columns and primary
  keys through `PRAGMA table_info`, yet its transaction endpoints do not enlist statements, so a
  changeset could not be rolled back.

## Engine contract

SharpCoreDB 2.3.2 (issue #546 fixes) provides:

- `ColumnInfo.IsPrimaryKey`, `IsUnique`, `IsAutoIncrement`, `DefaultValue`, `DefaultExpression`;
- `TableInfo.PrimaryKeyColumns`, `UniqueConstraints` and `RowIdColumn`;
- working local provider transaction commit/rollback;
- `LIMIT … OFFSET`, quoted `ORDER BY … DESC` and local `PRAGMA table_info`.

SCDMS uses the primary key, or the documented `_rowid` locator for a keyless directory table, and
passes it to the changeset API. The UI still requests a bounded first page; offset paging can be
added on top of the same contract later.

## Limitations

- The Studio UI stages updates and deletes; the changeset API also accepts inserts.
- No filters yet; use a query tab for arbitrary predicates.
- No offset paging in the UI yet; the preview is the first N rows for a chosen order.
- Only tables are listed; views are not exposed by the current metadata route.
- Sorting is single-column and always server-side.
- Editing is local-only. The published server image is 2.3.2 and server mode does connect, but the
  server's transaction endpoints do not enlist statements (autocommit), so a staged changeset could
  not be applied atomically; server-mode editing stays gated until that upstream gap is closed
  ([`tools/ServerProbe`](../tools/ServerProbe/Program.cs) reports the behaviour per image).
