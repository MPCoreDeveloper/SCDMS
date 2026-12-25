using System.Globalization;
using System.Text.Json;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.Extensions.Options;
using Scdms.Models;
using Scdms.Services;

namespace Scdms;

/// <summary>Registers the SCDMS minimal API endpoints and antiforgery middleware.</summary>
internal static class ScdmsEndpoints
{
    private const string NoStore = "no-store";
    private const string TransactionsPath = "/api/transactions";
    private static readonly JsonSerializerOptions ExecutionJsonOptions = new(JsonSerializerDefaults.Web);

    public static void Map(WebApplication app)
    {
        MapHealthAndCatalog(app);
        MapDataPreview(app);
        MapDataChanges(app);
        MapTableDesigner(app);
        MapDatabaseAccounts(app);
        MapDatabaseStorageConversion(app);
        MapDatabaseBackups(app);
        MapAntiforgery(app);
        MapExecutionStart(app);
        MapExecutionRead(app);
        MapExecutionEvents(app);
        MapExecutionCancel(app);
        MapExports(app);
        MapSqlImport(app);
        MapConnections(app);
        MapWorkspaceRead(app);
        MapWorkspaceSave(app);
        MapWorkspaceDelete(app);
        MapTransactionsRead(app);
        MapTransactionsWrite(app);
    }

    private static void MapDatabaseAccounts(WebApplication app)
    {
        MapDatabaseAccountRead(app);
        MapDatabaseAccountUserWrites(app);
        MapDatabaseAccountMasterPassword(app);
    }

    private static void MapDatabaseAccountRead(WebApplication app)
    {
        // Database user accounts and the master password: engine operations rather than SQL (SharpCoreDB
        // 2.3.9 manages users on both storage layouts and rotates the master password through
        // DatabaseFactory.ChangePassword). Local connections only — the gRPC contract exposes no
        // user-management RPC, so server mode answers 409 with that reason instead of pretending.
        app.MapGet("/api/database/accounts", async (
            HttpContext context,
            IDatabaseAccountService accountService,
            CancellationToken cancellationToken) =>
        {
            try
            {
                DatabaseAccountsInfo accounts = await accountService
                    .GetAccountsAsync(cancellationToken)
                    .ConfigureAwait(false);
                context.Response.Headers.CacheControl = NoStore;
                return Results.Json(accounts);
            }
            catch (InvalidOperationException exception)
            {
                return Results.Conflict(new { error = exception.Message });
            }
        });

    }

    private static void MapDatabaseAccountUserWrites(WebApplication app)
    {
        app.MapDelete("/api/database/users/{name}", async (
            string name,
            IDatabaseAccountService accountService,
            CancellationToken cancellationToken) =>
        {
            try
            {
                bool deleted = await accountService.DeleteUserAsync(name, cancellationToken).ConfigureAwait(false);
                return deleted
                    ? Results.NoContent()
                    : Results.NotFound(new { error = $"Database user '{name}' does not exist." });
            }
            catch (InvalidOperationException exception)
            {
                return Results.Conflict(new { error = exception.Message });
            }
            catch (ArgumentException exception)
            {
                return Results.BadRequest(new { error = exception.Message });
            }
        });

        app.MapPost("/api/database/users/{name}/password", async (
            string name,
            DatabaseUserPasswordChangeRequest request,
            IDatabaseAccountService accountService,
            CancellationToken cancellationToken) =>
        {
            try
            {
                bool changed = await accountService
                    .ChangeUserPasswordAsync(name, request.CurrentPassword, request.NewPassword, cancellationToken)
                    .ConfigureAwait(false);
                return changed
                    ? Results.NoContent()
                    : Results.Conflict(new { error = "The current password does not match, or the user does not exist." });
            }
            catch (InvalidOperationException exception)
            {
                return Results.Conflict(new { error = exception.Message });
            }
            catch (ArgumentException exception)
            {
                return Results.BadRequest(new { error = exception.Message });
            }
        });

    }

    private static void MapDatabaseAccountMasterPassword(WebApplication app)
    {
        // The master password, not a user's: a wrong current password leaves the database untouched, and a
        // successful rotation ends the session on purpose — SCDMS stored the old password, so reconnecting is
        // the only honest next step.
        app.MapPost("/api/database/password", async (
            MasterPasswordChangeRequest request,
            IDatabaseAccountService accountService,
            IViewerConnectionService connectionService,
            IConnectionCredentialStore credentialStore,
            CancellationToken cancellationToken) =>
        {
            try
            {
                ViewerSessionState? session = connectionService.GetCurrentSession();
                string? targetKey = ConnectionTargetKey.Build(session);

                MasterPasswordChangeOutcome outcome = await accountService
                    .ChangeMasterPasswordAsync(request.CurrentPassword, request.NewPassword, cancellationToken)
                    .ConfigureAwait(false);
                if (!outcome.Success)
                {
                    return Results.Conflict(new { error = outcome.Error ?? "The master password could not be changed." });
                }

                // ADR-0006: the vault follows the rotation, otherwise the studio would keep trying the old
                // password on the next start. The session was reopened by the account service with the new key.
                if (session is not null && targetKey is not null)
                {
                    await credentialStore
                        .StoreAsync(
                            targetKey,
                            session.Name,
                            request.NewPassword,
                            CredentialSource.Rotated,
                            revealed: true,
                            cancellationToken)
                        .ConfigureAwait(false);
                }

                return Results.Json(outcome);
            }
            catch (InvalidOperationException exception)
            {
                return Results.Conflict(new { error = exception.Message });
            }
            catch (ArgumentException exception)
            {
                return Results.BadRequest(new { error = exception.Message });
            }
        });
    }

    private static void MapDatabaseStorageConversion(WebApplication app)
    {
        // Directory ⇄ single-file conversion through the engine's logical copy (SharpCoreDB 2.3.9): schema as
        // DDL, rows as SQL, so CHECK constraints, indexes, views, procedures and the user store travel. Local
        // only — a server database is converted on the server — and the source is never modified, so this can
        // run while the session keeps using it.
        app.MapPost("/api/database/convert", async (
            DatabaseConversionRequest request,
            IDatabaseStorageConversionService conversionService,
            CancellationToken cancellationToken) =>
        {
            try
            {
                DatabaseConversionOutcome outcome = await conversionService
                    .ConvertAsync(request.TargetPath, request.TargetPassword, cancellationToken)
                    .ConfigureAwait(false);
                return outcome.Success
                    ? Results.Json(outcome)
                    : Results.Conflict(new { error = outcome.Error ?? "The database could not be converted." });
            }
            catch (InvalidOperationException exception)
            {
                return Results.Conflict(new { error = exception.Message });
            }
            catch (ArgumentException exception)
            {
                return Results.BadRequest(new { error = exception.Message });
            }
        });
    }

    private static void MapDatabaseBackups(WebApplication app)
    {
        // Backups: SharpCoreDB 2.3.11 published both halves SCDMS was waiting for — the embedded
        // DatabaseFactory.CreateBackup (issue #660) and a typed client wrapper over the server's backup
        // RPCs (issue #659). A local backup is a new database in the SCDMS backups folder; a server
        // backup lives on the server and can be restored in place, which replaces the database's files.
        app.MapGet("/api/database/backups", async (
            HttpContext context,
            IDatabaseBackupService backupService,
            CancellationToken cancellationToken) =>
        {
            try
            {
                DatabaseBackupList backups = await backupService.ListAsync(cancellationToken).ConfigureAwait(false);
                context.Response.Headers.CacheControl = NoStore;
                return Results.Json(backups);
            }
            catch (InvalidOperationException exception)
            {
                return Results.Conflict(new { error = exception.Message });
            }
        });

        app.MapPost("/api/database/backups", async (
            DatabaseBackupRequest request,
            IViewerTransactionService transactionService,
            IDatabaseBackupService backupService,
            CancellationToken cancellationToken) =>
        {
            // A backup copies what the engine sees; an open transaction belongs to another handle, so the
            // copy would silently miss it. Refuse instead of producing an ambiguous backup.
            if (transactionService.GetActiveTransaction() is not null)
            {
                return Results.Conflict(new { error = "Commit or roll back the transaction before taking a backup." });
            }

            try
            {
                DatabaseBackupOutcome outcome = await backupService
                    .CreateAsync(request, cancellationToken)
                    .ConfigureAwait(false);
                return outcome.Success
                    ? Results.Json(outcome)
                    : Results.Conflict(new { error = outcome.Error ?? "The backup could not be created." });
            }
            catch (InvalidOperationException exception)
            {
                return Results.Conflict(new { error = exception.Message });
            }
            catch (ArgumentException exception)
            {
                return Results.BadRequest(new { error = exception.Message });
            }
        });

        app.MapPost("/api/database/backups/{id}/restore", async (
            string id,
            DatabaseRestoreRequest request,
            IViewerTransactionService transactionService,
            IDatabaseBackupService backupService,
            CancellationToken cancellationToken) =>
        {
            // A restore replaces the database's files, which would silently discard an open transaction.
            if (transactionService.GetActiveTransaction() is not null)
            {
                return Results.Conflict(new { error = "Commit or roll back the transaction before restoring a backup." });
            }

            try
            {
                DatabaseRestoreOutcome outcome = await backupService
                    .RestoreAsync(request with { BackupId = id }, cancellationToken)
                    .ConfigureAwait(false);
                return outcome.Success
                    ? Results.Json(outcome)
                    : Results.Conflict(new { error = outcome.Error ?? "The backup could not be restored.", restore = outcome });
            }
            catch (InvalidOperationException exception)
            {
                return Results.Conflict(new { error = exception.Message });
            }
            catch (ArgumentException exception)
            {
                return Results.BadRequest(new { error = exception.Message });
            }
        });
    }

    private static void MapHealthAndCatalog(WebApplication app)
    {

        // Lightweight update-check endpoint consumed by the layout banner (CSP: connect-src 'self').
        app.MapGet("/api/update-check", async (IUpdateCheckService updateCheckService, CancellationToken cancellationToken) =>
        {
            var result = await updateCheckService.CheckAsync(cancellationToken: cancellationToken).ConfigureAwait(false);
            return Results.Json(result);
        });

        // Health endpoint used by container HEALTHCHECKs, orchestration (Docker Compose) and
        // .NET Aspire dashboard integration.
        app.MapGet("/health", () => Results.Text("OK"));

        // Credential-free capability contract for the current browser session. The UI uses this to gate
        // advanced actions without guessing which engine/storage/protocol features are available.
        app.MapGet("/api/session/capabilities", (HttpContext context, IStudioCapabilityService capabilityService) =>
        {
            context.Response.Headers.CacheControl = NoStore;
            return Results.Json(capabilityService.GetCurrent());
        });

        app.MapGet("/api/catalog/objects", async (
            string? q,
            HttpContext context,
            ICatalogService catalogService,
            CancellationToken cancellationToken) =>
        {
            IReadOnlyList<CatalogObjectInfo> objects = await catalogService
                .SearchAsync(q, cancellationToken)
                .ConfigureAwait(false);
            context.Response.Headers.CacheControl = NoStore;
            return Results.Json(objects);
        });

        app.MapGet("/api/catalog/inspect", async (
            string name,
            HttpContext context,
            ICatalogService catalogService,
            CancellationToken cancellationToken) =>
        {
            CatalogTableDetails? details = await catalogService
                .InspectAsync(name, cancellationToken)
                .ConfigureAwait(false);
            context.Response.Headers.CacheControl = NoStore;
            return details is null ? Results.NotFound() : Results.Json(details);
        });

        // Stored procedures are a separate route because they have no columns, keys or row locator:
        // SharpCoreDB 2.3.11 reports them through the engine's own registry (issue #658).
        app.MapGet("/api/catalog/procedure", async (
            string name,
            HttpContext context,
            ICatalogService catalogService,
            CancellationToken cancellationToken) =>
        {
            CatalogProcedureDetails? details = await catalogService
                .InspectProcedureAsync(name, cancellationToken)
                .ConfigureAwait(false);
            context.Response.Headers.CacheControl = NoStore;
            return details is null ? Results.NotFound() : Results.Json(details);
        });

        // Sequences are a separate route like procedures: SharpCoreDB 2.3.17 catalogs them with a
        // start value, an increment and the last handed-out value (issue #874).
        app.MapGet("/api/catalog/sequence", async (
            string name,
            HttpContext context,
            ICatalogService catalogService,
            CancellationToken cancellationToken) =>
        {
            CatalogSequenceDetails? details = await catalogService
                .InspectSequenceAsync(name, cancellationToken)
                .ConfigureAwait(false);
            context.Response.Headers.CacheControl = NoStore;
            return details is null ? Results.NotFound() : Results.Json(details);
        });

    }

    private static void MapDataPreview(WebApplication app)
    {
        // Bounded, read-only table preview for the Studio Data activity. Table, sort, filter and paging
        // identifiers are validated against live metadata before they are quoted into SQL; filter values
        // are bound as parameters. This endpoint never mutates data.
        app.MapGet("/api/data/table", async (
            string name,
            int? limit,
            string? orderBy,
            bool? descending,
            int? offset,
            string? filters,
            HttpContext context,
            ITableDataService tableDataService,
            CancellationToken cancellationToken) =>
        {
            try
            {
                IReadOnlyList<TableDataFilter>? parsedFilters = null;
                if (!string.IsNullOrWhiteSpace(filters))
                {
                    try
                    {
                        parsedFilters = JsonSerializer.Deserialize<List<TableDataFilter>>(
                            filters,
                            ExecutionJsonOptions);
                    }
                    catch (JsonException)
                    {
                        return Results.BadRequest(new
                        {
                            error = "filters must be a JSON array of { column, operator, value } entries."
                        });
                    }
                }

                TableDataPage? page = await tableDataService
                    .GetPageAsync(
                        name,
                        limit ?? 100,
                        orderBy,
                        descending ?? false,
                        offset ?? 0,
                        parsedFilters,
                        cancellationToken)
                    .ConfigureAwait(false);
                context.Response.Headers.CacheControl = NoStore;
                return page is null ? Results.NotFound() : Results.Json(page);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (ArgumentException exception)
            {
                return Results.BadRequest(new { error = exception.Message });
            }
            catch (InvalidOperationException exception)
            {
                return Results.Conflict(new { error = exception.Message });
            }
            catch (Exception exception)
            {
                return Results.BadRequest(new { error = exception.Message });
            }
        });

    }

    private static void MapDataChanges(WebApplication app)
    {
        // Apply a staged insert/update/delete set atomically on the active local connection. The request
        // carries row identity and original values so a concurrent writer produces a conflict, not a
        // silent overwrite. Safe Mode requires ConfirmDestructive=true.
        app.MapPost("/api/data/table/changes", async (
            string name,
            TableChangesetRequest request,
            HttpContext context,
            ITableDataEditService editService,
            CancellationToken cancellationToken) =>
        {
            try
            {
                TableChangesetResult result = await editService
                    .ApplyAsync(name, request, cancellationToken)
                    .ConfigureAwait(false);
                context.Response.Headers.CacheControl = NoStore;
                return Results.Json(result);
            }
            catch (ArgumentException exception)
            {
                return Results.BadRequest(new { error = exception.Message });
            }
            catch (InvalidOperationException exception)
            {
                return Results.Conflict(new { error = exception.Message });
            }
            catch (NotSupportedException exception)
            {
                return Results.Conflict(new { error = exception.Message });
            }
        });


    }

    private static void MapTableDesigner(WebApplication app)
    {
        // The table designer validates a design against live metadata and scripts it as CREATE TABLE plus
        // CREATE INDEX statements. Preview is read-only; create runs the script through the shared
        // execution pipeline on the active connection.
        app.MapPost("/api/schema/table/preview", async (
            TableDesignRequest request,
            HttpContext context,
            ITableDesignerService designerService,
            CancellationToken cancellationToken) =>
        {
            try
            {
                TableDesignPreview preview = await designerService
                    .PreviewAsync(request, cancellationToken)
                    .ConfigureAwait(false);
                context.Response.Headers.CacheControl = NoStore;
                return Results.Json(preview);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (InvalidOperationException exception)
            {
                return Results.Conflict(new { error = exception.Message });
            }
            catch (ArgumentException exception)
            {
                return Results.BadRequest(new { error = exception.Message });
            }
        });

        app.MapPost("/api/schema/table", async (
            TableDesignRequest request,
            HttpContext context,
            ITableDesignerService designerService,
            CancellationToken cancellationToken) =>
        {
            try
            {
                TableDesignOutcome outcome = await designerService
                    .CreateAsync(request, cancellationToken)
                    .ConfigureAwait(false);
                context.Response.Headers.CacheControl = NoStore;
                if (outcome.Success)
                {
                    return Results.Json(outcome);
                }

                return outcome.Errors.Count > 0
                    ? Results.BadRequest(new { error = outcome.Error, errors = outcome.Errors })
                    : Results.BadRequest(new { error = outcome.Error ?? "The table could not be created." });
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (SafeModeViolationException exception)
            {
                return Results.Json(
                    new { error = exception.Message, safeMode = exception.Violations },
                    statusCode: StatusCodes.Status409Conflict);
            }
            catch (InvalidOperationException exception)
            {
                return Results.Conflict(new { error = exception.Message });
            }
            catch (ArgumentException exception)
            {
                return Results.BadRequest(new { error = exception.Message });
            }
        });
    }

    private static void MapAntiforgery(WebApplication app)
    {
        // Minimal API antiforgery validation for mutating execution endpoints. The browser sends the token
        // from the page meta tag in the RequestVerificationToken header.
        app.Use(async (context, next) =>
        {
            bool requiresAntiforgery = (
                    context.Request.Path.StartsWithSegments("/api/executions")
                    || context.Request.Path.StartsWithSegments(TransactionsPath)
                    || context.Request.Path.StartsWithSegments("/api/workspace")
                    || context.Request.Path.StartsWithSegments("/api/connections")
                    || context.Request.Path.StartsWithSegments("/api/data")
                    || context.Request.Path.StartsWithSegments("/api/schema")
                    || context.Request.Path.StartsWithSegments("/api/import")
                    // Engine operations that write files or credentials: a backup, a storage conversion,
                    // a user removal and both password rotations are all POST/DELETE here.
                    || context.Request.Path.StartsWithSegments("/api/database"))
                && (HttpMethods.IsPost(context.Request.Method) || HttpMethods.IsDelete(context.Request.Method));
            if (requiresAntiforgery)
            {
                IAntiforgery antiforgery = context.RequestServices.GetRequiredService<IAntiforgery>();
                if (!await antiforgery.IsRequestValidAsync(context))
                {
                    context.Response.StatusCode = StatusCodes.Status400BadRequest;
                    await context.Response.WriteAsJsonAsync(new { error = "Invalid or missing antiforgery token." });
                    return;
                }
            }

            await next(context);
        });

    }

    private static void MapExecutionStart(WebApplication app)
    {
        // Start an asynchronous execution against the browser session's active connection.
        app.MapPost("/api/executions", (
            StartExecutionRequest request,
            HttpContext context,
            IViewerConnectionService connectionService,
            IViewerTransactionService transactionService,
            IExecutionCoordinator coordinator) =>
        {
            ViewerSessionState? session = connectionService.GetCurrentSession();
            if (session is null)
            {
                return Results.Conflict(new { error = "Connect to a database before executing SQL." });
            }

            string connectionString = session.ConnectionMode == ViewerConnectionMode.Server
                ? connectionService.BuildServerConnectionString(session)
                : connectionService.BuildLocalConnectionString(session);
            _ = transactionService.TryGetExecutionScope(out TransactionExecutionScope? transactionScope);

            try
            {
                ExecutionSnapshot snapshot = coordinator.Start(
                    request,
                    new ExecutionStartContext(
                        session.ConnectionMode,
                        connectionString,
                        session.DisplayTarget,
                        context.Session.Id,
                        transactionScope,
                        ConnectionTargetKey.Build(session),
                        session.SafeModeEnabled));
                context.Response.Headers.CacheControl = NoStore;
                return Results.Accepted($"/api/executions/{snapshot.Id}", snapshot);
            }
            catch (SafeModeViolationException exception)
            {
                return Results.Json(
                    new { error = exception.Message, safeMode = exception.Violations },
                    statusCode: StatusCodes.Status409Conflict);
            }
            catch (ArgumentException exception)
            {
                return Results.BadRequest(new { error = exception.Message });
            }
        });

    }

    private static void MapExecutionRead(WebApplication app)
    {
        app.MapGet("/api/executions/{id:guid}", (
            Guid id,
            HttpContext context,
            IExecutionCoordinator coordinator) =>
        {
            ExecutionSnapshot? snapshot = coordinator.Get(id, context.Session.Id);
            if (snapshot is null)
            {
                return Results.NotFound();
            }

            context.Response.Headers.CacheControl = NoStore;
            return Results.Json(snapshot);
        });

    }

    private static void MapExecutionEvents(WebApplication app)
    {
        app.MapGet("/api/executions/{id:guid}/events", async (
            Guid id,
            HttpContext context,
            IExecutionCoordinator coordinator) =>
        {
            ExecutionSnapshot? initial = coordinator.Get(id, context.Session.Id);
            if (initial is null)
            {
                context.Response.StatusCode = StatusCodes.Status404NotFound;
                return;
            }

            context.Response.ContentType = "text/event-stream";
            context.Response.Headers.CacheControl = NoStore;
            context.Response.Headers["X-Accel-Buffering"] = "no";

            try
            {
                while (!context.RequestAborted.IsCancellationRequested)
                {
                    ExecutionSnapshot? snapshot = coordinator.Get(id, context.Session.Id);
                    if (snapshot is null)
                    {
                        break;
                    }

                    string payload = JsonSerializer.Serialize(snapshot, ExecutionJsonOptions);
                    await context.Response.WriteAsync($"event: snapshot\ndata: {payload}\n\n", context.RequestAborted)
                        .ConfigureAwait(false);
                    await context.Response.Body.FlushAsync(context.RequestAborted).ConfigureAwait(false);

                    if (IsTerminalExecution(snapshot.Status))
                    {
                        break;
                    }

                    await Task.Delay(200, context.RequestAborted).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
            {
                // The browser closed the event stream.
            }
        });

    }

    private static void MapExecutionCancel(WebApplication app)
    {
        app.MapDelete("/api/executions/{id:guid}", (
            Guid id,
            HttpContext context,
            IExecutionCoordinator coordinator) =>
        {
            ExecutionSnapshot? snapshot = coordinator.Cancel(id, context.Session.Id);
            if (snapshot is null)
            {
                return Results.NotFound();
            }

            context.Response.Headers.CacheControl = NoStore;
            return Results.Json(snapshot);
        });

    }

    private static void MapExports(WebApplication app)
    {
        app.MapGet("/api/exports/{executionId:guid}/{statementIndex:int}", HandleExportAsync);
        // Whole-database SQL script export in a chosen dialect (ANSI, T-SQL, PostgreSQL, MySQL).
        app.MapGet("/api/exports/sql", HandleSqlExportAsync);
    }

    private static void MapSqlImport(WebApplication app)
    {
        // Runs a SQL script file against the active connection statement by statement. The browser
        // reads the file and posts its text; the script is bounded by MaxSqlImportBytes and
        // MaxSqlImportStatements, and Safe Mode requires an explicit confirmation for destructive
        // statements.
        app.MapPost("/api/import/sql", async (
            SqlImportRequest request,
            HttpContext context,
            CancellationToken cancellationToken) =>
        {
            try
            {
                ISqlScriptImportService importService =
                    context.RequestServices.GetRequiredService<ISqlScriptImportService>();
                SqlImportResult result = await importService
                    .ImportAsync(request, cancellationToken)
                    .ConfigureAwait(false);
                context.Response.Headers.CacheControl = NoStore;
                return Results.Json(result);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (InvalidOperationException exception)
            {
                return Results.Conflict(new { error = exception.Message });
            }
            catch (ArgumentException exception)
            {
                return Results.BadRequest(new { error = exception.Message });
            }
        });
    }

    private static async Task<IResult> HandleSqlExportAsync(
        string? dialect,
        string? schema,
        string? data,
        HttpContext context)
    {
        ISqlScriptExportService exportService =
            context.RequestServices.GetRequiredService<ISqlScriptExportService>();
        string dialectId;
        try
        {
            dialectId = SqlExportDialect.Parse(dialect ?? SqlExportDialect.Ansi).Id;
        }
        catch (ArgumentException exception)
        {
            return Results.BadRequest(new { error = exception.Message });
        }

        if (!TryParseQueryFlag(schema, defaultValue: true, out bool includeSchema)
            || !TryParseQueryFlag(data, defaultValue: true, out bool includeData))
        {
            return Results.BadRequest(new { error = "Use schema=true|false and data=true|false." });
        }

        if (!includeSchema && !includeData)
        {
            return Results.BadRequest(new { error = "Choose schema, data or both for the export." });
        }

        try
        {
            SpooledSqlExport export = await exportService
                .CreateAsync(
                    new SqlScriptExportRequest
                    {
                        Dialect = dialectId,
                        IncludeSchema = includeSchema,
                        IncludeData = includeData
                    },
                    context.RequestAborted)
                .ConfigureAwait(false);
            context.Response.Headers.CacheControl = NoStore;
            context.Response.Headers["X-SCDMS-Export-Dialect"] = export.Dialect;
            context.Response.Headers["X-SCDMS-Export-Rows"] = export.Rows.ToString(CultureInfo.InvariantCulture);
            context.Response.Headers["X-SCDMS-Export-Bytes"] = export.Bytes.ToString(CultureInfo.InvariantCulture);
            return Results.Stream(
                output => WriteSqlExportStreamAsync(output, export, exportService, context.RequestAborted),
                export.ContentType,
                export.FileName);
        }
        catch (ExportLimitExceededException exception)
        {
            return Results.Json(new { error = exception.Message }, statusCode: StatusCodes.Status413PayloadTooLarge);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (InvalidOperationException exception)
        {
            return Results.Conflict(new { error = exception.Message });
        }
        catch (ArgumentException exception)
        {
            return Results.BadRequest(new { error = exception.Message });
        }
    }

    private static bool TryParseQueryFlag(string? value, bool defaultValue, out bool result)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            result = defaultValue;
            return true;
        }

        if (bool.TryParse(value, out bool parsed))
        {
            result = parsed;
            return true;
        }

        result = defaultValue;
        return false;
    }

    private static async Task WriteSqlExportStreamAsync(
        Stream output,
        SpooledSqlExport export,
        ISqlScriptExportService exportService,
        CancellationToken cancellationToken)
    {
        try
        {
            await using FileStream file = new(
                export.FilePath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read,
                bufferSize: 64 * 1024,
                FileOptions.Asynchronous | FileOptions.SequentialScan);
            await file.CopyToAsync(output, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            exportService.Delete(export);
        }
    }

    private static void MapConnections(WebApplication app)
    {
        app.MapGet("/api/connections", (IStudioConnectionService connectionService) =>
        {
            IReadOnlyList<ConnectionDescriptor> connections = connectionService.List();
            return Results.Json(new
            {
                activeConnectionId = connections.FirstOrDefault(connection => connection.IsActive)?.Id,
                connections
            });
        });

        app.MapPost("/api/connections", async (
            ConnectionRequest request,
            IStudioConnectionService connectionService,
            CancellationToken cancellationToken) =>
        {
            try
            {
                ConnectionDescriptor connection = await connectionService
                    .ConnectAsync(request, cancellationToken)
                    .ConfigureAwait(false);
                return Results.Created($"/api/connections/{connection.Id}", connection);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception exception)
            {
                return Results.BadRequest(new { error = exception.Message });
            }
        });

        app.MapPost("/api/connections/{id:guid}/activate", async (
            Guid id,
            IStudioConnectionService connectionService,
            CancellationToken cancellationToken) =>
        {
            bool activated = await connectionService.ActivateAsync(id, cancellationToken).ConfigureAwait(false);
            return activated ? Results.NoContent() : Results.NotFound();
        });

        app.MapPost("/api/connections/{id:guid}/safe-mode", async (
            Guid id,
            SetSafeModeRequest request,
            IViewerConnectionService connectionService,
            CancellationToken cancellationToken) =>
        {
            bool updated = await connectionService.SetSafeModeAsync(id, request.Enabled, cancellationToken).ConfigureAwait(false);
            return updated ? Results.NoContent() : Results.NotFound();
        });

        app.MapDelete("/api/connections/{id:guid}", async (
            Guid id,
            IStudioConnectionService connectionService,
            CancellationToken cancellationToken) =>
        {
            bool removed = await connectionService.RemoveAsync(id, cancellationToken).ConfigureAwait(false);
            return removed ? Results.NoContent() : Results.NotFound();
        });

    }

    private static void MapWorkspaceRead(WebApplication app)
    {
        app.MapGet("/api/workspace", async (
            IViewerConnectionService connectionService,
            IQueryWorkspaceStore workspaceStore,
            CancellationToken cancellationToken) =>
        {
            ViewerSessionState? session = connectionService.GetCurrentSession();
            string? targetKey = ConnectionTargetKey.Build(session);
            QueryWorkspaceState workspace = await workspaceStore.LoadAsync(cancellationToken).ConfigureAwait(false);

            return Results.Json(new
            {
                targetKey,
                savedQueries = workspace.SavedQueries
                    .Where(item => WorkspaceVisibility.IsVisibleForTarget(item.TargetKey, targetKey))
                    .ToArray(),
                history = workspace.History
                    .Where(item => WorkspaceVisibility.IsVisibleForTarget(item.TargetKey, targetKey))
                    .Take(100)
                    .ToArray()
            });
        });

    }

    private static void MapWorkspaceSave(WebApplication app)
    {
        app.MapPost("/api/workspace/queries", async (
            SaveWorkspaceQueryRequest request,
            IViewerConnectionService connectionService,
            IQueryWorkspaceStore workspaceStore,
            CancellationToken cancellationToken) =>
        {
            if (string.IsNullOrWhiteSpace(request.Sql))
            {
                return Results.BadRequest(new { error = "Enter SQL before saving a query." });
            }

            ViewerSessionState? session = connectionService.GetCurrentSession();
            if (session is null)
            {
                return Results.Conflict(new { error = "Connect to a database before saving a query." });
            }

            string name;
            if (string.IsNullOrWhiteSpace(request.Name))
            {
                string trimmedSql = request.Sql.Trim();
                name = trimmedSql.Length <= 60 ? trimmedSql : trimmedSql[..60];
            }
            else
            {
                name = request.Name.Trim();
            }
            if (name.Length > 80)
            {
                name = name[..80];
            }

            string? targetKey = ConnectionTargetKey.Build(session);
            QueryWorkspaceState workspace = await workspaceStore.LoadAsync(cancellationToken).ConfigureAwait(false);
            DateTimeOffset now = DateTimeOffset.UtcNow;
            SavedQueryItem saved = new()
            {
                Id = Guid.NewGuid(),
                Name = name,
                Sql = request.Sql,
                ParametersJson = request.ParametersJson ?? string.Empty,
                ConnectionMode = session.ConnectionMode,
                TargetKey = targetKey,
                TargetDisplay = session.DisplayTarget,
                CreatedAtUtc = now,
                LastUsedUtc = now
            };

            List<SavedQueryItem> savedQueries = workspace.SavedQueries
                .Where(item => !WorkspaceVisibility.IsSameSavedQuerySlot(item, name, session.ConnectionMode, targetKey))
                .Append(saved)
                .ToList();

            await workspaceStore.SaveAsync(new QueryWorkspaceState
            {
                SavedQueries = savedQueries,
                History = workspace.History
            }, cancellationToken).ConfigureAwait(false);

            return Results.Created($"/api/workspace/queries/{saved.Id}", saved);
        });

    }

    private static void MapWorkspaceDelete(WebApplication app)
    {
        app.MapDelete("/api/workspace/queries/{id:guid}", async (
            Guid id,
            IViewerConnectionService connectionService,
            IQueryWorkspaceStore workspaceStore,
            CancellationToken cancellationToken) =>
        {
            QueryWorkspaceState workspace = await workspaceStore.LoadAsync(cancellationToken).ConfigureAwait(false);
            SavedQueryItem? saved = workspace.SavedQueries.FirstOrDefault(item => item.Id == id);
            string? targetKey = ConnectionTargetKey.Build(connectionService.GetCurrentSession());
            if (saved is null || !WorkspaceVisibility.IsVisibleForTarget(saved.TargetKey, targetKey))
            {
                return Results.NotFound();
            }

            await workspaceStore.SaveAsync(new QueryWorkspaceState
            {
                SavedQueries = workspace.SavedQueries.Where(item => item.Id != id).ToArray(),
                History = workspace.History
            }, cancellationToken).ConfigureAwait(false);

            return Results.NoContent();
        });

    }

    private static void MapTransactionsRead(WebApplication app)
    {
        app.MapGet(TransactionsPath, (
            IViewerTransactionService transactionService,
            IStudioCapabilityService capabilityService) =>
        {
            ViewerTransactionState? state = transactionService.GetActiveTransaction();
            FeatureCapability? feature = capabilityService.GetCurrent().Features
                .FirstOrDefault(item => item.Id == "sql.transactions");
            return Results.Json(new
            {
                active = state is not null,
                supported = feature?.IsOffered == true,
                reason = feature?.Reason,
                transaction = state
            });
        });

    }

    private static void MapTransactionsWrite(WebApplication app)
    {
        app.MapPost(TransactionsPath, async (
            HttpContext context,
            IViewerTransactionService transactionService,
            IStudioCapabilityService capabilityService) =>
        {
            bool supported = capabilityService.GetCurrent().Features
                .FirstOrDefault(item => item.Id == "sql.transactions")?.IsOffered == true;
            if (!supported)
            {
                return Results.Conflict(new { error = "Transactions are unavailable for this connection." });
            }

            try
            {
                ViewerTransactionState state = await transactionService
                    .BeginAsync(context.User?.Identity?.Name, context.RequestAborted)
                    .ConfigureAwait(false);
                return Results.Created(TransactionsPath, new { active = true, supported = true, transaction = state });
            }
            catch (InvalidOperationException exception)
            {
                return Results.Conflict(new { error = exception.Message });
            }
        });

        app.MapPost("/api/transactions/commit", async (
            IViewerTransactionService transactionService,
            CancellationToken cancellationToken) =>
        {
            try
            {
                await transactionService.CommitAsync(cancellationToken).ConfigureAwait(false);
                return Results.Json(new { active = false, supported = true });
            }
            catch (InvalidOperationException exception)
            {
                return Results.Conflict(new { error = exception.Message });
            }
        });

        app.MapDelete(TransactionsPath, async (
            IViewerTransactionService transactionService,
            CancellationToken cancellationToken) =>
        {
            try
            {
                await transactionService.RollbackAsync(cancellationToken).ConfigureAwait(false);
                return Results.Json(new { active = false, supported = true });
            }
            catch (InvalidOperationException exception)
            {
                return Results.Conflict(new { error = exception.Message });
            }
        });
    }

    private sealed record ExportRequest(
        ExecutionExportDescriptor Descriptor,
        ViewerConnectionMode Mode,
        string ConnectionString,
        ExportFormat Format,
        IQueryExportService ExportService,
        int TimeoutSeconds);

    private static async Task<IResult> HandleExportAsync(
        Guid executionId,
        int statementIndex,
        string? format,
        HttpContext context)
    {
        if (!Enum.TryParse(format, ignoreCase: true, out ExportFormat exportFormat)
            || !Enum.IsDefined(exportFormat))
        {
            return Results.BadRequest(new { error = "Use format=csv or format=json." });
        }

        (ExportRequest? request, IResult? failure) = ResolveExportRequest(executionId, statementIndex, exportFormat, context);
        if (failure is not null)
        {
            return failure;
        }

        try
        {
            return await StreamExportAsync(request!, context).ConfigureAwait(false);
        }
        catch (ExportLimitExceededException exception)
        {
            return Results.Json(new { error = exception.Message }, statusCode: StatusCodes.Status413PayloadTooLarge);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception)
        {
            return Results.BadRequest(new { error = exception.Message });
        }
    }

    private static (ExportRequest? Request, IResult? Failure) ResolveExportRequest(
        Guid executionId,
        int statementIndex,
        ExportFormat exportFormat,
        HttpContext context)
    {
        IExecutionCoordinator coordinator = context.RequestServices.GetRequiredService<IExecutionCoordinator>();
        IViewerConnectionService connectionService = context.RequestServices.GetRequiredService<IViewerConnectionService>();
        IViewerTransactionService transactionService = context.RequestServices.GetRequiredService<IViewerTransactionService>();
        IQueryExportService exportService = context.RequestServices.GetRequiredService<IQueryExportService>();
        IOptions<ScdmsOptions> options = context.RequestServices.GetRequiredService<IOptions<ScdmsOptions>>();

        ViewerSessionState? session = connectionService.GetCurrentSession();
        if (session is null)
        {
            return (null, Results.Conflict(new { error = "Connect to a database before exporting." }));
        }

        ExecutionExportDescriptor? descriptor = coordinator.GetExport(executionId, context.Session.Id, statementIndex);
        if (descriptor is null)
        {
            return (null, Results.NotFound());
        }

        if (!string.Equals(descriptor.TargetKey, ConnectionTargetKey.Build(session), StringComparison.Ordinal))
        {
            return (null, Results.Conflict(new { error = "Switch back to the execution's connection before exporting." }));
        }

        if (transactionService.GetActiveTransaction() is not null)
        {
            return (null, Results.Conflict(new { error = "Commit or roll back the transaction before exporting." }));
        }

        string connectionString = descriptor.ConnectionMode == ViewerConnectionMode.Server
            ? connectionService.BuildServerConnectionString(session)
            : connectionService.BuildLocalConnectionString(session);
        return (
            new ExportRequest(
                descriptor,
                descriptor.ConnectionMode,
                connectionString,
                exportFormat,
                exportService,
                Math.Max(1, options.Value.QueryTimeoutSeconds)),
            null);
    }

    private static async Task<IResult> StreamExportAsync(ExportRequest request, HttpContext context)
    {
        SpooledExport export = await request.ExportService.CreateAsync(
            new ExportSource
            {
                Sql = request.Descriptor.Sql,
                Parameters = request.Descriptor.Parameters,
                ConnectionMode = request.Mode,
                ConnectionString = request.ConnectionString,
                TimeoutSeconds = request.TimeoutSeconds
            },
            request.Format,
            context.RequestAborted).ConfigureAwait(false);

        context.Response.Headers.CacheControl = NoStore;
        context.Response.Headers["X-SCDMS-Export-Rows"] = export.Rows.ToString(CultureInfo.InvariantCulture);
        context.Response.Headers["X-SCDMS-Export-Bytes"] = export.Bytes.ToString(CultureInfo.InvariantCulture);
        return Results.Stream(
            output => WriteExportStreamAsync(output, export, request.ExportService, context.RequestAborted),
            export.ContentType,
            export.FileName);
    }

    private static async Task WriteExportStreamAsync(
        Stream output,
        SpooledExport export,
        IQueryExportService exportService,
        CancellationToken cancellationToken)
    {
        try
        {
            await using FileStream file = new(
                export.FilePath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read,
                bufferSize: 64 * 1024,
                FileOptions.Asynchronous | FileOptions.SequentialScan);
            await file.CopyToAsync(output, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            exportService.Delete(export);
        }
    }

    private static bool IsTerminalExecution(ExecutionLifecycle status) =>
        status is ExecutionLifecycle.Succeeded or ExecutionLifecycle.Failed or ExecutionLifecycle.Cancelled;
}
