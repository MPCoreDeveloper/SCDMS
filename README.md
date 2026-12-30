# SCDMS — Sharp Core Database Management System

**SCDMS** is the official database studio for [SharpCoreDB](https://github.com/MPCoreDeveloper/SharpCoreDB) — like SSMS, but for SharpCoreDB. A local-first, cross-platform web UI that runs on your machine and opens in your browser.

- 🔎 Table explorer & metadata browser (columns — including computed and `GENERATED AS IDENTITY` — primary/unique keys, declared constraint names, `_rowid`, indexes, triggers, views, stored procedures and sequences with a sequence inspector; schemas via `GetSchemas`, schema-qualified names and declared constraint names)
- 📊 Bounded data activity with sorting, typed filters, offset paging, staged cell/row/insert editing and atomic saves
- 🧱 Table designer: typed columns (including generated and identity columns with ALWAYS/BY DEFAULT, START WITH and INCREMENT BY), primary key, UNIQUE/CHECK/foreign keys and indexes with a live SQL preview
- 📄 SQL file export/import: whole-database `.sql` scripts (sequences, tables, indexes, views, procedures and data) in ANSI, T-SQL, PostgreSQL or MySQL dialect, and statement-by-statement script import with a failure report
- ⚡ SQL editor with multi-statement execution, named parameters, saved queries & history
- 🔀 Local databases (directory or single-file `.scdb`) **and** remote SharpCoreDB servers (gRPC)
- 🧭 Per-connection SQL dialect profile (Native, SQLite, PostgreSQL, T-SQL), SQLite rowid mode and writer concurrency mode (SingleWriter / MultiWriter, directory layout only; SharpCoreDB 2.3.16 / 2.3.20)
- 💾 Backups: local snapshots/logical copies through the engine and server backups over the typed client
- 🛡️ Secure-by-default: HTTPS, SafeWebCore strict A+ headers, no password persistence
- 🪟🐧🍎 Windows, Linux & macOS — no .NET installation required

## Install (one command)

**Windows** (PowerShell):
```powershell
irm https://raw.githubusercontent.com/MPCoreDeveloper/SCDMS/main/install/install.ps1 | iex
```

**Linux / macOS** (bash):
```bash
curl -fsSL https://raw.githubusercontent.com/MPCoreDeveloper/SCDMS/main/install/install.sh | bash
```

Both scripts are idempotent, verify SHA256 checksums, install per-user (no admin/root), and double as the updater: **re-running them updates SCDMS to the latest release.**

After install, start SCDMS from your Start Menu / app launcher, or:

```bash
scdms-open   # starts the server and opens https://localhost:5443
scdms        # starts the server only
```

The asynchronous Studio shell is the default UI: `https://localhost:5443/` (and `/studio`) open it.
The classic Razor UI remains available at `/classic` while feature parity is completed. Studio
keeps multiple local/server connections open and lets you switch them from the header; credentials remain server-side and each
connection carries its own capability contract. Successful resultsets can be exported as full CSV or
JSON through a server-side spooler. Safe Mode is on by default and requires explicit confirmation for
DROP/TRUNCATE/ALTER and unbounded UPDATE/DELETE. See [docs/multi-connection.md](docs/multi-connection.md),
[docs/exports.md](docs/exports.md) and [docs/safe-mode.md](docs/safe-mode.md). Studio commands and
shortcuts are listed in [docs/studio-shortcuts.md](docs/studio-shortcuts.md). Object inspection and
Open Anything are described in [docs/object-explorer.md](docs/object-explorer.md). The staged Data activity and its
engine limits are documented in [docs/data-preview.md](docs/data-preview.md).

## Model Context Protocol (MCP) server

SCDMS includes a built-in MCP server so AI coding agents (Claude Code, Cursor, JetBrains AI, …) can
inspect schemas, validate SQL and query databases through SCDMS instead of opening the database file
again. It exposes **17 tools** (including workspace `save_query`/`run_saved_query`/`delete_saved_query`,
`export_result`, `list_database_users`, `list_procedures`, `list_sequences`, `list_schemas` and the backup trio
`list_backups`/`create_backup`/`restore_backup`), **9 resources** (6 static + 3 templates: live schema,
table indexes, database accounts, backups, saved queries by id, history), **6 prompts** (diagnostics,
explanation, safety review, scaffolding) and **live resource
updates** over stdio (classic `resources/subscribe` and 2026-07-28 `subscriptions/listen`). Launch it with
`scdms --mcp` (stdio) for IDE/CLI agents, or expose the optional HTTP endpoint with
`SCDMS__Mcp__EnableHttp=true` (`/mcp`). It is **read-only by default** — only an explicit
`restore_backup`/`execute_write_query` needs read-write mode — and needs **no SharpCoreDB engine
changes**. See [docs/mcp.md](docs/mcp.md) and [samples/mcp/mcp.json](samples/mcp/mcp.json).

> **First launch:** SCDMS serves HTTPS with a locally generated, self-signed `localhost` certificate (there is no .NET SDK to piggyback on). Accept the one-time browser warning, or trust the certificate via your OS certificate store. See [docs/usage.md](docs/usage.md).

## Update

- **In-app:** SCDMS checks GitHub Releases at most once per 24h and shows a banner when a newer version exists.
- **CLI:** `scdms --update` (or `scdms --check-update`).
- **Manual:** re-run the install one-liner above.

## Uninstall

```powershell
# Windows
irm https://raw.githubusercontent.com/MPCoreDeveloper/SCDMS/main/install/install.ps1 | iex -ArgumentList '-Uninstall'
```
```bash
# Linux / macOS
curl -fsSL https://raw.githubusercontent.com/MPCoreDeveloper/SCDMS/main/install/install.sh | bash -s -- --uninstall
```

Your databases and settings (in `%LOCALAPPDATA%\SCDMS` / `~/.local/share/SCDMS`) are never touched by (un)installs.

## Migrating from SharpCoreDB.WebViewer

On first start, SCDMS automatically migrates your existing `%LOCALAPPDATA%\SharpCoreDB.WebViewer` data (settings, saved queries, history and databases) to the SCDMS folder. Nothing is deleted.

## Build from source

Requires the .NET 11 SDK:

```bash
git clone https://github.com/MPCoreDeveloper/SCDMS.git
cd SCDMS
dotnet build SCDMS.slnx
dotnet test tests/SCDMS.Tests/SCDMS.Tests.csproj
dotnet run --project src/SCDMS/SCDMS.csproj
```

Dev launchers: `scripts/launch.ps1` (Windows), `scripts/launch.sh` (Linux/macOS). Smoke test: `scripts/smoke-test.ps1`. Performance baseline: `scripts/performance-baseline.ps1`.

Mutation testing uses Stryker.NET against the xUnit.net v3 suite:

```bash
dotnet tool restore
cd tests/SCDMS.Tests
dotnet stryker --config-file stryker-config.json
```

Browser E2E tests use Playwright with xUnit.net v3; see [tests/SCDMS.E2E](tests/SCDMS.E2E/README.md) for browser installation and commands.

## Release process (maintainers)

1. Tag: `git tag v1.0.0 && git push origin v1.0.0`
2. The [release workflow](.github/workflows/release.yml) publishes self-contained single-file binaries for `win-x64`, `linux-x64`, `linux-arm64`, `osx-x64`, `osx-arm64` plus `SHA256SUMS.txt` to GitHub Releases.
3. The [Docker workflow](.github/workflows/docker-publish.yml) builds the container image (`ghcr.io/mpcoredeveloper/scdms`) for `linux/amd64` + `linux/arm64`.
4. The [NuGet workflow](.github/workflows/publish-nuget.yml) packs `SCDMS.Aspire.Hosting` and publishes it to NuGet.org via **trusted publishing**: the job requests a GitHub OIDC token, [`NuGet/login`](https://github.com/NuGet/login) exchanges it for a short-lived (1 hour, single-use) nuget.org API key, and that key pushes the package + symbols. Nothing secret is stored — not an `NUGET_API_KEY`, not even the account name: that comes from the optional `NUGET_USER` repository variable and defaults to `MPCoreDeveloper`, exactly like SharpCoreDB's `publish.yml`. The nuget.org policy is bound to the file name `publish-nuget.yml`, owner `MPCoreDeveloper` and repository `SCDMS`. Manual runs (`workflow_dispatch`) accept a `version` and a `dry_run` flag that validates the OIDC exchange without pushing. See [docs/nuget-publishing.md](docs/nuget-publishing.md) for troubleshooting.

## Database passwords

SCDMS generates a strong password for every database it creates and keeps it in an OS-protected credential
vault (`vault.json` next to the data), so there is no well-known default anymore. The generated password is
shown once in the studio; the connection form can remember passwords you type, and the vault can forget them
again. See [docs/security.md](docs/security.md) and [ADR-0006](docs/adr/0006-credential-vault.md).

## Docker & gRPC deployments

SCDMS is container-ready and talks to SharpCoreDB **exclusively over gRPC** in server mode.

> **Server-mode status:** pinned to `ghcr.io/mpcoredeveloper/sharpcoredb-server:2.3.22`; the gRPC metadata contract is verified with [`tools/ServerProbe`](tools/ServerProbe/Program.cs) (22 checks) against the 2.3.17 image and unchanged in 2.3.18–2.3.22. Server mode is
> feature-complete for a database studio: `Connect` issues the JWT the client sends as `Bearer`, queries,
> parameter binding, result metadata (names *and* types, also for zero-row results), `sqlite_master`,
> `rowsAffected`, `GetSchema` (including views, foreign keys, stored procedures, computed and identity
> columns, sequences (`include_sequences`) and an opt-in round-trip `CREATE TABLE`), **real server transactions** and **typed backups** work — `Begin/Commit/Rollback` enlist
> the statements, so staged editing runs in one server transaction, and
> `ListBackupsAsync`/`StartBackupAsync`/`RestoreBackupAsync` reuse the connection's own channel and token.
> SharpCoreDB 2.3.5 rolls a session's storage transaction back on every removal path and runs the 30-minute
> expiry sweep, so a client that vanishes without disconnecting can no longer block transactions for the life
> of the process ([#563](https://github.com/MPCoreDeveloper/SharpCoreDB/issues/563) is fixed); 2.3.6
> additionally ends the session on `CloseAsync`/`DisposeAsync`, so a closed connection releases the
> transaction immediately ([#566](https://github.com/MPCoreDeveloper/SharpCoreDB/issues/566)); 2.3.7 reports
> views, constraints and the DDL script (#570/#574) and 2.3.9 persists that catalog — CHECK constraints, views,
> procedures and declared indexes survive a reopen on both storage layouts. 2.3.11 closes the last three gaps
> SCDMS had parked on upstream: stored procedures reach metadata consumers
> ([#658](https://github.com/MPCoreDeveloper/SharpCoreDB/issues/658)), the server's backup RPCs get a typed
> client wrapper ([#659](https://github.com/MPCoreDeveloper/SharpCoreDB/issues/659)), the embedded engine gains
> a public backup API ([#660](https://github.com/MPCoreDeveloper/SharpCoreDB/issues/660)) and two sessions can
> each hold their own logical transaction with a serialized commit
> ([#564](https://github.com/MPCoreDeveloper/SharpCoreDB/issues/564)) — SCDMS still keeps one transaction per
> connection because a document is bound to a single connection. The engine assembly reports its real version
> again. 2.3.17 completes the schema and metadata contract (issue #874): computed and identity columns report
> their expression, storage, generation and boundaries; sequences come through `GetSchema(includeSequences)`
> and `information_schema.sequences`, schemas through `TableInfo.Schema`/`GetSchemas()`, declared constraint
> names through `ConstraintDescriptor.Name`, and the round-trip `CREATE TABLE` script keeps the computed and
> identity clauses. It also removes the embedded WebAdmin portal from the server — SCDMS is the studio. 2.3.18 adds the opt-in multi-writer engine (ConcurrencyMode.MultiWriter, requirement R-CW / issue #917) and a PostgreSQL-wire feature pass (advisory locks, LISTEN/NOTIFY, row-level security policies, SKIP LOCKED inside CTEs); 2.3.19 carries `ConcurrencyMode` through the ADO.NET provider (pool keys keyed by the mode, a single-file path refused), records the multi-writer layout (`mvcc.layout`) so a single-writer open of a multi-writer directory is refused, and fixes the single-file flush race (#921); 2.3.20 runs transactions on the MVCC store for every embedded entry point (ADO.NET `BeginTransaction`, SQL `BEGIN`, the engine API, EF Core; #927, #929), refuses a single-writer directory opened as MultiWriter and adds `DatabaseFactory.ConvertToMultiWriter` (#926), makes uncommitted transactions crash-atomic (#928). 2.3.21 makes a process kill during a transaction crash-atomic on both layouts (#930) and adds covering-index INCLUDE DDL (#931); 2.3.22 normalizes SQL comments and trailing semicolons, runs DDL inside transactions, converges unique-key/WHERE/SELECT paths across both layouts (#1092–#1105), adds SQL/JSON and EF Core 11 parity, and closes PostgreSQL-wire security findings (GHSA-7fhm-ff59-2gx2, GHSA-xxm7-gph5-rvqp). The metadata contract SCDMS uses is unchanged. SCDMS exposes the writer concurrency mode per local connection (directory layout only): the studio passes it to the engine and the provider connection string on every open, and `sql.multi-writer` is studio-available for a local directory connection. An existing single-writer directory cannot be opened as MultiWriter (the engine refuses it); convert it with `DatabaseFactory.ConvertToMultiWriter` (not yet wired into the studio). The
> image ships the development accounts `admin`/`writer`/`reader`; supply the password through
> `SCDMS__DefaultServerUsername` / `SCDMS__DefaultServerPassword`. Verify any deployment with
> [`tools/ServerProbe`](tools/ServerProbe/Program.cs).

**Container defaults:** plain HTTP on `:8080`, bind `0.0.0.0`, data in `/app/data` — TLS is terminated by a reverse proxy that holds a publicly trusted certificate (e.g. Caddy + Let's Encrypt). The SCDMS gRPC client connects to the server through that proxy and validates the public certificate.

```bash
docker build -t ghcr.io/mpcoredeveloper/scdms:local .

# container-mode smoke run (no TLS, bind all interfaces):
docker run --rm -p 8080:8080 \
  -e SCDMS__EnableHttps=false \
  -e SCDMS__BindAddress=0.0.0.0 \
  -e SCDMS__DataDirectory=/app/data \
  -e SCDMS__DefaultServerHost=scdb.example.com \
  -e SCDMS__DefaultServerPort=443 \
  -e SCDMS__DefaultServerAutoConnect=true \
  ghcr.io/mpcoredeveloper/scdms:local
```

A full example (SCDMS + SharpCoreDB server + Caddy reverse proxy with Let's Encrypt) lives in [`samples/docker/`](samples/docker/). Drop-in proxy alternatives with the same topology are [`samples/yarp/`](samples/yarp/) (all-.NET) and [`samples/haproxy/`](samples/haproxy/) (industry-standard HAProxy). Configuration reference for container deployments (env variables, HTTP mode, default gRPC server, data volumes) is in [docs/usage.md](docs/usage.md).

## .NET Aspire

SCDMS ships a `SCDMS.Aspire.Hosting` NuGet package (plus a runnable [AppHost example](examples/Aspire/SCDMS.AppHost/)) that runs SharpCoreDB server + SCDMS as one Aspire application — like pgweb/pgAdmin next to PostgreSQL:

```csharp
var db = builder.AddSharpCoreDB("db").WithServerContainer(); // SharpCoreDB server container
builder.AddSCDMS("admin", db);                               // SCDMS container auto-wired over gRPC
```

Requires the published images `ghcr.io/mpcoredeveloper/sharpcoredb-server` (published) and `ghcr.io/mpcoredeveloper/scdms` (built on `v*` tags; until then `docker build -t ghcr.io/mpcoredeveloper/scdms:latest .`). See [docs/aspire.md](docs/aspire.md) for the design, status and the TLS notes. A step-by-step run & test guide for **both** options (Compose and Aspire) is in [docs/container-and-aspire-guide.md](docs/container-and-aspire-guide.md).

## Documentation

- [Run & test guide — Docker Compose + .NET Aspire](docs/container-and-aspire-guide.md)
- [Table designer](docs/table-designer.md)
- [SQL file export and import](docs/sql-export-import.md)
- [Asynchronous execution API](docs/execution-api.md)
- [Backups and restore](docs/backups.md)
- [Model Context Protocol (MCP) server](docs/mcp.md)
- [Performance baseline](docs/performance-baseline.md)
- [Architecture decision records](docs/adr/README.md)

- [Usage & configuration](docs/usage.md)
- [.NET Aspire integration (design & status)](docs/aspire.md)
- [Standalone/migration plan](https://github.com/MPCoreDeveloper/SharpCoreDB/blob/master/docs/viewer/scdms-standalone-plan.md) (in the SharpCoreDB repo)
- [SharpCoreDB documentation](https://github.com/MPCoreDeveloper/SharpCoreDB)

## License

MIT — see [LICENSE](LICENSE). SCDMS is free and open-source software; infrastructure costs are €0 (GitHub-hosted).
