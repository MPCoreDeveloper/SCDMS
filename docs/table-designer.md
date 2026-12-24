# Table designer

Studio's **New Table** dialog designs a new table from typed columns, generated columns, a primary
key, UNIQUE constraints, CHECK expressions, foreign keys and indexes, previews the generated DDL live
and runs it as one script on the active connection.

## Using it

1. Open `/studio` and choose **New Table** in the header (or the command palette's *New Table
   Designer*).
2. Enter a table name. The designer starts with `id INTEGER` (primary key, auto-increment) and
   `name TEXT` (not null); edit or remove them and add more columns.
3. Per column choose the type, the primary-key/auto-increment/nullable/unique flags and optionally a
   `DEFAULT` literal or expression and an inline `CHECK ( … )` expression. The *GENERATED AS (…)*
   field takes a computed-column expression (`qty * price`); the neighbouring selector chooses
   `VIRTUAL` (default) or `STORED`. Several columns with the primary-key flag form a composite key
   (written as a table-level `PRIMARY KEY ( … )`).
4. Add foreign keys (column, referenced table, optional referenced column, `ON DELETE` action) and
   indexes (name, comma-separated columns, unique flag).
5. The **Generated SQL** block updates as you type, and the validation list names everything that
   blocks creation. **Open in Query** copies the script into a new query tab.
6. **Create table** runs the script through the normal execution path. On success the dialog closes,
   the object tree refreshes and the inspector opens on the new table.

Blank editor rows are ignored, so an untouched *Add column*/*Add foreign key*/*Add index* row is
never an error.

## Generated DDL

The script mirrors the shape SharpCoreDB's own round-trip `GetCreateTableScript` emits (#574), so
the engine metadata describes the created table the same way it describes a hand-written one:

- a single-column primary key is inline (`"id" INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT`), a
  composite key becomes `PRIMARY KEY ("a", "b")`; every key column is written `NOT NULL`;
- `DEFAULT` values/expressions and single-column `CHECK ( … )` are inline on the column;
- a generated column is written `"col" TYPE GENERATED ALWAYS AS (expr) VIRTUAL|STORED` (SharpCoreDB
  2.3.16+; the engine evaluates it on every insert and update and since 2.3.17 refuses a statement
  that writes it, so the designer's probe and the data grid leave it to the engine);
- `UNIQUE ("col")` and `FOREIGN KEY ("col") REFERENCES "table"("column") [ON DELETE …] [ON UPDATE …]`
  are table constraints (referential actions are omitted for `NO ACTION`);
- every index becomes its own statement: `CREATE [UNIQUE] INDEX "name" ON "table" ("c1", "c2");`.

Identifiers are always double-quoted (with doubled inner quotes), so reserved words and spaces are
safe.

## Validation rules

Matching live metadata (`IMetadataService`) and the engine's syntax limits:

- table, column and index names: required, at most 64 characters, no control characters; a column
  may not be called `_rowid` (the engine's row locator); names are unique case-insensitively and the
  table must not collide with an existing table or view; index names must not collide with an
  existing object or with their own table;
- types: `INTEGER`, `BIGINT`, `TEXT`, `REAL`, `DECIMAL`, `BOOLEAN`, `BLOB`, `DATETIME`, `GUID`,
  `ULID`, `ROWREF` or `VECTOR` (canonical SQL names; unknown names are rejected instead of guessed);
- `AUTOINCREMENT` is accepted only on the single `INTEGER`/`BIGINT` primary-key column, and at most
  one column may use it;
- primary-key, foreign-key and index columns must be columns of the design; an index must list at
  least one column and cannot repeat one;
- a foreign key must reference an existing **table** (not a view) and, when a column is named, one
  that table has;
- `DEFAULT` and `CHECK` are authored SQL fragments with guardrails: one clause only — no `;`, no
  `--` or `/*` comment, balanced single quotes, double quotes and parentheses;
- a generated column needs a non-empty expression with the same fragment guardrails, takes only
  `VIRTUAL` or `STORED` as storage (default `VIRTUAL`), and cannot be a primary-key, `AUTOINCREMENT`
  or `UNIQUE` column and cannot carry a `DEFAULT` or column `CHECK`.

## API

| Method | Path | Purpose |
|---|---|---|
| `POST` | `/api/schema/table/preview` | Validate a design and return `{ tableName, statements, sql, errors, isValid }`; nothing is executed. |
| `POST` | `/api/schema/table` | Validate and run the script through the shared execution pipeline; returns `{ success, tableName, executedStatements, durationMs, errors, error }`. |

Both endpoints are session-scoped, send `Cache-Control: no-store` and require the antiforgery token.
Validation failures return `400` with `{ error, errors }`; `409` means no active connection; a Safe
Mode violation (only possible if a fragment ever made the script look destructive) returns `409`
with the violation list. The create endpoint runs the same `IViewerQueryService` the SQL editor
uses, so local and gRPC connections share one execution path.

## Limits

- The designer **creates** tables. Altering an existing table (`ALTER TABLE`) stays in a query tab;
  use the inspector's *Open DDL* to see the engine's round-trip script as a starting point.
- Composite `UNIQUE` constraints are expressed as a unique index in the designer; a named
  `CONSTRAINT` clause is not emitted (the engine names its constraints deterministically).
- Index kind is the engine default; `USING BTREE`/`USING HASH` is not exposed.
- A `DEFAULT`/`CHECK` fragment cannot contain `;` even inside a string literal (documented
  guardrail); use a query tab for anything more complex.
- The script runs statement by statement; if an engine error occurs after `CREATE TABLE` (for
  example a CHECK expression the parser rejects), the table may already exist and the error is
  shown next to the design.
