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

Server mode against `ghcr.io/mpcoredeveloper/sharpcoredb-server:2.3.2`: connecting, running queries,
binding parameters, reading schema metadata (columns, types, primary keys) and the bounded table
preview all work. The server rejects an empty password (`InvalidCredentials`); the image ships the
development accounts `admin`, `writer` and `reader`. Two capabilities stay unavailable on purpose:

- **Transactions** — the server's `Begin/Commit/Rollback` endpoints accept the calls without enlisting
  statements, so every statement runs in autocommit and a rollback would not undo writes.
- **Staged editing** — it applies a changeset in one atomic transaction, which the server cannot offer
  yet.

Both are reported in the capability contract with the reason, and
[`tools/ServerProbe`](../tools/ServerProbe/Program.cs) prints the observed behaviour per image.

The upstream work these two depend on is tracked in the SharpCoreDB repository:

| Issue | What it fixes for server mode |
|---|---|
| [#560](https://github.com/MPCoreDeveloper/SharpCoreDB/issues/560) | `Begin/Commit/Rollback` are stubs — statements never enlist in the transaction, so a rollback keeps the writes. Blocks server transactions and staged editing. |
| [#559](https://github.com/MPCoreDeveloper/SharpCoreDB/issues/559) | `GetSchema` works server-side but is not exposed by `SharpCoreDB.Client`; SCDMS has to scrape `sqlite_master`/`PRAGMA` instead. |
| [#558](https://github.com/MPCoreDeveloper/SharpCoreDB/issues/558) | `sqlite_master` over gRPC ignores the projection/`ORDER BY`, sends no column names, fabricates `sql` and never lists indexes. |
| [#557](https://github.com/MPCoreDeveloper/SharpCoreDB/issues/557) | `rowsAffected` is wrong for multi-row `INSERT` (1) and multi-row `UPDATE` (0). |
| [#556](https://github.com/MPCoreDeveloper/SharpCoreDB/issues/556) | `ExecuteQuery` buffers the whole result, ignores `TimeoutMs`/cancellation and reports every column as `String`. |
| [#554](https://github.com/MPCoreDeveloper/SharpCoreDB/issues/554) | A zero-row result carries no column metadata at all. |
| [#555](https://github.com/MPCoreDeveloper/SharpCoreDB/issues/555) | RPCs declared in the proto (batch, prepared statements, DDL, metrics, server info) answer `UNIMPLEMENTED` without a reason. |
| [#553](https://github.com/MPCoreDeveloper/SharpCoreDB/issues/553) | Release gate: validate each published image from a client's perspective before tagging. |

When one of these lands, re-run `tools/ServerProbe` against the new image and update the capability
reasons (`CapabilityContractBuilder`) plus this table.

## SQL editor and parameters

The SQL editor supports multiple statements in one execution.

Use the **Parameters (JSON object)** field for named parameters:

```json
{
  "@id": 10,
  "@name": "Alice"
}
```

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

## Operational notes

- Keep TLS enabled for server mode in production.
- Use strong database/server passwords.
- Prefer scoped saved queries per target to avoid accidental cross-environment execution.
- Clear history periodically if it may contain sensitive statement previews.


