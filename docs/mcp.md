# Model Context Protocol (MCP) server

SCDMS ships a built-in [Model Context Protocol](https://modelcontextprotocol.io/) server so AI
coding agents (Claude Code, Cursor, JetBrains AI, …) can inspect schemas, validate SQL and query the
database **through SCDMS** — reusing its existing local `.scdb` and gRPC connections instead of
opening the database a second time and fighting over file locks. It is built on the official C#
SDK (`ModelContextProtocol` 2.4.1) and needs **no SharpCoreDB engine changes**.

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
| `list_tables` | Tables (optional name filter). |
| `describe_schema` | Columns, keys, indexes and approximate DDL for one table. |
| `validate_sql` | Parses SQL and reports destructive/read-only classification without executing. |
| `execute_readonly_query` | Runs SELECT/VALUES/EXPLAIN/PRAGMA and returns typed rows. |
| `execute_write_query` | Runs INSERT/UPDATE/DELETE/DDL — read-only mode or Safe Mode confirm required. |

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

- **Resources & prompts** (saved queries, schema snapshots, diagnostic templates) are the next slice;
  this release focuses on the core tools.
- The HTTP `/mcp` endpoint uses its **own** MCP connection (seeded from config), not the browser
  session's ad-hoc connection. For shared single-handle access prefer stdio or server mode.
- Richer `describe_schema` (foreign keys / checks) and `list_tables` (views) improve automatically
  once the upstream SharpCoreDB metadata issues land ([#574](https://github.com/MPCoreDeveloper/SharpCoreDB/issues/574),
  [#570](https://github.com/MPCoreDeveloper/SharpCoreDB/issues/570)); the current tools already work
  without them.
