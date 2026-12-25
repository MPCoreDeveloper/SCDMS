using System.Text;
using System.Text.Json;
using Microsoft.Playwright;

namespace SCDMS.E2E;

public sealed class BrowserSmokeTests : IAsyncLifetime
{
    private readonly List<string> _browserErrors = [];
    private ScdmsTestServer? _server;
    private IPlaywright? _playwright;
    private IBrowser? _browser;
    private IBrowserContext? _context;
    private IPage? _page;

    public async ValueTask InitializeAsync()
    {
        _server = await ScdmsTestServer.StartAsync();
        _playwright = await Playwright.CreateAsync();
        string browserName = (Environment.GetEnvironmentVariable("SCDMS_E2E_BROWSER") ?? "chromium")
            .Trim()
            .ToLowerInvariant();
        IBrowserType browserType = browserName switch
        {
            "chromium" => _playwright.Chromium,
            "firefox" => _playwright.Firefox,
            "webkit" => _playwright.Webkit,
            _ => throw new InvalidOperationException(
                $"Unsupported SCDMS_E2E_BROWSER '{browserName}'. Use chromium, firefox or webkit.")
        };
        _browser = await browserType.LaunchAsync(new BrowserTypeLaunchOptions
        {
            Headless = true
        });
        _context = await _browser.NewContextAsync(new BrowserNewContextOptions
        {
            IgnoreHTTPSErrors = true,
            AcceptDownloads = true
        });
        _page = await _context.NewPageAsync();
        _page.SetDefaultTimeout(30_000);
        _page.PageError += (_, error) => _browserErrors.Add($"pageerror: {error}");
        _page.Console += (_, message) =>
        {
            if (string.Equals(message.Type, "error", StringComparison.Ordinal))
            {
                _browserErrors.Add($"console: {message.Text}");
            }
        };
    }

    [Fact]
    public async Task Root_LandsOnTheStudioShell()
    {
        IPage page = _page ?? throw new InvalidOperationException("Playwright page was not initialized."); // NOSONAR(S1192): test-only fixture
        ScdmsTestServer server = _server ?? throw new InvalidOperationException("SCDMS test server was not initialized."); // NOSONAR(S1192): test-only fixture

        await page.GotoAsync(server.BaseUrl, new PageGotoOptions
        {
            WaitUntil = WaitUntilState.DOMContentLoaded
        });

        // "/" redirects to the Studio shell. Without a session the shell bounces through the classic
        // bootstrap page (/classic), which auto-connects the seeded database, and back to /studio.
        await page.WaitForFunctionAsync("() => window.location.pathname.toLowerCase() === '/studio'");
        await page.WaitForFunctionAsync("() => document.querySelector('.studio-workspace')?.hidden === false");

        // A classic page opened before the move still posts its forms to "/" (?handler=...); the server
        // forwards those requests to /classic with the method preserved (307), so an open tab keeps working.
        IAPIResponse legacyPost = await page.APIRequest.PostAsync(
            $"{server.BaseUrl}/?handler=Disconnect",
            new APIRequestContextOptions { MaxRedirects = 0 });
        Assert.Equal(307, legacyPost.Status);
        Assert.True(legacyPost.Headers.TryGetValue("location", out string? legacyLocation));
        Assert.Contains("/classic?handler=Disconnect", legacyLocation, StringComparison.Ordinal);

        Assert.Empty(_browserErrors);
    }

    [Fact]
    public async Task ClassicUi_ConnectsExecutesQueryAndOpensCommandPalette()
    {
        IPage page = _page ?? throw new InvalidOperationException("Playwright page was not initialized."); // NOSONAR(S1192): test-only fixture
        ScdmsTestServer server = _server ?? throw new InvalidOperationException("SCDMS test server was not initialized."); // NOSONAR(S1192): test-only fixture

        await page.GotoAsync($"{server.BaseUrl}/classic", new PageGotoOptions
        {
            WaitUntil = WaitUntilState.DOMContentLoaded
        });

        Assert.Contains("SCDMS", await page.TitleAsync(), StringComparison.Ordinal);
        await page.Locator(".scdb-toolbar__connection--connected").WaitForAsync(new LocatorWaitForOptions
        {
            State = WaitForSelectorState.Visible
        });

        ILocator editor = page.Locator("#scdb-sql-editor"); // NOSONAR(S1192): test-only fixture
        IAPIResponse capabilityResponse = await page.APIRequest.GetAsync(
            $"{server.BaseUrl}/api/session/capabilities");
        Assert.True(capabilityResponse.Ok);
        string capabilityJson = await capabilityResponse.TextAsync();
        Assert.Contains("\"connected\":true", capabilityJson, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("SharpCoreDB", capabilityJson, StringComparison.Ordinal);
        Assert.Contains("schema.metadata", capabilityJson, StringComparison.Ordinal);
        Assert.Contains("\"sql.multi-writer\"", capabilityJson, StringComparison.Ordinal);
        Assert.Contains("\"concurrencyMode\":\"SingleWriter\"", capabilityJson, StringComparison.OrdinalIgnoreCase);

        string? antiforgeryToken = await page
            .Locator("meta[name='scdb-request-verification-token']")
            .GetAttributeAsync("content");
        Assert.False(string.IsNullOrWhiteSpace(antiforgeryToken));

        IAPIResponse unauthorizedExecution = await page.APIRequest.PostAsync(
            $"{server.BaseUrl}/api/executions",
            new APIRequestContextOptions
            {
                DataObject = new { sql = "SELECT 1 AS answer", parametersJson = string.Empty }
            });
        Assert.Equal(400, unauthorizedExecution.Status);

        IAPIResponse executionResponse = await page.APIRequest.PostAsync(
            $"{server.BaseUrl}/api/executions",
            new APIRequestContextOptions
            {
                DataObject = new
                {
                    sql = "SELECT 21 AS half, 2 + 19 AS answer; SELECT 'ok' AS status;",
                    parametersJson = string.Empty
                },
                Headers = new Dictionary<string, string>
                {
                    ["RequestVerificationToken"] = antiforgeryToken
                }
            });
        Assert.Equal(202, executionResponse.Status);

        JsonElement execution = (await executionResponse.JsonAsync())!.Value;
        Guid executionId = execution.GetProperty("id").GetGuid();
        JsonElement completedExecution = await WaitForExecutionAsync(page, server.BaseUrl, executionId);

        Assert.Equal("Succeeded", completedExecution.GetProperty("status").GetString()); // NOSONAR(S1192): test-only fixture
        JsonElement statements = completedExecution.GetProperty("statements");
        Assert.Equal(2, statements.GetArrayLength());
        Assert.Equal(21, statements[0].GetProperty("rows")[0][0].GetInt32());
        Assert.Equal("ok", statements[1].GetProperty("rows")[0][0].GetString());

        string eventStream = await page.EvaluateAsync<string>(
            """
            async url => {
                const response = await fetch(url, { credentials: 'same-origin' });
                return await response.text();
            }
            """,
            $"{server.BaseUrl}/api/executions/{executionId}/events");
        Assert.Contains("event: snapshot", eventStream, StringComparison.Ordinal);
        Assert.Contains("Succeeded", eventStream, StringComparison.Ordinal);

        await editor.FillAsync("SELECT 1 AS answer;");
        await page.Locator("#btn-execute-inner").ClickAsync();

        ILocator resultGrid = page.Locator("#pane-results table.scdb-grid");
        try
        {
            await resultGrid.WaitForAsync(new LocatorWaitForOptions
            {
                State = WaitForSelectorState.Visible
            });
        }
        catch (TimeoutException exception)
        {
            string screenshotPath = Path.Combine(
                Path.GetTempPath(),
                $"scdms-e2e-{Environment.GetEnvironmentVariable("SCDMS_E2E_BROWSER") ?? "chromium"}-{Guid.NewGuid():N}.png");
            await page.ScreenshotAsync(new PageScreenshotOptions
            {
                Path = screenshotPath,
                FullPage = true
            });
            string pageText = await page.Locator("body").InnerTextAsync();
            throw new InvalidOperationException(
                $"Result grid did not become visible. Url: {page.Url}. Browser errors: {string.Join(" | ", _browserErrors)}. Screenshot: {screenshotPath}. Page text: {pageText}",
                exception);
        }

        IReadOnlyList<string> headers = await resultGrid.Locator("thead th").AllInnerTextsAsync();
        Assert.Contains("answer", headers);
        string value = (await resultGrid.Locator("tbody tr").First.Locator("td").Nth(1).InnerTextAsync()).Trim();
        Assert.Equal("1", value);

        await page.Locator("#scdb-capabilities-toggle").ClickAsync();
        ILocator capabilityDialog = page.Locator("#scdb-capabilities-dialog");
        await capabilityDialog.WaitForAsync(new LocatorWaitForOptions
        {
            State = WaitForSelectorState.Visible
        });
        ILocator firstCapability = page.Locator("#scdb-capabilities-list .scdb-capability").First;
        await firstCapability.WaitForAsync(new LocatorWaitForOptions
        {
            State = WaitForSelectorState.Visible
        });
        Assert.Contains("sql.query", await firstCapability.InnerTextAsync(), StringComparison.Ordinal);
        await page.Locator("#scdb-capabilities-done").ClickAsync();
        await capabilityDialog.WaitForAsync(new LocatorWaitForOptions
        {
            State = WaitForSelectorState.Hidden
        });

        await page.Locator("#scdb-open-command-palette").ClickAsync();
        ILocator commandPalette = page.Locator("#scdb-command-palette");
        await commandPalette.WaitForAsync(new LocatorWaitForOptions
        {
            State = WaitForSelectorState.Visible
        });
        await page.Keyboard.PressAsync("Escape");
        await commandPalette.WaitForAsync(new LocatorWaitForOptions
        {
            State = WaitForSelectorState.Hidden
        });

        // SharpCoreDB 2.3.16 dialect selection lives on the New Connection form, which the classic page
        // shows once the session is disconnected.
        await page.Locator("form[action*='handler=Disconnect'] button").First.ClickAsync();
        ILocator dialectSelect = page.Locator("select[name='Connection.LocalSqlDialect']");
        await dialectSelect.WaitForAsync(new LocatorWaitForOptions
        {
            State = WaitForSelectorState.Visible
        });
        Assert.Equal(
            4,
            await dialectSelect.Locator("option").CountAsync());
        Assert.Equal(1, await dialectSelect.Locator("option[value='TSql']").CountAsync());
        Assert.Equal(
            2,
            await page.Locator("select[name='Connection.LocalSqliteRowIdMode'] option").CountAsync());
        Assert.Equal(
            1,
            await page.Locator("select[name='Connection.LocalSqliteRowIdMode'] option[value='VirtualInteger']").CountAsync());
        ILocator concurrencySelect = page.Locator("select[name='Connection.LocalConcurrencyMode']");
        Assert.Equal(2, await concurrencySelect.Locator("option").CountAsync());
        Assert.Equal(1, await concurrencySelect.Locator("option[value='MultiWriter']").CountAsync());

        Assert.Empty(_browserErrors);
    }

    [Fact]
    public async Task StudioShell_RunsAsyncQueryAndRendersTypedResults()
    {
        IPage page = _page ?? throw new InvalidOperationException("Playwright page was not initialized.");
        ScdmsTestServer server = _server ?? throw new InvalidOperationException("SCDMS test server was not initialized.");

        await page.GotoAsync($"{server.BaseUrl}/studio", new PageGotoOptions
        {
            WaitUntil = WaitUntilState.DOMContentLoaded
        });

        Assert.Contains("SCDMS Studio", await page.TitleAsync(), StringComparison.Ordinal);
        await page.Locator(".studio-header__brand").WaitForAsync(new LocatorWaitForOptions
        {
            State = WaitForSelectorState.Visible
        });
        await page.Locator("#studio-object-filter").WaitForAsync(new LocatorWaitForOptions
        {
            State = WaitForSelectorState.Visible
        });

        await page.Locator("#studio-tx-begin").WaitForAsync(new LocatorWaitForOptions
        {
            State = WaitForSelectorState.Visible
        });
        await page.WaitForFunctionAsync(
            "() => document.getElementById('studio-tx-state')?.textContent?.includes('No transaction') === true");
        Assert.True(await page.Locator("#studio-tx-begin").IsEnabledAsync());
        await page.Locator("#studio-tx-begin").ClickAsync();
        await page.WaitForFunctionAsync(
            "() => document.getElementById('studio-tx-state')?.textContent?.includes('TXN ·') === true");
        IAPIResponse transactionResponse = await page.APIRequest.GetAsync(
            $"{server.BaseUrl}/api/transactions");
        Assert.True(transactionResponse.Ok);
        using (JsonDocument transactionDocument = JsonDocument.Parse(await transactionResponse.TextAsync()))
        {
            Assert.True(transactionDocument.RootElement.GetProperty("active").GetBoolean());
        }

        await page.Locator("#studio-tx-rollback").ClickAsync();
        try
        {
            await page.WaitForFunctionAsync(
                "() => document.getElementById('studio-tx-state')?.textContent?.includes('No transaction') === true");
        }
        catch (TimeoutException exception)
        {
            string stateText = await page.Locator("#studio-tx-state").InnerTextAsync();
            string statusText = await page.Locator("#studio-execution-status").InnerTextAsync();
            string transactionJson = await page.EvaluateAsync<string>(
                "async () => JSON.stringify(await (await fetch('/api/transactions')).json())");
            throw new InvalidOperationException(
                $"Transaction did not return to idle. State: {stateText}; status: {statusText}; api: {transactionJson}",
                exception);
        }

        await page.Keyboard.PressAsync("Control+K");
        await page.WaitForFunctionAsync(
            "() => document.getElementById('studio-command-palette')?.open === true");
        await page.Locator("#studio-command-input").FillAsync("show history"); // NOSONAR(S1192): test-only fixture
        await page.Locator("#studio-command-input").PressAsync("Enter"); // NOSONAR(S1192): test-only fixture
        await page.WaitForFunctionAsync(
            "() => document.getElementById('studio-sidebar-title')?.textContent === 'History'");
        await page.Keyboard.PressAsync("Control+Shift+P");
        await page.WaitForFunctionAsync(
            "() => document.getElementById('studio-command-palette')?.open === true");
        await page.Locator("#studio-command-input").FillAsync("show objects");
        await page.Locator("#studio-command-input").PressAsync("Enter");
        await page.WaitForFunctionAsync(
            "() => document.getElementById('studio-sidebar-title')?.textContent === 'Objects'");

        await page.Locator("#scdb-sql-editor").FillAsync("SELECT 7 AS seven, 'studio' AS mode;");
        await page.Locator("#studio-run").ClickAsync(); // NOSONAR(S1192): test-only fixture

        ILocator resultGrid = page.Locator("#studio-results table.studio-grid");
        await resultGrid.WaitForAsync(new LocatorWaitForOptions
        {
            State = WaitForSelectorState.Visible
        });

        IReadOnlyList<string> headers = await resultGrid.Locator("thead th").AllInnerTextsAsync();
        Assert.Contains("seven", headers);
        Assert.Contains("mode", headers);
        Assert.Equal("7", (await resultGrid.Locator("tbody td").Nth(1).InnerTextAsync()).Trim());
        Assert.Equal("studio", (await resultGrid.Locator("tbody td").Nth(2).InnerTextAsync()).Trim());
        Assert.Contains("Succeeded", await page.Locator("#studio-execution-status").InnerTextAsync(), StringComparison.Ordinal);

        await page.Locator("[data-studio-pane-target='history']").ClickAsync();
        await page.WaitForFunctionAsync(
            "() => document.getElementById('studio-history-list')?.textContent?.includes('SELECT 7') === true");
        string historyJson = await page.EvaluateAsync<string>(@"async () => {
            const response = await fetch('/api/workspace', { credentials: 'same-origin' });
            return JSON.stringify(await response.json());
        }");
        using JsonDocument historyDocument = JsonDocument.Parse(historyJson);
        JsonElement historyEntry = historyDocument.RootElement.GetProperty("history")[0];
        Assert.Contains("SELECT 7", historyEntry.GetProperty("sql").GetString(), StringComparison.Ordinal);
        Assert.Equal(string.Empty, historyEntry.GetProperty("parametersJson").GetString());

        await page.Locator("#studio-new-tab").ClickAsync();
        await page.WaitForFunctionAsync(
            "() => document.querySelectorAll('#studio-query-tabs [data-tab-id]').length === 2");
        await page.Locator("#scdb-sql-editor").FillAsync("SELECT 8 AS eight;");
        await page.Locator("#studio-query-tabs [data-tab-id]").First.ClickAsync();
        Assert.Contains("SELECT 7", await page.Locator("#scdb-sql-editor").InputValueAsync(), StringComparison.Ordinal);
        await page.Locator("#studio-query-tabs [data-tab-id]").Nth(1).ClickAsync();
        Assert.Contains("SELECT 8", await page.Locator("#scdb-sql-editor").InputValueAsync(), StringComparison.Ordinal);
        await page.Locator("#studio-query-tabs [data-tab-id]").Nth(1).Locator("button.studio-tab__close").ClickAsync();
        await page.WaitForFunctionAsync(
            "() => document.querySelectorAll('#studio-query-tabs [data-tab-id]').length === 1");

        string saveResult = await page.EvaluateAsync<string>(@"async () => {
            const token = document.querySelector(""meta[name='scdb-request-verification-token']"")?.content || '';
            const response = await fetch('/api/workspace/queries', {
                method: 'POST',
                credentials: 'same-origin',
                headers: {
                    'Content-Type': 'application/json',
                    RequestVerificationToken: token
                },
                body: JSON.stringify({ name: 'E2E saved query', sql: 'SELECT 9 AS nine;', parametersJson: '' })
            });
            return JSON.stringify({ ok: response.ok, id: response.ok ? (await response.json()).id : null });
        }");
        using JsonDocument saveDocument = JsonDocument.Parse(saveResult);
        Assert.True(saveDocument.RootElement.GetProperty("ok").GetBoolean());
        await page.Locator("[data-studio-pane-target='saved']").ClickAsync();
        await page.WaitForFunctionAsync(
            "() => document.getElementById('studio-saved-list')?.textContent?.includes('E2E saved query') === true");
        await page.Locator("#studio-saved-list button.studio-workspace-item__delete").ClickAsync();
        await page.WaitForFunctionAsync(
            "() => document.getElementById('studio-saved-list')?.textContent?.includes('E2E saved query') === false");

        string values = string.Join(
            ", ",
            Enumerable.Range(1, 150).Select(index => $"({index}, 'row {index}')"));
        string virtualBatch =
            "CREATE TABLE virtual_rows (id INTEGER PRIMARY KEY, value TEXT);"
            + $"INSERT INTO virtual_rows (id, value) VALUES {values};"
            + "SELECT id, value FROM virtual_rows ORDER BY id;";
        await page.Locator("#studio-new-tab").ClickAsync();
        await page.Locator("#scdb-sql-editor").FillAsync(virtualBatch);
        await page.Locator("#studio-run").ClickAsync();
        await page.WaitForFunctionAsync(
            "() => { const text = document.getElementById('studio-execution-status')?.textContent || '';"
            + " return text.includes('Succeeded') && text.includes('3 statement(s)'); }");

        await page.WaitForFunctionAsync(@"async () => {
            const response = await fetch('/api/catalog/objects?q=virtual');
            if (!response.ok) return false;
            const objects = await response.json();
            return objects.some(item => item.name === 'virtual_rows');
        }");
        await page.WaitForFunctionAsync(
            "() => document.getElementById('studio-table-list')?.textContent?.includes('virtual_rows') === true");
        await page.Keyboard.PressAsync("Control+O");
        await page.WaitForFunctionAsync(
            "() => document.getElementById('studio-command-palette')?.open === true");
        await page.Locator("#studio-command-input").FillAsync("open table virtual");
        await page.WaitForFunctionAsync(
            "() => document.getElementById('studio-command-list')?.textContent?.includes('Open Table: virtual_rows') === true");
        await page.Locator("#studio-command-input").PressAsync("Enter");
        await page.WaitForFunctionAsync(
            "() => { const inspector = document.getElementById('studio-inspector');"
            + " return inspector && !inspector.hidden"
            + " && inspector.textContent.includes('virtual_rows')"
            + " && inspector.textContent.includes('value'); }");

        ILocator virtualGrid = page.Locator("#studio-results table.studio-grid");
        await virtualGrid.WaitForAsync(new LocatorWaitForOptions
        {
            State = WaitForSelectorState.Visible
        });
        int renderedRows = await virtualGrid.Locator("tbody tr.studio-grid__row").CountAsync();
        Assert.InRange(renderedRows, 1, 119);
        ILocator gridScroller = page.Locator("#studio-results .studio-grid-wrap");
        await gridScroller.EvaluateAsync("element => { element.scrollTop = element.scrollHeight; }");
        await page.WaitForFunctionAsync(
            "() => Array.from(document.querySelectorAll('#studio-results table.studio-grid tbody tr'))"
            + ".some(row => row.textContent.includes('row 150'))");

        ILocator csvLink = page.Locator("#studio-results a[data-export-format='csv']").Last;
        Assert.NotNull(await csvLink.GetAttributeAsync("download"));
        string csvHref = await csvLink.GetAttributeAsync("href")
            ?? throw new InvalidOperationException("CSV export link has no href.");
        IAPIResponse csvResponse = await page.APIRequest.GetAsync($"{server.BaseUrl}{csvHref}");
        Assert.True(csvResponse.Ok);
        Assert.Contains("text/csv", csvResponse.Headers["content-type"], StringComparison.OrdinalIgnoreCase);
        string[] csvLines = (await csvResponse.TextAsync())
            .Split(["\r\n"], StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(151, csvLines.Length);
        Assert.Equal("id,value", csvLines[0].TrimStart('\uFEFF'));
        Assert.Equal("150,row 150", csvLines[^1]);

        ILocator jsonLink = page.Locator("#studio-results a[data-export-format='json']").Last;
        Assert.NotNull(await jsonLink.GetAttributeAsync("download"));
        string jsonHref = await jsonLink.GetAttributeAsync("href")
            ?? throw new InvalidOperationException("JSON export link has no href.");
        IAPIResponse jsonResponse = await page.APIRequest.GetAsync($"{server.BaseUrl}{jsonHref}");
        Assert.True(jsonResponse.Ok);
        using (JsonDocument exportDocument = JsonDocument.Parse(await jsonResponse.TextAsync()))
        {
            JsonElement exportedRows = exportDocument.RootElement;
            Assert.Equal(150, exportedRows.GetArrayLength());
            Assert.Equal("row 150", exportedRows[149].GetProperty("value").GetString());
        }

        Assert.Contains("Safe Mode: On", await page.Locator("#studio-safe-mode-toggle").InnerTextAsync(), StringComparison.Ordinal);
        bool safeModeDialogSeen = false;
        void AcceptSafeModeDialog(object? sender, IDialog dialog)
        {
            safeModeDialogSeen = true;
            _ = dialog.AcceptAsync();
        }

        page.Dialog += AcceptSafeModeDialog;
        try
        {
            await page.Locator("#scdb-sql-editor").FillAsync("DELETE FROM virtual_rows;");
            await page.Locator("#studio-run").ClickAsync();
            await page.WaitForFunctionAsync(
                "() => document.getElementById('studio-execution-status')?.textContent?.includes('Succeeded · 1 statement(s)') === true");
        }
        finally
        {
            page.Dialog -= AcceptSafeModeDialog;
        }

        Assert.True(safeModeDialogSeen);
        _browserErrors.RemoveAll(error =>
            error.Contains("status of 409", StringComparison.OrdinalIgnoreCase));

        Assert.Empty(_browserErrors);
    }

    [Fact]
    public async Task StudioConnections_ListSwitchAndCloseWithoutLosingTheFirstConnection()
    {
        IPage page = _page ?? throw new InvalidOperationException("Playwright page was not initialized.");
        ScdmsTestServer server = _server ?? throw new InvalidOperationException("SCDMS test server was not initialized.");

        await page.GotoAsync($"{server.BaseUrl}/studio", new PageGotoOptions
        {
            WaitUntil = WaitUntilState.DOMContentLoaded
        });
        await page.WaitForFunctionAsync(
            "() => document.querySelectorAll('#studio-connection-select option').length === 1");
        string token = await page
            .Locator("meta[name='scdb-request-verification-token']")
            .GetAttributeAsync("content") ?? string.Empty;
        Dictionary<string, string> headers = new()
        {
            ["RequestVerificationToken"] = token
        };

        string secondPath = $"e2e-second-{Guid.NewGuid():N}";
        IAPIResponse created = await page.APIRequest.PostAsync(
            $"{server.BaseUrl}/api/connections",
            new APIRequestContextOptions
            {
                Headers = headers,
                DataObject = new
                {
                    name = "E2E second database",
                    connectionMode = 0,
                    localDatabasePath = secondPath,
                    localStorageMode = 0,
                    // SharpCoreDB 2.3.16: SQLite dialect (1) with the virtual integer rowid mode (1).
                    localSqlDialect = 1,
                    localSqliteRowIdMode = 1,
                    localReadOnly = false,
                    password = "scdb"
                }
            });
        Assert.Equal(201, created.Status);

        IAPIResponse listed = await page.APIRequest.GetAsync($"{server.BaseUrl}/api/connections");
        Assert.True(listed.Ok);
        using JsonDocument listDocument = JsonDocument.Parse(await listed.TextAsync());
        JsonElement connections = listDocument.RootElement.GetProperty("connections");
        Assert.Equal(2, connections.GetArrayLength());
        JsonElement secondConnection = connections.EnumerateArray()
            .First(connection => connection.GetProperty("name").GetString() == "E2E second database");
        Assert.Equal("Sqlite", secondConnection.GetProperty("localSqlDialect").GetString());
        Assert.Equal("VirtualInteger", secondConnection.GetProperty("localSqliteRowIdMode").GetString());
        Guid secondId = secondConnection.GetProperty("id").GetGuid();
        Guid firstId = connections.EnumerateArray()
            .First(connection => connection.GetProperty("id").GetGuid() != secondId)
            .GetProperty("id")
            .GetGuid();

        await page.GotoAsync($"{server.BaseUrl}/studio", new PageGotoOptions
        {
            WaitUntil = WaitUntilState.DOMContentLoaded
        });
        await page.WaitForFunctionAsync(
            "() => document.querySelectorAll('#studio-connection-select option').length === 2");
        Assert.Equal(secondId.ToString(), await page.Locator("#studio-connection-select").InputValueAsync());

        await page.Locator("#studio-safe-mode-toggle").ClickAsync();
        await page.WaitForFunctionAsync(
            "() => document.getElementById('studio-safe-mode-toggle')?.textContent?.includes('Safe Mode: Off') === true");
        await page.WaitForFunctionAsync(
            "() => document.getElementById('studio-safe-mode-toggle')?.disabled === false");
        await page.Locator("#studio-safe-mode-toggle").ClickAsync();
        await page.WaitForFunctionAsync(
            "() => document.getElementById('studio-safe-mode-toggle')?.textContent?.includes('Safe Mode: On') === true");

        await page.Locator("#scdb-sql-editor").FillAsync("SELECT 42 AS second_connection;");
        await page.Locator("#studio-run").ClickAsync();
        await page.WaitForFunctionAsync(
            "() => document.getElementById('studio-execution-status')?.textContent?.includes('Succeeded') === true");

        await page.Locator("#studio-connection-select").SelectOptionAsync(firstId.ToString());
        await page.WaitForFunctionAsync(
            "(id) => document.getElementById('studio-connection-select')?.value === id",
            firstId.ToString());

        IAPIResponse removed = await page.APIRequest.DeleteAsync(
            $"{server.BaseUrl}/api/connections/{secondId}",
            new APIRequestContextOptions { Headers = headers });
        Assert.Equal(204, removed.Status);

        IAPIResponse afterRemoval = await page.APIRequest.GetAsync($"{server.BaseUrl}/api/connections");
        using JsonDocument afterDocument = JsonDocument.Parse(await afterRemoval.TextAsync());
        Assert.Single(afterDocument.RootElement.GetProperty("connections").EnumerateArray());
        Assert.Equal(
            firstId,
            afterDocument.RootElement.GetProperty("activeConnectionId").GetGuid());

        Assert.Empty(_browserErrors);
    }

    [Fact]
    public async Task StudioConnections_MultiWriterConnectionIsSelectableAndRunsOnTheMvccStore()
    {
        IPage page = _page ?? throw new InvalidOperationException("Playwright page was not initialized.");
        ScdmsTestServer server = _server ?? throw new InvalidOperationException("SCDMS test server was not initialized.");

        await page.GotoAsync($"{server.BaseUrl}/studio", new PageGotoOptions
        {
            WaitUntil = WaitUntilState.DOMContentLoaded
        });
        await page.WaitForFunctionAsync(
            "() => document.querySelectorAll('#studio-connection-select option').length === 1");
        string token = await page
            .Locator("meta[name='scdb-request-verification-token']")
            .GetAttributeAsync("content") ?? string.Empty;
        Dictionary<string, string> headers = new()
        {
            ["RequestVerificationToken"] = token
        };

        string multiPath = $"e2e-multi-{Guid.NewGuid():N}";
        IAPIResponse created = await page.APIRequest.PostAsync(
            $"{server.BaseUrl}/api/connections",
            new APIRequestContextOptions
            {
                Headers = headers,
                DataObject = new
                {
                    name = "E2E multi-writer database",
                    connectionMode = 0,
                    localDatabasePath = multiPath,
                    localStorageMode = 0,
                    localConcurrencyMode = 1,
                    localReadOnly = false,
                    password = "scdb"
                }
            });
        Assert.Equal(201, created.Status);

        IAPIResponse listed = await page.APIRequest.GetAsync($"{server.BaseUrl}/api/connections");
        Assert.True(listed.Ok);
        using JsonDocument listDocument = JsonDocument.Parse(await listed.TextAsync());
        JsonElement connections = listDocument.RootElement.GetProperty("connections");
        JsonElement multiConnection = connections.EnumerateArray()
            .First(connection => connection.GetProperty("name").GetString() == "E2E multi-writer database");
        Assert.Equal("MultiWriter", multiConnection.GetProperty("localConcurrencyMode").GetString());
        Guid multiId = multiConnection.GetProperty("id").GetGuid();

        IAPIResponse capabilityResponse = await page.APIRequest.GetAsync(
            $"{server.BaseUrl}/api/session/capabilities");
        Assert.True(capabilityResponse.Ok);
        string capabilityJson = await capabilityResponse.TextAsync();
        Assert.Contains("\"concurrencyMode\":\"MultiWriter\"", capabilityJson, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("\"id\":\"sql.multi-writer\"", capabilityJson, StringComparison.OrdinalIgnoreCase);

        IAPIResponse executionResponse = await page.APIRequest.PostAsync(
            $"{server.BaseUrl}/api/executions",
            new APIRequestContextOptions
            {
                DataObject = new
                {
                    sql = "CREATE TABLE mw_items (id INTEGER PRIMARY KEY, name TEXT);"
                        + " INSERT INTO mw_items (id, name) VALUES (1, 'first');"
                        + " SELECT name FROM mw_items;",
                    parametersJson = string.Empty
                },
                Headers = headers
            });
        Assert.Equal(202, executionResponse.Status);
        JsonElement execution = (await executionResponse.JsonAsync())!.Value;
        Guid executionId = execution.GetProperty("id").GetGuid();
        JsonElement completed = await WaitForExecutionAsync(page, server.BaseUrl, executionId);
        Assert.Equal("Succeeded", completed.GetProperty("status").GetString());
        JsonElement statements = completed.GetProperty("statements");
        Assert.Equal(3, statements.GetArrayLength());
        Assert.Equal("first", statements[2].GetProperty("rows")[0][0].GetString());

        IAPIResponse removed = await page.APIRequest.DeleteAsync(
            $"{server.BaseUrl}/api/connections/{multiId}",
            new APIRequestContextOptions { Headers = headers });
        Assert.Equal(204, removed.Status);

        Assert.Empty(_browserErrors);
    }

    [Fact]
    public async Task DataPreview_ShowsBoundedReadOnlyRowsAndSorts()
    {
        IPage page = _page ?? throw new InvalidOperationException("Playwright page was not initialized.");
        ScdmsTestServer server = _server ?? throw new InvalidOperationException("SCDMS test server was not initialized.");

        // Bootstrap the browser session first: the root lands on /studio, and while the session has no
        // connection the Studio bounces through the classic bootstrap page (/classic), which connects the
        // seeded "scdb" database and redirects back. Waiting for that explicitly keeps this test
        // independent of that redirect chain — a raw APIRequest could otherwise beat the session cookie
        // the chain just set, and the data endpoints resolve the active connection from the session
        // (Chromium-only failure in run 48995298946).
        await page.GotoAsync(server.BaseUrl, new PageGotoOptions
        {
            WaitUntil = WaitUntilState.DOMContentLoaded
        });
        await page.GotoAsync($"{server.BaseUrl}/studio", new PageGotoOptions
        {
            WaitUntil = WaitUntilState.DOMContentLoaded
        });
        await EnsureSingleConnectionActiveAsync(page, server);

        await page.WaitForFunctionAsync(
            "() => document.querySelectorAll('#studio-table-list button[data-studio-table]').length > 0");

        IAPIResponse apiResponse = await page.APIRequest.GetAsync(
            $"{server.BaseUrl}/api/data/table?name=welcome&limit=2&orderBy=id&descending=true");
        Assert.True(
            apiResponse.Ok,
            $"GET /api/data/table failed with HTTP {apiResponse.Status}: {await apiResponse.TextAsync()}");
        using JsonDocument apiDocument = JsonDocument.Parse(await apiResponse.TextAsync());
        JsonElement apiPage = apiDocument.RootElement;
        Assert.Equal("welcome", apiPage.GetProperty("table").GetString());
        Assert.Equal(2, apiPage.GetProperty("rows").GetArrayLength());
        Assert.Equal("3", apiPage.GetProperty("rows")[0][0].GetString());
        Assert.True(apiPage.GetProperty("hasMore").GetBoolean());
        Assert.True(apiPage.GetProperty("editingSupported").GetBoolean());
        Assert.Equal("id", apiPage.GetProperty("identityColumns")[0].GetString());
        Assert.Equal(2, apiPage.GetProperty("rowKeys").GetArrayLength());
        Assert.Equal("3", apiPage.GetProperty("rowKeys")[0].GetProperty("id").GetString());

        await page.Locator("[data-studio-mode-target='data']").ClickAsync();
        await page.WaitForFunctionAsync(
            "() => document.getElementById('studio-data-workspace')?.hidden === false"
            + " && document.getElementById('studio-data-status')?.textContent === 'Preview ready'");
        Assert.Equal("welcome", await page.Locator("#studio-data-table").InputValueAsync());
        Assert.Contains(
            "Double-click",
            await page.Locator("#studio-data-note").InnerTextAsync(),
            StringComparison.OrdinalIgnoreCase);

        ILocator dataGrid = page.Locator("#studio-data-workspace table.studio-grid");
        await dataGrid.WaitForAsync(new LocatorWaitForOptions
        {
            State = WaitForSelectorState.Visible
        });
        Assert.Equal(3, await dataGrid.Locator("tbody tr").CountAsync());
        Assert.Contains(
            "Welcome to SharpCoreDB!",
            await dataGrid.Locator("tbody").InnerTextAsync(),
            StringComparison.Ordinal);

        await dataGrid.Locator("button[data-data-sort='id']").ClickAsync();
        await page.WaitForFunctionAsync(
            "() => { const first = document.querySelector(\"#studio-data-workspace table.studio-grid tbody tr td:nth-child(2)\");"
            + " return first && first.textContent === '3'; }");
        Assert.Contains(
            "sorted by id desc",
            await page.Locator("#studio-data-caption").InnerTextAsync(),
            StringComparison.OrdinalIgnoreCase);
        ILocator messageCell = dataGrid.Locator("tbody tr").First.Locator("td").Nth(2);
        await messageCell.DblClickAsync();
        ILocator cellEditor = messageCell.Locator("input.studio-grid__editor");
        await cellEditor.WaitForAsync(new LocatorWaitForOptions
        {
            State = WaitForSelectorState.Visible
        });
        await cellEditor.FillAsync("Updated from E2E");
        await cellEditor.PressAsync("Enter");
        await page.WaitForFunctionAsync(
            "() => document.getElementById('studio-data-save')?.disabled === false");

        bool saveDialogSeen = false;
        void AcceptSaveDialog(object? sender, IDialog dialog)
        {
            saveDialogSeen = true;
            _ = dialog.AcceptAsync();
        }

        page.Dialog += AcceptSaveDialog;
        try
        {
            await page.Locator("#studio-data-save").ClickAsync();
            await page.WaitForFunctionAsync(
                "() => document.getElementById('studio-data-status')?.textContent?.includes('Saved') === true");
        }
        finally
        {
            page.Dialog -= AcceptSaveDialog;
        }

        Assert.True(saveDialogSeen);
        string updatedPageJson = await page.EvaluateAsync<string>(@"
            async () => {
                const response = await fetch('/api/data/table?name=welcome&limit=10&orderBy=id&descending=false');
                return JSON.stringify(await response.json());
            }");
        using JsonDocument updatedPageDocument = JsonDocument.Parse(updatedPageJson);
        JsonElement updatedRows = updatedPageDocument.RootElement.GetProperty("rows");
        JsonElement updatedRow = updatedRows.EnumerateArray()
            .First(row => row[0].GetString() == "3");
        Assert.Equal("Updated from E2E", updatedRow[1].GetString());



        await page.Locator("[data-studio-mode-target='query']").ClickAsync();
        await page.WaitForFunctionAsync(
            "() => document.getElementById('studio-data-workspace')?.hidden === true"
            + " && document.querySelector('.studio-workspace')?.hidden === false");

        Assert.Empty(_browserErrors);
    }

    [Fact]
    public async Task DataActivity_PagesFiltersAndInsertsRows()
    {
        IPage page = _page ?? throw new InvalidOperationException("Playwright page was not initialized.");
        ScdmsTestServer server = _server ?? throw new InvalidOperationException("SCDMS test server was not initialized.");

        await page.GotoAsync(server.BaseUrl, new PageGotoOptions
        {
            WaitUntil = WaitUntilState.DOMContentLoaded
        });
        await page.GotoAsync($"{server.BaseUrl}/studio", new PageGotoOptions
        {
            WaitUntil = WaitUntilState.DOMContentLoaded
        });
        await EnsureSingleConnectionActiveAsync(page, server);
        await page.WaitForFunctionAsync(
            "() => document.querySelectorAll('#studio-table-list button[data-studio-table]').length > 0");

        // Offset paging: the second single-row page starts at the second row.
        IAPIResponse offsetResponse = await page.APIRequest.GetAsync(
            $"{server.BaseUrl}/api/data/table?name=welcome&limit=1&offset=1");
        Assert.True(
            offsetResponse.Ok,
            $"GET /api/data/table failed with HTTP {offsetResponse.Status}: {await offsetResponse.TextAsync()}");
        using JsonDocument offsetDocument = JsonDocument.Parse(await offsetResponse.TextAsync());
        JsonElement offsetPage = offsetDocument.RootElement;
        Assert.Equal(1, offsetPage.GetProperty("offset").GetInt32());
        Assert.Equal(1, offsetPage.GetProperty("rows").GetArrayLength());
        Assert.Equal("2", offsetPage.GetProperty("rows")[0][0].GetString());
        Assert.True(offsetPage.GetProperty("hasMore").GetBoolean());

        // A typed filter narrows the preview and is echoed back in canonical spelling.
        string filterJson = Uri.EscapeDataString(
            "[{\"column\":\"message\",\"operator\":\"contains\",\"value\":\"SharpCoreDB\"}]");
        IAPIResponse filterResponse = await page.APIRequest.GetAsync(
            $"{server.BaseUrl}/api/data/table?name=welcome&limit=10&filters={filterJson}");
        Assert.True(
            filterResponse.Ok,
            $"Filtered GET /api/data/table failed with HTTP {filterResponse.Status}: {await filterResponse.TextAsync()}");
        using JsonDocument filterDocument = JsonDocument.Parse(await filterResponse.TextAsync());
        JsonElement filterPage = filterDocument.RootElement;
        Assert.Equal(1, filterPage.GetProperty("rows").GetArrayLength());
        Assert.Equal("1", filterPage.GetProperty("rows")[0][0].GetString());
        Assert.Equal("message", filterPage.GetProperty("filters")[0].GetProperty("column").GetString());
        Assert.Equal("contains", filterPage.GetProperty("filters")[0].GetProperty("operator").GetString());

        await page.Locator("[data-studio-mode-target='data']").ClickAsync();
        await page.WaitForFunctionAsync(
            "() => document.getElementById('studio-data-workspace')?.hidden === false"
            + " && document.getElementById('studio-data-status')?.textContent === 'Preview ready'");

        ILocator dataGrid = page.Locator("#studio-data-workspace table.studio-grid");
        await dataGrid.WaitForAsync(new LocatorWaitForOptions { State = WaitForSelectorState.Visible });
        Assert.Equal("Rows 1–3", await page.Locator("#studio-data-page").InnerTextAsync());
        Assert.True(await page.Locator("#studio-data-prev").IsDisabledAsync());
        Assert.True(await page.Locator("#studio-data-next").IsDisabledAsync());

        await page.Locator("#studio-data-filter-column").SelectOptionAsync("message");
        await page.Locator("#studio-data-filter-operator").SelectOptionAsync("contains");
        await page.Locator("#studio-data-filter-value").FillAsync("SharpCoreDB");
        await page.Locator("#studio-data-filter-add").ClickAsync();
        await page.WaitForFunctionAsync(
            "() => document.querySelectorAll('#studio-data-workspace table.studio-grid tbody tr').length === 1"
            + " && document.getElementById('studio-data-status')?.textContent === 'Preview ready'");
        Assert.Contains(
            "message contains",
            await page.Locator("#studio-data-filters").InnerTextAsync(),
            StringComparison.OrdinalIgnoreCase);
        Assert.Contains(
            "1 filter(s)",
            await page.Locator("#studio-data-caption").InnerTextAsync(),
            StringComparison.OrdinalIgnoreCase);

        await page.Locator("#studio-data-filter-clear").ClickAsync();
        await page.WaitForFunctionAsync(
            "() => document.querySelectorAll('#studio-data-workspace table.studio-grid tbody tr').length === 3"
            + " && document.getElementById('studio-data-status')?.textContent === 'Preview ready'");

        // Stage an insert row: only the message cell is set, so the AUTOINCREMENT id stays engine-generated.
        await page.Locator("#studio-data-add-row").ClickAsync();
        ILocator insertRow = dataGrid.Locator("tbody tr.studio-grid__row--insert");
        await insertRow.WaitForAsync(new LocatorWaitForOptions { State = WaitForSelectorState.Visible });
        ILocator insertCell = insertRow.Locator("td").Nth(2);
        await insertCell.DblClickAsync();
        ILocator insertEditor = insertCell.Locator("input.studio-grid__editor");
        await insertEditor.WaitForAsync(new LocatorWaitForOptions { State = WaitForSelectorState.Visible });
        await insertEditor.FillAsync("Inserted from E2E");
        await insertEditor.PressAsync("Enter");
        await page.WaitForFunctionAsync(
            "() => document.getElementById('studio-data-save')?.disabled === false");

        bool saveDialogSeen = false;
        void AcceptSaveDialog(object? sender, IDialog dialog)
        {
            saveDialogSeen = true;
            _ = dialog.AcceptAsync();
        }

        page.Dialog += AcceptSaveDialog;
        try
        {
            await page.Locator("#studio-data-save").ClickAsync();
            await page.WaitForFunctionAsync(
                "() => document.getElementById('studio-data-status')?.textContent?.includes('Saved') === true");
        }
        finally
        {
            page.Dialog -= AcceptSaveDialog;
        }

        Assert.True(saveDialogSeen);
        string insertedJson = await page.EvaluateAsync<string>(@"
            async () => {
                const response = await fetch('/api/data/table?name=welcome&limit=10&orderBy=id&descending=false');
                return JSON.stringify(await response.json());
            }");
        using JsonDocument insertedDocument = JsonDocument.Parse(insertedJson);
        JsonElement insertedRows = insertedDocument.RootElement.GetProperty("rows");
        Assert.Contains(
            insertedRows.EnumerateArray(),
            row => row[1].GetString() == "Inserted from E2E");
        Assert.Empty(_browserErrors);
    }

    [Fact]
    public async Task TableDesigner_CreatesTableWithColumnAndIndex()
    {
        IPage page = _page ?? throw new InvalidOperationException("Playwright page was not initialized.");
        ScdmsTestServer server = _server ?? throw new InvalidOperationException("SCDMS test server was not initialized.");
        List<string> failures = [];
        void TrackFailure(object? sender, IResponse response)
        {
            if (response.Status >= 400)
            {
                failures.Add($"{response.Status} {response.Url}");
            }
        }

        page.Response += TrackFailure;
        await page.GotoAsync(server.BaseUrl, new PageGotoOptions { WaitUntil = WaitUntilState.DOMContentLoaded });
        await page.GotoAsync($"{server.BaseUrl}/studio", new PageGotoOptions { WaitUntil = WaitUntilState.DOMContentLoaded });
        await EnsureSingleConnectionActiveAsync(page, server);
        await page.WaitForFunctionAsync(
            "() => document.querySelectorAll('#studio-table-list button[data-studio-table]').length > 0");

        await page.Locator("#studio-designer-open").ClickAsync();
        ILocator dialog = page.Locator("#studio-designer-dialog");
        await dialog.WaitForAsync(new LocatorWaitForOptions { State = WaitForSelectorState.Visible });

        await page.Locator("#studio-designer-table").FillAsync("e2e_designer");
        await page.Locator("#studio-designer-add-column").ClickAsync();
        await page.Locator("#studio-designer-columns input[aria-label='Column 3 name']").FillAsync("status");
        await page.Locator("#studio-designer-columns input[aria-label='Column 3 default']").FillAsync("'new'");
        await page.Locator("#studio-designer-add-column").ClickAsync();
        await page.Locator("#studio-designer-columns input[aria-label='Column 4 name']").FillAsync("status_copy");
        await page.Locator("#studio-designer-columns input[aria-label='Column 4 generated expression']").FillAsync("status");
        await page.Locator("#studio-designer-columns select[aria-label='Column 4 generated storage']").SelectOptionAsync("STORED");

        await page.Locator("#studio-designer-add-index").ClickAsync();
        await page.Locator("#studio-designer-indexes input[aria-label='Index 1 name']").FillAsync("ix_e2e_designer_status");
        await page.Locator("#studio-designer-indexes input[aria-label='Index 1 columns']").FillAsync("status");

        await page.WaitForFunctionAsync(
            "() => document.getElementById('studio-designer-sql')?.textContent?.includes('CREATE TABLE \"e2e_designer\"') === true"
            + " && document.getElementById('studio-designer-sql')?.textContent?.includes('CREATE INDEX \"ix_e2e_designer_status\"') === true"
            + " && document.getElementById('studio-designer-sql')?.textContent?.includes('GENERATED ALWAYS AS (status) STORED') === true"
            + " && document.getElementById('studio-designer-create')?.disabled === false");
        string previewSql = await page.Locator("#studio-designer-sql").InnerTextAsync();
        Assert.Contains("AUTOINCREMENT", previewSql, StringComparison.Ordinal);
        Assert.Contains("DEFAULT 'new'", previewSql, StringComparison.Ordinal);
        Assert.Contains("GENERATED ALWAYS AS (status) STORED", previewSql, StringComparison.Ordinal);

        await page.Locator("#studio-designer-create").ClickAsync();
        await page.WaitForFunctionAsync(
            "() => document.getElementById('studio-designer-dialog')?.open === false"
            + " && document.querySelector('#studio-table-list button[data-studio-table=\"e2e_designer\"]') !== null");

        string inspectJson = await page.EvaluateAsync<string>(@"
            async () => {
                const response = await fetch('/api/catalog/inspect?name=e2e_designer');
                return JSON.stringify(await response.json());
            }");
        using JsonDocument inspectDocument = JsonDocument.Parse(inspectJson);
        JsonElement details = inspectDocument.RootElement;
        Assert.Equal("e2e_designer", details.GetProperty("name").GetString());
        string[] columnNames = details.GetProperty("columns").EnumerateArray()
            .Select(column => column.GetProperty("name").GetString() ?? string.Empty)
            .ToArray();
        Assert.Equal(["id", "name", "status", "status_copy"], columnNames);
        JsonElement generatedColumn = details.GetProperty("columns").EnumerateArray()
            .Single(column => column.GetProperty("name").GetString() == "status_copy");
        Assert.True(generatedColumn.GetProperty("isGenerated").GetBoolean());
        Assert.Equal("status", generatedColumn.GetProperty("generationExpression").GetString());
        Assert.Equal("STORED", generatedColumn.GetProperty("generatedStorage").GetString());
        Assert.Equal("id", details.GetProperty("primaryKeyColumns")[0].GetString());
        Assert.Contains(
            details.GetProperty("indexes").EnumerateArray().Select(index => index.GetString() ?? string.Empty),
            index => index.Contains("ix_e2e_designer_status", StringComparison.Ordinal));
        Assert.False(details.GetProperty("ddlIsApproximate").GetBoolean());

        page.Response -= TrackFailure;
        Assert.True(
            _browserErrors.Count == 0,
            $"browser errors: {string.Join(" | ", _browserErrors)} / failed responses: {string.Join(" | ", failures)}");
    }

    [Fact]
    public async Task SqlFile_ExportsDialectsAndImportsAScript()
    {
        IPage page = _page ?? throw new InvalidOperationException("Playwright page was not initialized.");
        ScdmsTestServer server = _server ?? throw new InvalidOperationException("SCDMS test server was not initialized.");
        List<string> failures = [];
        void TrackFailure(object? sender, IResponse response)
        {
            if (response.Status >= 400)
            {
                failures.Add($"{response.Status} {response.Url}");
            }
        }

        page.Response += TrackFailure;
        await page.GotoAsync($"{server.BaseUrl}/studio", new PageGotoOptions { WaitUntil = WaitUntilState.DOMContentLoaded });
        await EnsureSingleConnectionActiveAsync(page, server);
        await page.WaitForFunctionAsync(
            "() => document.querySelectorAll('#studio-table-list button[data-studio-table]').length > 0");

        // Each dialect must render the welcome table in its own shape: ANSI/PostgreSQL double quotes,
        // T-SQL brackets with GO batches, MySQL backticks; schema and data sections are selectable.
        string ansiSql = await page.EvaluateAsync<string>(@"
            async () => {
                const response = await fetch('/api/exports/sql?dialect=ansi&schema=true&data=true');
                return response.ok ? await response.text() : 'HTTP ' + response.status + ' ' + (await response.text()).slice(0, 600);
            }");
        Assert.Contains("-- Dialect: ANSI SQL (SharpCoreDB) (ansi)", ansiSql, StringComparison.Ordinal);
        Assert.Contains("CREATE TABLE \"welcome\"", ansiSql, StringComparison.Ordinal);
        Assert.Contains("INSERT INTO \"welcome\" (\"id\"", ansiSql, StringComparison.Ordinal);

        string tsql = await page.EvaluateAsync<string>(@"
            async () => {
                const response = await fetch('/api/exports/sql?dialect=tsql&schema=true&data=false');
                return response.ok ? await response.text() : 'HTTP ' + response.status;
            }");
        Assert.Contains("CREATE TABLE [welcome]", tsql, StringComparison.Ordinal);
        Assert.Contains("GO", tsql, StringComparison.Ordinal);
        Assert.DoesNotContain("INSERT INTO", tsql, StringComparison.Ordinal);

        string mysql = await page.EvaluateAsync<string>(@"
            async () => {
                const response = await fetch('/api/exports/sql?dialect=mysql&schema=false&data=true');
                return response.ok ? await response.text() : 'HTTP ' + response.status;
            }");
        Assert.DoesNotContain("CREATE TABLE", mysql, StringComparison.Ordinal);
        Assert.Contains("INSERT INTO `welcome` (`id`", mysql, StringComparison.Ordinal);

        string postgres = await page.EvaluateAsync<string>(@"
            async () => {
                const response = await fetch('/api/exports/sql?dialect=postgresql&schema=true&data=true');
                return response.ok ? await response.text() : 'HTTP ' + response.status;
            }");
        Assert.Contains("CREATE TABLE \"welcome\"", postgres, StringComparison.Ordinal);
        Assert.Contains("INSERT INTO \"welcome\" (\"id\"", postgres, StringComparison.Ordinal);

        // The dialog drives both flows: a dialect export downloads a .sql file, and an uploaded script
        // runs statement by statement after the confirmation prompt.
        await page.Locator("#studio-sqlfile-open").ClickAsync();
        ILocator dialog = page.Locator("#studio-sqlfile-dialog");
        await dialog.WaitForAsync(new LocatorWaitForOptions { State = WaitForSelectorState.Visible });

        await page.Locator("#studio-sql-export-dialect").SelectOptionAsync("mysql");
        await page.Locator("#studio-sql-export-data").UncheckAsync();
        IDownload download = await page.RunAndWaitForDownloadAsync(async () =>
            await page.Locator("#studio-sql-export-start").ClickAsync());
        Assert.Contains("mysql", download.SuggestedFilename, StringComparison.OrdinalIgnoreCase);
        Assert.EndsWith(".sql", download.SuggestedFilename, StringComparison.OrdinalIgnoreCase);
        string downloadPath = await download.PathAsync();
        string downloadedSql = await File.ReadAllTextAsync(downloadPath, TestContext.Current.CancellationToken);
        Assert.Contains("CREATE TABLE `welcome`", downloadedSql, StringComparison.Ordinal);
        Assert.DoesNotContain("INSERT INTO", downloadedSql, StringComparison.Ordinal);

        const string ImportScript =
            "CREATE TABLE \"e2e_imported\" (\"id\" INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT, \"label\" TEXT NOT NULL);\n"
            + "INSERT INTO \"e2e_imported\" (\"label\") VALUES ('first');\n"
            + "INSERT INTO \"e2e_imported\" (\"label\") VALUES ('second');";
        await page.Locator("#studio-sql-import-file").SetInputFilesAsync(new FilePayload
        {
            Name = "e2e-import.sql",
            MimeType = "text/plain",
            Buffer = Encoding.UTF8.GetBytes(ImportScript)
        });
        await page.WaitForFunctionAsync(
            "() => document.getElementById('studio-sql-import-start')?.disabled === false"
            + " && document.getElementById('studio-sql-import-info')?.textContent?.includes('e2e-import.sql') === true");

        bool importDialogSeen = false;
        void AcceptImportDialog(object? sender, IDialog confirmDialog)
        {
            importDialogSeen = true;
            _ = confirmDialog.AcceptAsync();
        }

        page.Dialog += AcceptImportDialog;
        try
        {
            await page.Locator("#studio-sql-import-start").ClickAsync();
            await page.WaitForFunctionAsync(
                "() => document.getElementById('studio-sqlfile-status')?.textContent?.startsWith('Imported 3 statement(s)') === true");
        }
        finally
        {
            page.Dialog -= AcceptImportDialog;
        }

        Assert.True(importDialogSeen);
        await page.WaitForFunctionAsync(
            "() => document.querySelector('#studio-table-list button[data-studio-table=\"e2e_imported\"]') !== null");

        string importedJson = await page.EvaluateAsync<string>(@"
            async () => {
                const response = await fetch('/api/data/table?name=e2e_imported&limit=10&orderBy=id');
                return JSON.stringify(await response.json());
            }");
        using JsonDocument importedDocument = JsonDocument.Parse(importedJson);
        JsonElement rows = importedDocument.RootElement.GetProperty("rows");
        Assert.Equal(2, rows.GetArrayLength());
        Assert.Equal("first", rows[0][1].GetString());
        Assert.Equal("second", rows[1][1].GetString());

        page.Response -= TrackFailure;
        Assert.True(
            _browserErrors.Count == 0,
            $"browser errors: {string.Join(" | ", _browserErrors)} / failed responses: {string.Join(" | ", failures)}");
    }

    [Fact]
    public async Task StudioObjectExplorer_DescribesProceduresAndTakesALocalBackup()
    {
        IPage page = _page ?? throw new InvalidOperationException("Playwright page was not initialized.");
        ScdmsTestServer server = _server ?? throw new InvalidOperationException("SCDMS test server was not initialized.");

        await page.GotoAsync($"{server.BaseUrl}/studio", new PageGotoOptions
        {
            WaitUntil = WaitUntilState.DOMContentLoaded
        });
        await page.Locator("#scdb-sql-editor").WaitForAsync(new LocatorWaitForOptions
        {
            State = WaitForSelectorState.Visible
        });

        // A procedure is created through the normal batch path. Its BEGIN … END body carries its own
        // semicolons, so this also proves the splitter keeps the statement together (SharpCoreDB 2.3.11).
        await page.Locator("#scdb-sql-editor").FillAsync(
            "CREATE TABLE e2e_rows (id INTEGER PRIMARY KEY, label TEXT);"
            + "INSERT INTO e2e_rows (id, label) VALUES (1, 'alpha');"
            + "CREATE SCHEMA e2e_sales;"
            + "CREATE SEQUENCE e2e_sales.e2e_seq START WITH 10 INCREMENT BY 5;"
            + "CREATE TABLE e2e_sales.e2e_items (id INTEGER GENERATED ALWAYS AS IDENTITY (START WITH 100 INCREMENT BY 5) PRIMARY KEY, "
            + "qty INTEGER, total INTEGER GENERATED ALWAYS AS (qty * 2) STORED);"
            + "CREATE PROCEDURE e2e_seed @id INTEGER, @note TEXT OUT "
            + "BEGIN INSERT INTO e2e_rows (id, label) VALUES (@id, 'seeded'); END;");
        await page.Locator("#studio-run").ClickAsync();
        await page.WaitForFunctionAsync(
            "() => document.getElementById('studio-execution-status')?.textContent?.includes('Succeeded') === true");

        ILocator procedure = page.Locator("#studio-table-list button[data-studio-kind='procedure']");
        await procedure.WaitForAsync(new LocatorWaitForOptions
        {
            State = WaitForSelectorState.Visible
        });
        string procedureButton = await procedure.InnerTextAsync();
        Assert.Contains("e2e_seed", procedureButton, StringComparison.Ordinal);
        // The badge is styled uppercase, so the rendered text is PROCEDURE.
        Assert.Contains("procedure", procedureButton, StringComparison.OrdinalIgnoreCase);

        await procedure.ClickAsync();
        await page.WaitForFunctionAsync(
            "() => document.getElementById('studio-inspector-body')?.textContent?.includes('CREATE PROCEDURE e2e_seed') === true");
        string inspector = await page.Locator("#studio-inspector-body").InnerTextAsync();
        Assert.Contains("@id", inspector, StringComparison.Ordinal);
        Assert.Contains("OUT", inspector, StringComparison.Ordinal);

        // Sequences join the object tree with their own icon, badge and inspector (SharpCoreDB 2.3.17).
        ILocator sequence = page.Locator("#studio-table-list button[data-studio-kind='sequence']");
        await sequence.WaitForAsync(new LocatorWaitForOptions
        {
            State = WaitForSelectorState.Visible
        });
        string sequenceButton = await sequence.InnerTextAsync();
        Assert.Contains("e2e_sales.e2e_seq", sequenceButton, StringComparison.Ordinal);
        Assert.Contains("sequence", sequenceButton, StringComparison.OrdinalIgnoreCase);
        await sequence.ClickAsync();
        await page.WaitForFunctionAsync(
            "() => document.getElementById('studio-inspector-body')?.textContent?.includes('CREATE SEQUENCE') === true");
        string sequenceInspector = await page.Locator("#studio-inspector-body").InnerTextAsync();
        Assert.Contains("schema e2e_sales", sequenceInspector, StringComparison.Ordinal);
        Assert.Contains("START WITH 10", sequenceInspector, StringComparison.Ordinal);
        Assert.Contains("INCREMENT BY 5", sequenceInspector, StringComparison.Ordinal);
        Assert.Contains("last value not used yet", sequenceInspector, StringComparison.Ordinal);

        // A schema-qualified table reports its schema, generated column and identity options.
        ILocator schemaTable = page.Locator("#studio-table-list button[data-studio-table='e2e_sales.e2e_items']");
        await schemaTable.WaitForAsync(new LocatorWaitForOptions
        {
            State = WaitForSelectorState.Visible
        });
        await schemaTable.ClickAsync();
        await page.WaitForFunctionAsync(
            "() => document.getElementById('studio-inspector-body')?.textContent?.includes('schema e2e_sales') === true"
            + " && document.getElementById('studio-inspector-body')?.textContent?.includes('Identity columns:') === true");
        string tableInspector = await page.Locator("#studio-inspector-body").InnerTextAsync();
        Assert.Contains("Generated columns: total AS (qty * 2) STORED", tableInspector, StringComparison.Ordinal);
        Assert.Contains(
            "Identity columns: id ALWAYS (START WITH 100 INCREMENT BY 5)",
            tableInspector,
            StringComparison.Ordinal);

        // The Data activity must not offer a procedure: it has no columns, key or row locator.
        await page.Locator("[data-studio-mode-target='data']").ClickAsync();
        await page.WaitForFunctionAsync(
            "() => document.getElementById('studio-data-workspace')?.hidden === false");
        IReadOnlyList<string> dataOptions = await page.Locator("#studio-data-table option").AllInnerTextsAsync();
        Assert.DoesNotContain("e2e_seed", dataOptions);
        await page.Locator("[data-studio-mode-target='query']").ClickAsync();

        await page.Locator("#studio-backups-open").ClickAsync();
        await page.Locator("#studio-backups-dialog").WaitForAsync(new LocatorWaitForOptions
        {
            State = WaitForSelectorState.Visible
        });
        await page.WaitForFunctionAsync(
            "() => document.getElementById('studio-backups-summary')?.textContent?.includes('local') === true");
        await page.Locator("#studio-backup-create").ClickAsync();
        try
        {
            await page.WaitForFunctionAsync(
                "() => document.getElementById('studio-backups-status')?.textContent?.includes('Created') === true");
        }
        catch (TimeoutException exception)
        {
            string statusText = await page.Locator("#studio-backups-status").InnerTextAsync();
            string dialogText = await page.Locator("#studio-backups-dialog").InnerTextAsync();
            throw new InvalidOperationException(
                $"Backup dialog did not report a created backup. Status: {statusText}; dialog: {dialogText}; "
                + $"errors: {string.Join(" | ", _browserErrors)}",
                exception);
        }

        await page.WaitForFunctionAsync(
            "() => document.getElementById('studio-backups-list')?.textContent?.includes('.scdb') === true");
        await page.Locator("#studio-backups-cancel").ClickAsync();

        // The endpoint agrees with the dialog and the backup is a real database file on disk.
        string backupsJson = await page.EvaluateAsync<string>(
            "async () => JSON.stringify(await (await fetch('/api/database/backups', { credentials: 'same-origin' })).json())");
        using JsonDocument document = JsonDocument.Parse(backupsJson);
        JsonElement root = document.RootElement;
        Assert.Equal("local", root.GetProperty("source").GetString());
        Assert.True(root.GetProperty("canCreate").GetBoolean());
        Assert.False(root.GetProperty("canRestore").GetBoolean());
        string? backupPath = root.GetProperty("backups")[0].GetProperty("path").GetString();
        Assert.False(string.IsNullOrWhiteSpace(backupPath));
        Assert.True(File.Exists(backupPath));

        Assert.Empty(_browserErrors);
    }

    /// <summary>
    /// Waits until the browser session is bound to the server, asserts the seeded default database is
    /// the only open connection and makes that connection the active one.
    /// </summary>
    /// <remarks>
    /// The data endpoints resolve the active connection from the browser session, so a test that hits
    /// them directly has to establish the session and the active connection itself instead of relying
    /// on what the shell happened to render. Returns the id of the connection that is now active.
    /// </remarks>
    private static async Task<Guid> EnsureSingleConnectionActiveAsync(IPage page, ScdmsTestServer server)
    {
        IAPIResponse? listed = null;
        for (int attempt = 0; attempt < 100; attempt++)
        {
            listed = await page.APIRequest.GetAsync($"{server.BaseUrl}/api/connections");
            if (listed.Ok)
            {
                break;
            }

            await Task.Delay(100);
        }

        if (listed is null || !listed.Ok)
        {
            throw new InvalidOperationException(
                $"GET /api/connections did not succeed for this browser session (HTTP {listed?.Status}). "
                + $"Body: {(listed is null ? "<none>" : await listed.TextAsync())}");
        }

        using JsonDocument document = JsonDocument.Parse(await listed.TextAsync());
        JsonElement root = document.RootElement;
        JsonElement connection = Assert.Single(root.GetProperty("connections").EnumerateArray());
        Guid connectionId = connection.GetProperty("id").GetGuid();

        JsonElement activeConnectionId = root.GetProperty("activeConnectionId");
        if (activeConnectionId.ValueKind == JsonValueKind.String
            && activeConnectionId.GetGuid() == connectionId)
        {
            return connectionId;
        }

        string token = await page
            .Locator("meta[name='scdb-request-verification-token']")
            .GetAttributeAsync("content") ?? string.Empty;
        IAPIResponse activated = await page.APIRequest.PostAsync(
            $"{server.BaseUrl}/api/connections/{connectionId}/activate",
            new APIRequestContextOptions
            {
                Headers = new Dictionary<string, string>
                {
                    ["RequestVerificationToken"] = token
                }
            });
        Assert.Equal(204, activated.Status);

        // The shell renders the dropdown from the server state, so reload it to pick up the switch.
        await page.GotoAsync($"{server.BaseUrl}/studio", new PageGotoOptions
        {
            WaitUntil = WaitUntilState.DOMContentLoaded
        });
        await page.WaitForFunctionAsync(
            "(id) => document.getElementById('studio-connection-select')?.value === id",
            connectionId.ToString());

        return connectionId;
    }

    private static async Task<JsonElement> WaitForExecutionAsync(IPage page, string baseUrl, Guid executionId)
    {
        for (int attempt = 0; attempt < 100; attempt++)
        {
            IAPIResponse response = await page.APIRequest.GetAsync($"{baseUrl}/api/executions/{executionId}");
            Assert.True(response.Ok);
            JsonElement snapshot = (await response.JsonAsync())!.Value;
            string? status = snapshot.GetProperty("status").GetString();
            if (status is "Succeeded" or "Failed" or "Cancelled")
            {
                return snapshot;
            }

            await Task.Delay(100);
        }

        throw new TimeoutException($"Execution {executionId} did not reach a terminal state.");
    }

    public async ValueTask DisposeAsync()
    {
        if (_context is not null)
        {
            await _context.DisposeAsync();
        }

        if (_browser is not null)
        {
            await _browser.DisposeAsync();
        }

        _playwright?.Dispose();

        if (_server is not null)
        {
            await _server.DisposeAsync();
        }
    }
}
