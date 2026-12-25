# Model Context Protocol (MCP) server

SCDMS ships a built-in [Model Context Protocol](https://modelcontextprotocol.io/) server so AI
coding agents (Claude Code, Cursor, JetBrains AI, …) can inspect schemas, validate SQL and query the
database **through SCDMS** — reusing its existing local `.scdb` and gRPC connections instead of
opening the database a second time and fighting over file locks. It is built on the official C#
SDK (`ModelContextProtocol` 2.4.1) and needs **no SharpCoreDB engine changes**.

The server exposes **tools** (actions), **resources** (read-only context such as the live schema, saved
queries and recent history) and **prompts** (reusable templates for query diagnostics and code
scaffolding).

## Transports

| Transport | How | When |
|---|---|---|
| **stdio** | `scdms --mcp` | Desktop IDEs/CLI agents launch SCDMS as an MCP server. Primary mode. |
| **Streamable HTTP** | `POST /mcp` on the running studio | Set `SCDMS__Mcp__EnableHttp=true`. Opt-in. |

In stdio mode SCDMS runs only the MCP server (no web host); stdout carries the JSON-RPC stream and
**all logs go to stderr** so third-party output can never corrupt the protocol.

## Which database it exposes

The MCP server opens **one** connection, resolved from configuration (section `SCDMS`):

- **Server mode** when `SCDMS__DefaultServerHost` is set — uses `DefaultServerPort`,
  `DefaultServerDatabase`, `DefaultServerUsername`, `DefaultServerPassword`, `DefaultServerUseSsl`.
- **Local mode** otherwise — the default directory database
  (`SCDMS__DefaultDatabasePath`, or `SCDMS__DefaultDatabaseName` under the data root). On first launch
  the default `scdb` database is created automatically (same as the web studio).

CLI overrides for the stdio server:

| Flag | Effect |
|---|---|
| `--mcp` | Run the stdio MCP server. |
| `--mcp-database <path>` | Use this local database directory (disables server mode). |
| `--mcp-server <host>` | Use a SharpCoreDB gRPC server (disables local mode). |
| `--mcp-readonly` | Force read-only (default). |
| `--mcp-readwrite` | Allow `execute_write_query` (still Safe-Mode-gated). |

## Safety

- **Read-only by default** (`SCDMS__Mcp__ReadOnly=true`). `execute_write_query` is refused unless the
  server is started read-write, and destructive statements (DROP/TRUNCATE/ALTER, or UPDATE/DELETE
  without WHERE) additionally require `confirmDestructive=true`.
- **No secrets** reach the model: connection descriptors and results are credential-free.
- **Safe Mode and engine limits apply**: statement timeouts (`SCDMS__QueryTimeoutSeconds`) and
  `SCDMS__ResultRowLimit` bound every result.
- Results are **capability-honest**: only what the active connection actually supports is reported.

## Tools

| Tool | Description |
|---|---|
| `list_connections` | Open connections with credential-free targets. |
| `get_active_database` | Active target, mode, storage and read-only/safe-mode flags. |
| `list_tables` | Tables, views **and stored procedures** (optional name filter); each item is tagged `kind=table`/`kind=view`/`kind=procedure`. |
| `list_procedures` | Stored procedures with their declared parameters (`IN`/`OUT`/`INOUT`), body and `CREATE PROCEDURE` script (optional name filter). |
| `list_sequences` | Sequences with their schema, start value, increment and last handed-out value (SharpCoreDB 2.3.17, optional name filter). |
| `list_schemas` | Schemas of the active database: public, the engine's own schemas and every schema a table or sequence name implies (SharpCoreDB 2.3.17). |
| `list_database_users` | Database user names of the active local connection (names only, no credential) and whether the master password can be rotated. |
| `list_backups` | The active connection's backups plus `canCreate`/`canRestore`; a non-administrator server account reports the permission reason. |
| `create_backup` | Local: `targetPath`/`targetPassword`/`mode` (logicalCopy or snapshot). Server: `kind` plus `baseId`. Never modifies the live database. |
| `restore_backup` | Restores a **server** backup in place; needs `confirmDestructive` and read-write mode. The server validates the result and rolls it back when validation fails. |
| `describe_schema` | Columns (including computed and `GENERATED AS IDENTITY` columns, SharpCoreDB 2.3.17), keys, constraints (foreign keys with their target and referential actions, CHECK with its expression, declared names), indexes (with `indexDefinitions`: columns, engine kind, uniqueness) and DDL for one table or view. |
| `validate_sql` | Parses SQL and reports destructive/read-only classification without executing. |
| `execute_readonly_query` | Runs SELECT/VALUES/EXPLAIN/PRAGMA and returns typed rows. |
| `execute_write_query` | Runs INSERT/UPDATE/DELETE/DDL — read-only mode or Safe Mode confirm required. |
| `save_query` | Saves SQL to the workspace (visible in `scdms://queries/saved`); does not execute it. |
| `delete_saved_query` | Deletes a saved query by id from the workspace. |
| `run_saved_query` | Executes a saved query by id (read-only mode blocks writes; destructive statements need `confirmDestructive`). |
| `export_result` | Executes one read-only statement and spools CSV/JSON to a file (bounded by the export row/size limits); returns the path. |

## Resources

Read-only, browsable context an agent can pull instead of calling tools. Every resource is
credential-free JSON resolved from the live connection on each read (never cached, never secret).

| Resource | URI | Contents |
|---|---|---|
| Active connection | `scdms://connection` | Active target, mode, storage mode, read-only and Safe-Mode flags. |
| Database schema | `scdms://schema` | Every schema, table, view, stored procedure and sequence with its columns, constraints and key metadata (a procedure carries parameters, body and script; a sequence carries start, increment and last value). |
| Database accounts | `scdms://database/accounts` | Database user names (no credential) and whether the master password can be rotated on the active local connection. |
| Database backups | `scdms://database/backups` | The active connection's backups plus whether it may create or restore one. |
| Table schema | `scdms://table/{name}` *(template)* | Columns, keys, constraints, indexes, triggers, view definition and DDL for one object. |
| Saved queries | `scdms://queries/saved` | Saved queries visible for the active target (name + SQL, without bound values). |
| Query history | `scdms://history` | The 25 most recent executions (SQL, success, target, timestamp). |
| Saved query | `scdms://queries/saved/{id}` *(template)* | One saved query by id: name, SQL, target and timestamps. |
| Table indexes | `scdms://schema/{table}/indexes` *(template)* | Declared indexes with their columns, engine kind and uniqueness, constraints, triggers, view definition, DDL and the approximate flag for one object. |

The six static resources appear in `resources/list`; the templates `scdms://table/{name}`,
`scdms://schema/{table}/indexes` and `scdms://queries/saved/{id}` appear in `resources/templates/list` and
are instantiated per table or saved-query id (e.g. `scdms://table/welcome`,
`scdms://schema/welcome/indexes`, `scdms://queries/saved/6f1c0b7e-…`). A missing table or id returns a JSON
`{ "error": … }` payload rather than failing the request.

### What the engine guarantees (2.3.9+, packages on 2.3.20)

The MCP surface reads the same catalogue the Studio shows, so these engine guarantees are what an agent
can rely on:

- A CHECK constraint, a view, a stored procedure and a declared index survive a reopen on both storage
  layouts, so `scdms://schema`, `scdms://table/{name}` and `describe_schema` describe the same object on
  the next session — the shape an agent caches is not silently stale.
- `materialized` / `isMaterialized` reports what the DDL declared, **not** cached rows: the engine re-runs
  a view's definition for every query and has no `REFRESH`.
- The user store travels with the database (`users.json` for a directory, a `sys:users` block inside a
  `.scdb`), so `scdms://database/accounts` works on both layouts. The gRPC contract has no
  user-management RPC, so a server connection returns `{ "error": … }` instead of pretending.
- **Indexes are described, not just named.** SharpCoreDB persists the declared definition (columns, kind,
  uniqueness) and reports it through `information_schema.indexes` locally and `GetSchema` over gRPC, so
  `describe_schema` and the inspector show `ix_orders_customer (customer BTREE)` instead of a bare name —
  and an index an agent proposes can be checked against the ones that already exist.
- `execute_write_query` invalidates the subscribed schema resources, and since the catalogue is persisted
  the follow-up read reflects the change immediately.

### Live updates (subscriptions)

In **stdio** mode the server advertises `resources.subscribe` and honours `resources/subscribe` /
`resources/unsubscribe`. After a tool call that changes state it pushes
`notifications/resources/updated` for the URIs you subscribed to:

| Event | Notified resources |
|---|---|
| `execute_write_query` succeeds | `scdms://schema`, every subscribed `scdms://table/{name}` and `scdms://schema/{table}/indexes` |
| Any executed statement finishes (success or failure) | `scdms://history` |
| `save_query` / `delete_saved_query` | `scdms://queries/saved` |

A subscriber of one specific `scdms://queries/saved/{id}` is also notified whenever the saved-query list
changes, so it can re-read or detect that the query was updated/deleted.

Clients on the **2026-07-28** revision (SEP-2575) use `subscriptions/listen` instead of
`resources/subscribe`. The server acknowledges the granted URIs and streams the same
`notifications/resources/updated` notifications over that request, each tagged with
`_meta["io.modelcontextprotocol/subscriptionId"]`:

```jsonc
{"jsonrpc":"2.0","id":10,"method":"subscriptions/listen","params":{
  "notifications":{"resourceSubscriptions":["scdms://queries/saved"]},
  "_meta":{
    "io.modelcontextprotocol/protocolVersion":"2026-07-28",
    "io.modelcontextprotocol/clientInfo":{"name":"my-agent","version":"1.0"},
    "io.modelcontextprotocol/clientCapabilities":{}
  }}}
// → {"method":"notifications/subscriptions/acknowledged","params":{
//      "notifications":{"resourceSubscriptions":["scdms://queries/saved"]},
//      "_meta":{"io.modelcontextprotocol/subscriptionId":10}}}
```

Notifications are only sent for URIs the client actually subscribed to, so a client never receives
unsolicited updates. The stateless HTTP endpoint (`/mcp`) cannot push and therefore does **not** advertise
subscription support.

## Prompts

Reusable prompt templates that steer the model to use the SCDMS tools correctly.

| Prompt | Arguments | Purpose |
|---|---|---|
| `diagnose_slow_query` | `sql` *(optional)* | Read the schema, run `EXPLAIN`, then propose an optimised query and index. Defaults to the most recent `scdms://history` entry. |
| `generate_entity` | `table` *(required)* | Map a live table schema to a compileable C# `record`, including SharpCoreDB→CLR type and nullability mapping. |
| `explain_query` | `sql` *(optional)* | Explain in plain language what a statement does, its result shape and side effects. |
| `review_query_safety` | `sql` *(optional)* | Classify a statement as read-only/destructive via `validate_sql` and propose a safer rewrite. |
| `explore_database` | *(none)* | Guided tour: list tables, then summarise the first 10 from their schema resources. |
| `draft_migration` | `table` *(required)* | Draft a reviewable ALTER/migration script from the current DDL. |

## Using it from an agent

Once connected (see below) most agents surface tools, resources and prompts automatically — you just
ask in natural language ("describe the `welcome` table and give me a C# record"). You can also drive the
server directly over JSON-RPC on stdin/stdout:

```jsonc
// 1. Discover what the server offers
{"jsonrpc":"2.0","id":1,"method":"tools/list"}
{"jsonrpc":"2.0","id":2,"method":"resources/list"}
{"jsonrpc":"2.0","id":3,"method":"resources/templates/list"}
{"jsonrpc":"2.0","id":4,"method":"prompts/list"}

// 2. Pull read-only context
{"jsonrpc":"2.0","id":5,"method":"resources/read","params":{"uri":"scdms://schema"}}
{"jsonrpc":"2.0","id":6,"method":"resources/read","params":{"uri":"scdms://table/welcome"}}

// 3. Validate, then run a read-only query
{"jsonrpc":"2.0","id":7,"method":"tools/call","params":{"name":"validate_sql","arguments":{"sql":"DELETE FROM welcome"}}}
{"jsonrpc":"2.0","id":8,"method":"tools/call","params":{"name":"execute_readonly_query","arguments":{"sql":"SELECT * FROM welcome LIMIT 5"}}}

// 4. Expand a prompt template
{"jsonrpc":"2.0","id":9,"method":"prompts/get","params":{"name":"generate_entity","arguments":{"table":"welcome"}}}

// 5. Subscribe to live updates (stdio only)
{"jsonrpc":"2.0","id":10,"method":"resources/subscribe","params":{"uri":"scdms://history"}}
// … later, after a tool call, the server pushes:
// {"jsonrpc":"2.0","method":"notifications/resources/updated","params":{"uri":"scdms://history"}}
{"jsonrpc":"2.0","id":11,"method":"resources/unsubscribe","params":{"uri":"scdms://history"}}

// 6. Read and run a saved query
{"jsonrpc":"2.0","id":12,"method":"resources/read","params":{"uri":"scdms://queries/saved/6f1c0b7e-…"}}
{"jsonrpc":"2.0","id":13,"method":"tools/call","params":{"name":"run_saved_query","arguments":{"id":"6f1c0b7e-…"}}}

// 7. Inspect indexes and export a result set to CSV/JSON
{"jsonrpc":"2.0","id":14,"method":"resources/read","params":{"uri":"scdms://schema/welcome/indexes"}}
{"jsonrpc":"2.0","id":15,"method":"tools/call","params":{"name":"export_result","arguments":{"sql":"SELECT * FROM welcome","format":"csv"}}}
```

Typical agent workflows:

- **Explore** — read `scdms://schema`, then `scdms://table/{name}` for detail before writing SQL.
- **Validate before running** — `validate_sql` classifies a statement as destructive/read-only without
  executing it; only then call `execute_readonly_query` (SELECT/VALUES/EXPLAIN/PRAGMA).
- **Tune a query** — expand `diagnose_slow_query` (optionally seeded from `scdms://history`) and follow
  its steps using `execute_readonly_query` (`EXPLAIN …`).
- **Generate code** — expand `generate_entity` with a table name to get a ready C# `record`.
- **Reuse work** — list `scdms://queries/saved` to pull an existing query by name before rewriting it.

Writes go through `execute_write_query`, which is refused in read-only mode and requires
`confirmDestructive=true` for destructive statements — resources and prompts never mutate data.

The same surface is available over HTTP at `POST /mcp` when `SCDMS__Mcp__EnableHttp=true`.

## Client configuration

Add SCDMS to your agent's `mcp.json` (see [`samples/mcp/mcp.json`](../samples/mcp/mcp.json)):

```json
{
  "mcpServers": {
    "scdms": {
      "command": "scdms",
      "args": ["--mcp", "--mcp-database", "C:/data/mydb"]
    }
  }
}
```

Use environment variables for a server connection instead of a path, e.g.
`"env": { "SCDMS__DefaultServerHost": "scdb.example.com", "SCDMS__DefaultServerPort": "443",
"SCDMS__DefaultServerDatabase": "master", "SCDMS__DefaultServerUsername": "reader",
"SCDMS__DefaultServerPassword": "…" }`.

For the HTTP transport, point an HTTP MCP client at `https://<scdms-host>/mcp` after starting the
studio with `SCDMS__Mcp__EnableHttp=true`.

## Limitations / roadmap

- **Live updates are stdio-only.** Resource subscriptions need a stateful session; the stateless HTTP
  endpoint (`/mcp`) does not advertise `resources.subscribe`.
- The HTTP `/mcp` endpoint uses its **own** MCP connection (seeded from config), not the browser
  session's ad-hoc connection. For shared single-handle access prefer stdio or server mode.
- Richer `describe_schema` and `list_tables` no longer wait on upstream work: SharpCoreDB 2.3.11
  exposes views (issue [#570](https://github.com/MPCoreDeveloper/SharpCoreDB/issues/570)) and
  foreign-key/CHECK constraints plus a round-trip `CREATE TABLE` script (issue
  [#574](https://github.com/MPCoreDeveloper/SharpCoreDB/issues/574)) over both the embedded provider
  and gRPC `GetSchema`, and persists them in the catalog. `describe_schema` also reports
  `isMaterialized` for a view — a declared flag only: the engine re-runs the definition per query, so no
  result is cached and there is no `REFRESH`.
- **The two former engine limits are gone since 2.3.9.** CHECK expressions, views and stored
  procedures were session-scoped and are now persisted on both storage layouts (single-file mode
  enforces `CHECK` for the first time), so a reopened local database reports the same constraints and
  views a fresh session sees; a declared index persists too, so the `sqlite_master` index list no
  longer changes between handles. SCDMS still reports `ddlIsApproximate` and `kind` honestly when an
  older engine returns nothing.
- **Procedures and backups are part of the surface since SharpCoreDB 2.3.11.** Procedures reach every
  metadata consumer (issue [#658](https://github.com/MPCoreDeveloper/SharpCoreDB/issues/658)), so
  `list_procedures`, `scdms://schema` and the Studio inspector describe them instead of guessing; the
  backup trio uses the embedded API ([#660](https://github.com/MPCoreDeveloper/SharpCoreDB/issues/660))
  and the typed server wrapper ([#659](https://github.com/MPCoreDeveloper/SharpCoreDB/issues/659)).
  `restore_backup` is the one deliberately destructive tool: it needs read-write mode plus
  `confirmDestructive`, and a local backup is never "restored" — the backup *is* a database, so the
  answer points at its path.
- **A profile/README claim still waits on you, not on upstream:** `SCDMS__Mcp__EnableHttp` exposes the
  HTTP transport without authentication, so bind it behind a proxy or keep it off. Nothing in this
  surface exposes a credential, but the endpoint itself is a network listener.

