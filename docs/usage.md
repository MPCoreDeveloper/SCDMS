# SCDMS — Primary Studio Tool

**This is the recommended database studio for SharpCoreDB.** It replaces the legacy `SharpCoreDB.Viewer` Avalonia desktop application, which is now **deprecated**.

SCDMS is a local-first Razor Pages application for inspecting and operating SharpCoreDB databases with secure defaults.

## Key capabilities

- Local connection mode (directory or single-file)
- Network server connection mode (SharpCoreDB gRPC server)
- SafeWebCore strict A+ security profile
- SQL editor with named parameter JSON payloads
- Result grid for executed SELECT statements
- Table explorer and metadata browser (columns, indexes, triggers)
- Transaction controls (begin, commit, rollback)
- Saved query library with scoped visibility per connection target
- Query execution history with success/failure status
- Workspace import/export as JSON

## Built-in databases

The viewer ships with one default database and two sample databases:

| Database | Purpose | Created when |
|---|---|---|
| `scdb` | Default scratch database with a small `welcome` table | Automatically on first launch |
| `contoso` | Retail sample (customers, products, orders, order items, inventory) | On demand (sidebar **Database Actions** or **File** menu) |
| `adventureworks` | Cycles manufacturer sample (products, customers, sales orders, territories) | On demand (sidebar **Database Actions** or **File** menu) |

**Password:** all built-in databases are created with the default password **`scdb`**.
You need it when reconnecting manually (recent connection profiles intentionally do not persist passwords).

**Storage location:** `%LOCALAPPDATA%\SCDMS\Data\<name>` (e.g. `C:\Users\<you>\AppData\Local\Scdms\Data\contoso`).

**Changing the defaults:** edit `appsettings.json`:

```json
"SCDMS": {
  "DefaultDatabaseName": "scdb",
  "DefaultDatabasePassword": "scdb",
  "DefaultDatabasePath": "",
  "SampleDatabasesDirectory": ""
}
```

- `DefaultDatabasePassword` applies to newly created built-in databases. Existing databases keep the password they were created with — delete the database folder to re-create it with a new password.
- `DefaultDatabasePath` overrides the storage folder of the default database.
- `SampleDatabasesDirectory` overrides the root folder for all built-in databases.

## SQL dialect profile, SQLite rowid and writer concurrency (local connections)

SharpCoreDB 2.3.16+ selects a **SQL dialect profile** and a **SQLite rowid mode** per connection, and
2.3.18 adds the opt-in **writer concurrency mode** (requirement R-CW; the provider carries it since 2.3.19 and
transactions run on the MVCC store since 2.3.20); the engine never guesses a dialect
per statement. SCDMS passes the selected values to the engine on every local open
(`DatabaseOptions.DatabaseConfig`) and in the provider connection string of every query, data preview,
SQL export/import and MCP call.

| SQL dialect (`LocalSqlDialect`) | Semantics |
|---|---|
| `Native` (default) | SQLite-like semantics plus the SharpCoreDB extensions. |
| `Sqlite` | Strict SQLite compatibility; implies 64-bit `INTEGER` affinity (`Long`). |
| `Postgres` | PostgreSQL profile: casts, `SERIAL`, PostgreSQL functions; `rowid` names refused. |
| `TSql` | T-SQL / SQL Server profile: `TOP`, `OUTPUT`, `DECLARE`, `GO`, T-SQL functions and catalogs. |

| SQLite rowid (`LocalSqliteRowIdMode`) | Keyless tables |
|---|---|
| `NativeUlid` (default) | Hidden ULID `_rowid` only; plain `rowid`/`oid`/`_rowid_` is refused. |
| `VirtualInteger` | Also carries a persisted virtual integer `rowid` with SQLite's max+1 semantics. |

| Writer concurrency (`LocalConcurrencyMode`) | Engine behaviour |
|---|---|
| `SingleWriter` (default) | The existing engine: one writer at a time, directory or single-file layout. |
| `MultiWriter` | Tables live on the MVCC row store (`mvcc.log`): overlapping writers, snapshot readers that never wait, per-row first-committer-wins conflicts, transactions on the MVCC store for every embedded entry point (2.3.20); **directory layout only** — a `.scdb` path refuses the mode, an existing single-writer directory refuses MultiWriter (convert it with `DatabaseFactory.ConvertToMultiWriter`), and a multi-writer directory refuses a single-writer open (2.3.19 layout marker). |

- Pick all three in the classic **New Connection** form (*SQL dialect*, *SQLite rowid*, *Concurrency
  mode*), or send them to `POST /api/connections` as `localSqlDialect` (`0` Native, `1` Sqlite,
  `2` Postgres, `3` TSql), `localSqliteRowIdMode` (`0` NativeUlid, `1` VirtualInteger) and
  `localConcurrencyMode` (`0` SingleWriter, `1` MultiWriter). Recent connection profiles remember all three.
- The active values appear in the classic Active Session panel, in the Studio connection tooltip and in
  the Capabilities dialog (`connection.sqlDialect`, `connection.sqliteRowIdMode`,
  `connection.concurrencyMode`, features `sql.dialect`, `sql.multi-writer`).
- **MultiWriter:** SharpCoreDB 2.3.19 carries `ConcurrencyMode` through the ADO.NET provider, so every
  provider connection (query, data preview/edit, SQL export/import, MCP) opens a multi-writer directory on
  the MVCC store. SharpCoreDB 2.3.20 runs transactions on the MVCC store for every embedded entry point and
  guards the layouts both ways: a multi-writer directory records its layout (`mvcc.layout`) and refuses a
  single-writer open, while an existing single-writer directory is refused as MultiWriter (the original
  database stays intact; `DatabaseFactory.ConvertToMultiWriter` converts it — not yet wired into the studio).
  Selecting MultiWriter on an existing single-writer directory therefore fails with the engine's refusal:
  create a new directory database or convert it first. A single-file local connection is always refused for
  MultiWriter; the capability contract reports `sql.multi-writer` as available for a local directory
  connection and unavailable for single-file.
- Server connections cannot select a dialect or concurrency mode per gRPC session: the SharpCoreDB server
  configures a database's dialect (`ServerConfiguration.Dialect`) and concurrency mode
  (`ServerConfiguration.ConcurrencyMode`) in its own configuration, so the capability contract reports
  `sql.dialect` and `sql.multi-writer` as engine-available and studio-unavailable for server connections.
- The setting is per connection, not persisted inside the database: reopen a database with the same
  profile when its schema relies on it (for example `Sqlite`'s 64-bit `INTEGER` affinity or
  `VirtualInteger` rowids). Existing columns keep their recorded type.
- **Generated columns** (`GENERATED ALWAYS AS (expr) [STORED|VIRTUAL]`, also the short `AS (expr)`
  form) are supported end to end. SharpCoreDB 2.3.17 reports them through `ColumnInfo`,
  `information_schema.columns` and the gRPC `GetSchema` (expression and storage keyword) and keeps
  the `GENERATED ALWAYS AS` clause in its round-trip `CREATE TABLE` script; on an older engine the
  studio falls back to the recorded `CREATE TABLE` text in `sqlite_master.sql`. The table designer
  can declare generated columns (expression plus `VIRTUAL`/`STORED`), the SQL export writes the
  target dialect's computed-column syntax while leaving generated columns out of its data `SELECT`
  and `INSERT`s, and the data grid marks them read-only — SharpCoreDB 2.3.17 refuses an `INSERT` or
  `UPDATE` that writes a computed column.
- **Identity columns** (`GENERATED ALWAYS AS IDENTITY` / `GENERATED BY DEFAULT AS IDENTITY`, 2.3.17)
  arrive with their generation, `START WITH` and `INCREMENT BY`. A staged insert leaves an identity
  column out when no value is set, and an explicit value for a `GENERATED ALWAYS AS IDENTITY` column
  is written with `OVERRIDING SYSTEM VALUE` (2.3.17 requires it); an update may not change an
  `ALWAYS` identity column. The table designer can declare an identity key (`ALWAYS` or `BY DEFAULT`, with `START WITH` and `INCREMENT BY`), and the SQL export keeps those options per dialect (T-SQL `IDENTITY(seed,step)`, PostgreSQL `GENERATED BY DEFAULT AS IDENTITY (START WITH n INCREMENT BY m)`, MySQL carries the start as a table option).
- **Sequences and schemas:** SharpCoreDB 2.3.17 exposes sequences through
  `IMetadataProvider.GetSequences`, `information_schema.sequences` and the gRPC `GetSchema`
  (`include_sequences`), and schemas through `IMetadataProvider.GetSchemas`,
  `information_schema.schemata`, `TableInfo.Schema`/`LocalName` and the gRPC `GetSchema`
  (`SchemaResponse.schemas`, `TableSchema.schema_name`). The studio lists sequences in the object
  explorer with a sequence inspector (start, increment, last value, `CREATE SEQUENCE`) and through
  MCP (`list_sequences`); it scripts `CREATE SEQUENCE` and `CREATE SCHEMA` in the SQL export (the
  last handed-out value travels as a trailing comment; MySQL gets a note because it has no
  sequences), shows the schema in the inspector and quotes schema-qualified names part by part
  (`"sales"."orders"`). MCP also exposes `list_schemas`. Declared `CONSTRAINT` names on PRIMARY KEY,
  UNIQUE, FOREIGN KEY and CHECK constraints arrive through the same metadata contract and the SQL
  export writes them back as `CONSTRAINT name ...`.
- The rest of the SQL surface (defaults and named constraints through `ALTER TABLE`, `MERGE`,
  savepoints and CTEs before DML) is ordinary SQL in the query editor; Safe Mode still classifies it by
  its top-level statement (`DROP`, `TRUNCATE` and `ALTER` need confirmation).

## Localhost HTTPS certificate (self-signed)

In desktop mode SCDMS terminates TLS itself with a **locally generated self-signed certificate**
(`Services/LocalhostCertificateProvider`): `CN=localhost` with subject alternative names
`localhost`, `127.0.0.1` and `::1`, valid for five years. It is generated on first start and cached in
`%LOCALAPPDATA%\SCDMS\certs\localhost.pfx` (Linux/macOS: `~/.local/share/SCDMS/certs/`), next to the
random PFX password in `localhost.pfx.key`; both files are restricted to the current user. A
certificate that expires within seven days (or a deleted cache) is regenerated automatically — the
new certificate has a new thumbprint.

Because the certificate is self-signed, browsers show a certificate warning
(`NET::ERR_CERT_AUTHORITY_INVALID`) until it is trusted. Three options:

1. **Accept once per browser** — *Advanced → Proceed to localhost (unsafe)*. Fine for local use.
2. **Trust it for the current user** (recommended):
   - Windows: `.\scripts\launch.ps1 -TrustCertificate`, or import the public part:
     `certutil -user -addstore Root "$env:LOCALAPPDATA\SCDMS\certs\localhost.cer"` (or double-click
     the `.cer` → *Install Certificate → Current User → Trusted Root Certification Authorities*).
   - macOS: `./scripts/launch.sh --trust-certificate` (adds the certificate to the login keychain
     with `security add-trusted-cert`).
   - Linux: `./scripts/launch.sh --trust-certificate` (copies the certificate to
     `/usr/local/share/ca-certificates/scdms-localhost.crt` and runs `sudo update-ca-certificates`).
   - Firefox keeps its own store: enable `security.enterprise_roots.enabled` in `about:config` to
     reuse the OS store, or import the `.cer` under *Settings → Certificates → Authorities*.
3. **Skip TLS entirely** — `SCDMS__EnableHttps=false` serves plain HTTP on `SCDMS__HttpPort` (8080);
   intended for containers behind a TLS-terminating reverse proxy, not for desktop use.

When the certificate is regenerated, repeat the trust step: the old trust entry no longer matches.

## Container deployment (Docker) & environment variables

SCDMS can run as a container. In container mode SCDMS serves **plain HTTP** (default port `8080`) and a reverse proxy terminates TLS, and SCDMS connects to a SharpCoreDB server **over gRPC** (its server connection mode uses `SharpCoreDB.Client`/gRPC exclusively; the HTTPS management API of the server is not used for data traffic).

All settings are configured through environment variables using the `SCDMS__` prefix (the `SCDMS` configuration section). Examples: `SCDMS__EnableHttps=false`, `SCDMS__DefaultServerHost=scdb.example.com`.

| Environment variable | Default | Description |
|---|---|---|
| `SCDMS__EnableHttps` | `true` | Desktop mode: serve HTTPS with the generated self-signed localhost certificate. Set `false` in containers; a reverse proxy terminates TLS. |
| `SCDMS__HttpsPort` | `5443` | Port used when `EnableHttps=true`. |
| `SCDMS__HttpPort` | `8080` | Port used when `EnableHttps=false` (container/HTTP mode). |
| `SCDMS__BindAddress` | `localhost` | Interface to bind. Use `0.0.0.0` in containers. |
| `SCDMS__UseForwardedHeaders` | `false` | Honor `X-Forwarded-Proto`/`X-Forwarded-For`. Enable only behind a trusted reverse proxy. |
| `SCDMS__DataDirectory` | *(OS default)* | Overrides the SCDMS data root (settings, saved queries/history, built-in databases, certificates). Mount a volume here in containers. |
| `SCDMS__DefaultServerHost` | *(empty)* | SharpCoreDB gRPC server host to prefill/auto-connect to. When set, SCDMS skips creating the local `scdb` scratch database. |
| `SCDMS__DefaultServerPort` | `5001` | gRPC port. Use `443` when the gRPC endpoint is fronted by a TLS-terminating reverse proxy. |
| `SCDMS__DefaultServerDatabase` | `master` | Database name for the default server connection. |
| `SCDMS__DefaultServerUsername` | `anonymous` | Username for the default server connection. The published server image ships `admin`, `writer` and `reader`; the client's own default (`anonymous`) is not a server account, so set a real username. |
| `SCDMS__DefaultServerPassword` | *(empty)* | Password for the default server connection. Required: the server rejects an empty password with `InvalidCredentials`. |
| `SCDMS__DefaultServerUseSsl` | `true` | TLS for the gRPC channel. Keep `true`; disable only on trusted plaintext networks. |
| `SCDMS__DefaultServerPreferHttp3` | `false` | Prefer HTTP/3 (QUIC). Off by default because the container samples publish only TCP ports; enable it only when UDP/QUIC is reachable end-to-end. |
| `SCDMS__DefaultServerAutoConnect` | `false` | Auto-connect to the default server when the UI opens. |
| `SCDMS__Mcp__ReadOnly` | `true` | Built-in MCP server: refuse write tools (see [mcp.md](mcp.md)). |
| `SCDMS__Mcp__EnableHttp` | `false` | Expose the Streamable HTTP MCP endpoint at `/mcp` alongside the studio. |

### Reverse proxy & gRPC TLS

The SharpCoreDB server exposes gRPC over **TLS only** (`Server__Security__TlsEnabled`). Recommended deployment: put a reverse proxy (Caddy/nginx) in front that holds a **publicly trusted** certificate (Let's Encrypt) for the gRPC hostname and the SCDMS hostname:

- Browser → `https://scdms.example.com` → SCDMS (`http://scdms:8080`)
- SCDMS → `https://scdb.example.com:443` (gRPC) → SharpCoreDB server gRPC (`:5001`)

SCDMS validates the public certificate, so no custom CA or certificate-skip logic is needed. A complete, runnable sample (SCDMS + SharpCoreDB server + Caddy) is in [`samples/docker/`](../samples/docker/).

### Persistence

Mount a volume at the `SCDMS__DataDirectory` location (`/app/data` in the official image) to persist settings, saved queries/history and built-in databases across container restarts.

### .NET Aspire integration

A `SCDMS.Aspire.Hosting` NuGet package plus a runnable [AppHost example](../examples/Aspire/SCDMS.AppHost/) run SharpCoreDB server + SCDMS as one .NET Aspire application (all SCDMS ⇄ SharpCoreDB traffic over gRPC). Design, status and the TLS-in-development notes: [docs/aspire.md](aspire.md).

## Security posture

SCDMS is configured secure-by-default:

- HTTPS-only endpoint binding
- Session cookie with HttpOnly, Secure, and SameSite=Lax
- SafeWebCore strict A+ headers enabled
- CSP nonce support in layout
- No password persistence in recent connection profiles

## Connection modes

### Local mode

Use this when the viewer runs directly against local SharpCoreDB storage:

- `LocalDatabasePath`
- `LocalStorageMode` (Directory or SingleFile)
- `LocalReadOnly`
- `Password`

### Server mode

Use this when connecting to SharpCoreDB server:

- `ServerHost`
- `ServerPort`
- `ServerDatabase`
- `ServerUsername`
- `ServerUseSsl`
- `ServerPreferHttp3`
- `Password`

Server mode against `ghcr.io/mpcoredeveloper/sharpcoredb-server:2.3.22` is complete (the contract is verified with `tools/ServerProbe`, 22 checks, against the 2.3.17 image and unchanged through 2.3.22): connecting, running
queries, binding parameters, result metadata (names and types, also for zero-row results), schema
metadata via the server's `GetSchema`, the bounded table preview, staged editing and transactions all
work. The server rejects an empty password (`InvalidCredentials`); the image ships the development
accounts `admin`, `writer` and `reader`.

- **Metadata** comes from `GetSchema`: columns with real types, defaults, `UNIQUE`/`AUTO` flags,
  computed and `GENERATED AS IDENTITY` columns (expression, storage, generation, start, increment —
  2.3.17, #874), primary/unique/foreign-key constraints with their declared names and referential
  actions, CHECK expressions, indexes, views, the documented row locator, sequences
  (`include_sequences`, 2.3.17) and an opt-in round-trip `CREATE TABLE`
  (`include_create_table_script`) — no `sqlite_master` scraping (the recorded statement is only the
  fallback for a computed column on a server older than 2.3.17). Since SharpCoreDB 2.3.9 the engine
  persists CHECK expressions, views, procedures and declared indexes, so this metadata survives a
  reopen on both storage layouts.
- **Transactions** are real since SharpCoreDB 2.3.3: `Begin`, `Commit` and `Rollback` open and settle a
  storage transaction, and statements executed through the SCDMS session are enlisted.
- **Staged editing** therefore works on server connections too: a changeset commits or rolls back as
  one unit, with the server's `rowsAffected` driving the concurrency check.

[`tools/ServerProbe`](../tools/ServerProbe/Program.cs) asserts all of this against a running image
(22 checks, including a rollback that must leave no row, a gracefully closed client that must release its
transaction immediately, an abandoned session whose transaction must be released before the next one may
begin, stored procedures through `GetSchema(includeProcedures)`/`information_schema.routines`, computed,
identity and sequence metadata through `GetSchema(includeSequences)` (#874), and the
backup surface: list, a full backup, the client-side differential rule and a restore that brings a dropped
table back).

Upstream work this depends on — closed by SharpCoreDB 2.3.3 (#553–#560), 2.3.5 (#563), 2.3.6 (#566),
2.3.7 (#570 views, #574 constraints and round-trip DDL), 2.3.9 (persisted catalog), 2.3.11 (#564,
#658, #659, #660) and 2.3.17 (#874 metadata contract), all carried by the 2.3.22 packages and image (the contract itself landed in 2.3.17; 2.3.18–2.3.22 add multi-writer/MVCC, durability, SQLite/WHERE/DDL parity, SQL/JSON and security fixes without changing it):

| Issue | What it fixed for server mode | Status |
|---|---|---|
| [#560](https://github.com/MPCoreDeveloper/SharpCoreDB/issues/560) | `Begin/Commit/Rollback` were stubs; statements autocommitted | ✅ 2.3.3 |
| [#559](https://github.com/MPCoreDeveloper/SharpCoreDB/issues/559) | `GetSchema` existed server-side but not on the client | ✅ 2.3.3 |
| [#558](https://github.com/MPCoreDeveloper/SharpCoreDB/issues/558) | `sqlite_master` ignored the projection/`ORDER BY`, had no column names and no index rows | ✅ 2.3.3 |
| [#557](https://github.com/MPCoreDeveloper/SharpCoreDB/issues/557) | `rowsAffected` wrong for multi-row `INSERT`/`UPDATE` | ✅ 2.3.3 |
| [#556](https://github.com/MPCoreDeveloper/SharpCoreDB/issues/556) | `ExecuteQuery` buffered everything, ignored `TimeoutMs`/cancellation, typed every column as `String` | ✅ 2.3.3 |
| [#554](https://github.com/MPCoreDeveloper/SharpCoreDB/issues/554) | A zero-row result carried no column metadata | ✅ 2.3.3 |
| [#555](https://github.com/MPCoreDeveloper/SharpCoreDB/issues/555) | Declared RPCs answered `UNIMPLEMENTED` without a reason; `GetServerInfo`/`GetMetrics` were missing | ✅ 2.3.3 |
| [#553](https://github.com/MPCoreDeveloper/SharpCoreDB/issues/553) | No client-shaped release gate | ✅ 2.3.3 (`tools/SharpCoreDB.ServerProbe`) |
| [#563](https://github.com/MPCoreDeveloper/SharpCoreDB/issues/563) | A client that vanished without disconnecting kept the storage transaction open, blocking every later `BeginTransaction` | ✅ 2.3.5 (rolled back on every session-removal path; the 30-minute sweep now runs) |
| [#566](https://github.com/MPCoreDeveloper/SharpCoreDB/issues/566) | A gracefully closed client never sent `Disconnect`, so its transaction stayed open until the 30-minute sweep | ✅ 2.3.6 (the client ends its session on `CloseAsync`/`DisposeAsync`) |
| [#564](https://github.com/MPCoreDeveloper/SharpCoreDB/issues/564) | Two sessions could not hold independent transactions (one storage transaction per database) | ✅ 2.3.11 (per-session logical transaction; the write transaction is owned for the duration of a commit) |
| [#658](https://github.com/MPCoreDeveloper/SharpCoreDB/issues/658) | Stored procedures were persisted but invisible to every metadata consumer | ✅ 2.3.11 (`IMetadataProvider.GetProcedures`, `information_schema.routines`, `GetSchema` procedures) |
| [#659](https://github.com/MPCoreDeveloper/SharpCoreDB/issues/659) | `SharpCoreDB.Client` wrapped none of the server's backup RPCs, so every consumer rebuilt the transport | ✅ 2.3.11 (`ListBackupsAsync`/`StartBackupAsync`/`RestoreBackupAsync`) |
| [#660](https://github.com/MPCoreDeveloper/SharpCoreDB/issues/660) | No public embedded backup API — "close the app and copy the folder" | ✅ 2.3.11 (`DatabaseFactory.CreateBackup`, `BackupMode.LogicalCopy`/`Snapshot`) |

`tools/ServerProbe` pins both transaction guarantees against the running image: a gracefully closed
client releases its transaction immediately (2.3.6) and a removed session releases an open one (2.3.5).
The 30-minute expiry sweep itself is pinned upstream in `SessionAbandonmentTests`, because waiting out a
session timeout does not belong in a release gate.

Since 2.3.11 each server session can hold its own logical transaction, and commits are serialized. SCDMS
still keeps **one transaction per connection**: a query tab is bound to a single connection, so a second
transaction on the same tab would be ambiguous. Use a second connection when you need one.

## Stored procedures

SharpCoreDB 2.3.11 publishes procedures from the engine's own registry, so they are part of the catalog
instead of a script you have to re-read:

- **Object explorer** lists them beside tables and views (badge `procedure`); the inspector shows the
  declared parameters (`IN`/`OUT`/`INOUT`) and the rebuilt `CREATE PROCEDURE` script.
- `GET /api/catalog/procedure?name=…` returns that payload; `GET /api/catalog/objects` tags every entry
  with `kind` = `table`, `view` or `procedure`.
- `scdms://schema` includes procedures, and the `list_procedures` MCP tool returns name, parameters,
  body and script.
- The batch splitter keeps `BEGIN … END` together, so a procedure body with its own semicolons executes
  as one statement (`CREATE PROCEDURE name @p TYPE [MODE] BEGIN … END`).

The data grid deliberately never offers a procedure: it has no columns, key or row locator.

## Backups

`admin.backup` is available on both routes since SharpCoreDB 2.3.11: a local database is copied through
the engine (`DatabaseFactory.CreateBackup`) and a server database through the typed client wrapper. The
two behave differently on purpose — a local backup is a new database you connect to, a server backup is
restored in place after the server validates it. See [backups.md](backups.md) for the modes, the
endpoints, the MCP tools and the destructive-restore rules.

## SQL editor and parameters

The SQL editor supports multiple statements in one execution.

Use the **Parameters (JSON object)** field for named parameters:

```json
{
  "@id": 10,
  "@name": "Alice"
}
```

## Database users and the master password

SharpCoreDB 2.3.9 made the user store manageable on both storage layouts and added a master-password
rotation, so SCDMS exposes them as engine operations next to SQL (they are not statements, so Safe Mode
does not gate them — the connection's own read-only flag does):

| Endpoint | What it does |
|---|---|
| `GET /api/database/accounts` | Lists the database users (names only) plus whether this connection may rotate the master password. |
| `DELETE /api/database/users/{name}` | Deletes one user; `404` when it does not exist. |
| `POST /api/database/users/{name}/password` | Changes one user's password given the current one; the engine rotates that user's salt, so a captured salt+hash pair cannot be reused. |
| `POST /api/database/password` | Rotates the database **master** password. |

Three rules are deliberate:

- **Local connections only.** The gRPC contract exposes no user-management RPC, so server mode answers
  `409` with that reason (the capability contract reports `admin.users`/`admin.password` as engine
  unavailable for a server session) instead of pretending.
- **A read-only connection changes nothing.** `GET` still reports the reason so the studio can explain it.
- **A successful rotation drops the session.** SCDMS stored the *old* password, so the endpoint
  disconnects after the engine reports success; reconnect with the new password. A wrong current password
  leaves the database exactly as it was.
- **The cost differs per layout:** a `.scdb` file only re-wraps its data key (O(1), nothing rewritten),
  while a directory database is rewritten through the engine's logical copy into a sibling directory and
  swapped in — that copy carries rows, CHECK constraints, indexes, views, procedures and the user store.

The `list_database_users` MCP tool exposes the same read-only view to agents; no credential is ever
returned. In the Studio, **Accounts** in the header opens the same surface: it lists the users, removes
one, changes a user's password, and rotates the master password (with the reconnect note spelled out
before you press the button).


Supported JSON-to-parameter conversions include:

- `null`
- `bool`
- numeric values (`int`, `long`, `decimal`, `double`)
- `string`
- arrays

## Transactions

Transaction controls are available in the SQL panel:

- **Begin** starts a transaction for the current session
- **Commit** commits active transaction
- **Rollback** rolls back active transaction

When a transaction is active, query execution reuses the same transaction-scoped connection.

## Saved queries and history scopes

Saved queries and history are scoped by connection target:

- Global items (no target key) are always visible
- Target-specific items are visible only when connected to that target

Scope examples:

- local: `local:c:\data\mydb`
- server: `server:localhost:5001/master`

## Workspace import/export

The viewer can export/import query workspace state as JSON:

- Saved queries
- Query history

Use the **Workspace Import/Export** panel:

1. Export to JSON
2. Copy payload for backup
3. Paste payload and import when restoring

## Persistence paths

The viewer stores local user data under:

`%LOCALAPPDATA%\SCDMS\`

Files:

- `settings.json` (recent connections)
- `query-workspace.json` (saved queries and history)

In container deployments the root is overridden with `SCDMS__DataDirectory` (see the environment-variable table above).

## Build and run

From repository root:

```powershell
dotnet build src/SCDMS/SCDMS.csproj
dotnet run --project src/SCDMS/SCDMS.csproj
```

## Converting between storage layouts

A local database can be converted between the directory (multi-file) and single-file (`.scdb`) layout:

| Endpoint | Body | Behaviour |
|---|---|---|
| `POST /api/database/convert` | `{ "targetPath": "…", "targetPassword": "…" }` | Logical copy into the new path; a `.scdb` suffix selects the single-file layout |

- The copy goes through the engine (`ScdbMigrator`), **not** a block copy: the schema is replayed as DDL
  (tables with their CHECK constraints and column extras, then indexes, views and procedures) and the rows
  are copied with SQL, so every constraint, default and codec behaves as in a freshly created database.
  `tablesCopied` and `rowsCopied` report what it did.
- **The source is never modified**, and SCDMS keeps the session on it: connect to `targetPath` with
  `targetPassword` to use the copy (which is why a target password is required — a conversion must not hand
  back less protection than the source had).
- An existing target is refused (`409`) — a conversion never overwrites a database — and so is a server
  connection (a server database is converted on the server) or a read-only local connection.
- The capability contract reports this as `admin.convert-storage`, with the reason when it is unavailable.


- Keep TLS enabled for server mode in production.
- Use strong database/server passwords.
- Prefer scoped saved queries per target to avoid accidental cross-environment execution.
- Clear history periodically if it may contain sensitive statement previews.


