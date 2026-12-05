# CSV and JSON exports

Studio can export any successful row-returning statement from a retained execution. Export is
server-side and does not read rows back from the browser DOM or hold the full result in client
memory.

## Flow

1. The browser opens `GET /api/exports/{executionId}/{statementIndex}?format=csv|json`.
2. The execution coordinator verifies the session owns the job and that the requested statement
   succeeded and returns rows.
3. The active connection must still match the execution target key. Switching connections returns
   `409`; switch back before exporting.
4. An active transaction blocks export because the exporter uses a fresh connection and would not see
   uncommitted data.
5. The statement is re-executed with its original bound parameters and streamed into a temporary
   spool file.
6. Only after the spool is complete does the response start. A query or spool failure therefore cannot
   leave a half-written download.
7. The spool file is deleted after the response copy, including when the browser aborts.

Export shows **current data**, not a replay of the exact rows that were visible earlier. This is
deliberate: it allows results larger than the display limit without retaining every row in memory.
Abandoned `export-*` spool files older than one hour are purged on the next export request.

## Formats

- **CSV**: UTF-8 with BOM, RFC 4180 quoting, CRLF row endings, invariant culture, empty string for
  `NULL`, Base64 for binary values and ISO-8601 for date/time values.
- **JSON**: an array of objects keyed by result column name. Native JSON numbers/booleans/null are
  preserved; dates and GUIDs are ISO strings, binary values are Base64 and non-finite floating-point
  values are strings.

## Limits and retention

| Setting | Default | Meaning |
|---|---:|---|
| `SCDMS:MaxExportRows` | 1,000,000 | Maximum rows in one spool file |
| `SCDMS:MaxExportBytes` | 268,435,456 | Maximum spool file size (256 MB) |
| `SCDMS:ExportSpoolDirectory` | `<DataDirectory>/export-spool` | Temporary spool location |

Exceeding a limit returns `413 Payload Too Large` and deletes the partial spool file. Executions are
retained for 15 minutes / 50 jobs, after which their export links return `404`; re-run the statement
to export again.

## Security

- Export is scoped to the ASP.NET session that owns the execution.
- No connection string or password is included in the URL or response.
- The response uses `Cache-Control: no-store`; spool filenames are random and files are removed after
  transfer.
- Only successfully executed row-returning statements can be exported; DML/DDL cannot be replayed
  through this route.
