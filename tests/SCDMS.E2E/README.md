# SCDMS browser E2E

Browser tests use **xUnit.net v3** with **Microsoft.Playwright** on .NET 11.

The fixture starts the built SCDMS application itself on a free loopback **HTTPS** port with a unique
temporary data directory and accepts its local self-signed certificate in Playwright. It waits for
`/health`, runs the browser flow and removes the process, browser context and test data afterwards.

## Run locally

```bash
dotnet build SCDMS.slnx
pwsh tests/SCDMS.E2E/bin/Debug/net11.0/playwright.ps1 install chromium
dotnet test tests/SCDMS.E2E/SCDMS.E2E.csproj
```

Use the `Release` output directory and `--configuration Release` when testing a Release build.
Select another browser by setting `SCDMS_E2E_BROWSER=firefox` or `SCDMS_E2E_BROWSER=webkit` after
installing that Playwright browser.

## Current coverage

`BrowserSmokeTests` verifies:

- the SCDMS shell loads;
- the default local database connection becomes active;
- `SELECT 1 AS answer` returns a typed result grid;
- the capability endpoint returns the active connection contract;
- the capability dialog renders feature states from the endpoint;
- the asynchronous execution API enforces antiforgery, returns typed multi-statement results and streams SSE events;
- the new `/studio` shell runs a query and renders its typed grid;
- local transaction controls begin and roll back a transaction; the API reports the active state;
- multiple query tabs preserve their SQL and can be closed;
- a second connection can be created through the API, listed with capabilities, selected in the
  Studio picker, queried and closed without losing the original connection;
- Safe Mode blocks an unbounded DELETE, shows the confirmation dialog, executes after confirmation and
  can be toggled per connection;
- server-side history reloads full SQL without bound parameter values;
- saved queries can be created, listed and deleted;
- a 150-row result only mounts a viewport window and scrolls to the final row;
- CSV and JSON exports download the full 150-row result through the server-side spooler;
- the command palette opens with Ctrl+K / Ctrl+Shift+P, filters token-wise and switches Studio panes;
- the object tree refreshes after DDL, and Open Anything opens the table inspector with column metadata;
- a stored procedure is created in one batch (its `BEGIN … END` body survives the splitter), appears in
  the tree as `kind=procedure`, is never offered by the Data activity, and its inspector shows the
  parameters and the `CREATE PROCEDURE` script; the Backups dialog then takes a local backup and the
  endpoint reports the file on disk;
- the Data activity shows a bounded preview with row identity, sorts by a column, stages an inline cell
  update, saves it through the changeset API and returns to the query workspace without a page reload;
- no browser console or page errors occur.

CI runs Chromium, Firefox and WebKit on Ubuntu. The same test project covers all three browsers.
