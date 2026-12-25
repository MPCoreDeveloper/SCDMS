using System.ComponentModel;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using Scdms.Models;
using Scdms.Services;

namespace Scdms.Mcp;

/// <summary>
/// MCP tools that expose the active SCDMS database connection to AI agents. Each tool resolves its
/// services from a dedicated DI scope, so it works for both the stdio server and the HTTP endpoint
/// independently of the browser session. Safety: read-only by default, capability-honest, no secrets.
/// </summary>
[McpServerToolType]
public sealed class ScdmsMcpTools
{
    private const string OwnerKey = "scdms-mcp";
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    private readonly IServiceProvider _services;
    private readonly McpOptions _mcp;
    private readonly McpResourceSubscriptionRegistry _subscriptions;
    private readonly ILogger<ScdmsMcpTools> _logger;

    public ScdmsMcpTools(
        IServiceProvider services,
        IOptions<McpOptions> mcpOptions,
        McpResourceSubscriptionRegistry subscriptions,
        ILogger<ScdmsMcpTools> logger)
    {
        ArgumentNullException.ThrowIfNull(mcpOptions);
        _services = services;
        _mcp = mcpOptions.Value;
        _subscriptions = subscriptions;
        _logger = logger;
    }

    [McpServerTool(Name = "list_connections"), Description("Lists the open database connections with credential-free target information.")]
    public string ListConnections()
    {
        using IServiceScope scope = _services.CreateScope();
        IStudioConnectionService studio = scope.ServiceProvider.GetRequiredService<IStudioConnectionService>();
        return Serialize(studio.List());
    }

    [McpServerTool(Name = "get_active_database"), Description("Returns the active MCP database target, connection mode and safety flags.")]
    public string GetActiveDatabase()
    {
        using IServiceScope scope = _services.CreateScope();
        IViewerConnectionService connections = scope.ServiceProvider.GetRequiredService<IViewerConnectionService>();
        ViewerSessionState? session = connections.GetCurrentSession();
        return session is null
            ? Serialize(new { connected = false, error = "No active MCP database connection." })
            : Serialize(new
            {
                connected = true,
                mode = session.ConnectionMode.ToString(),
                target = session.DisplayTarget,
                storageMode = session.LocalStorageMode.ToString(),
                readOnly = _mcp.ReadOnly,
                safeMode = session.SafeModeEnabled
            });
    }

    [McpServerTool(Name = "list_tables"), Description("Lists tables, views, stored procedures and sequences in the active database, optionally filtered by name. Each item is tagged kind=table, kind=view, kind=procedure or kind=sequence.")]
    public async Task<string> ListTablesAsync([Description("Optional case-insensitive name filter.")] string? filter = null)
    {
        using IServiceScope scope = _services.CreateScope();
        ICatalogService catalog = scope.ServiceProvider.GetRequiredService<ICatalogService>();
        IReadOnlyList<CatalogObjectInfo> objects = await catalog.SearchAsync(filter).ConfigureAwait(false);
        return Serialize(new { count = objects.Count, objects });
    }

    [McpServerTool(Name = "describe_schema"), Description("Returns columns (including computed and GENERATED AS IDENTITY columns, SharpCoreDB 2.3.17), keys, constraints (including foreign keys and CHECK constraints with their referenced table/columns and referential actions), indexes and DDL for one table or view. Set includeDdl=true to build the CREATE script. DDL is reliable when the engine scripts the object (SharpCoreDB 2.3.7+); otherwise the response says ddlIsApproximate=true. For a view, isMaterialized reports whether it was declared CREATE MATERIALIZED VIEW (a declared flag: no cached results, no REFRESH).")]
    public async Task<string> DescribeSchemaAsync(
        [Description("The table or view name.")] string table,
        [Description("Whether to include the CREATE script (default true).")] bool includeDdl = true)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(table);
        using IServiceScope scope = _services.CreateScope();
        ICatalogService catalog = scope.ServiceProvider.GetRequiredService<ICatalogService>();
        CatalogTableDetails? details = await catalog.InspectAsync(table).ConfigureAwait(false);
        if (details is null)
        {
            return Serialize(new { error = $"Table or view '{table}' was not found." });
        }

        return Serialize(includeDdl ? details : details with { Ddl = string.Empty });
    }

    [McpServerTool(Name = "list_database_users"), Description("Lists the SharpCoreDB database user accounts of the active local connection (names only, never a credential). A server connection reports that the gRPC contract exposes no user-management RPC.")]
    public async Task<string> ListDatabaseUsersAsync()
    {
        using IServiceScope scope = _services.CreateScope();
        IDatabaseAccountService accounts = scope.ServiceProvider.GetRequiredService<IDatabaseAccountService>();
        try
        {
            DatabaseAccountsInfo info = await accounts.GetAccountsAsync().ConfigureAwait(false);
            return Serialize(info);
        }
        catch (InvalidOperationException exception)
        {
            return Serialize(new { error = exception.Message });
        }
    }

    [McpServerTool(Name = "list_procedures"), Description("Lists the stored procedures of the active database with their declared parameters, body and CREATE PROCEDURE script (SharpCoreDB 2.3.11 publishes them through the engine's own registry). Optionally filtered by name.")]
    public async Task<string> ListProceduresAsync([Description("Optional case-insensitive name filter.")] string? filter = null)
    {
        using IServiceScope scope = _services.CreateScope();
        IMetadataService metadata = scope.ServiceProvider.GetRequiredService<IMetadataService>();
        try
        {
            IReadOnlyList<ProcedureMetadata> procedures = await metadata.GetProceduresAsync().ConfigureAwait(false);
            string? normalized = string.IsNullOrWhiteSpace(filter) ? null : filter.Trim();
            var items = procedures
                .Where(procedure => normalized is null
                    || procedure.Name.Contains(normalized, StringComparison.OrdinalIgnoreCase))
                .Select(procedure => new
                {
                    name = procedure.Name,
                    parameters = procedure.Parameters,
                    body = procedure.Body,
                    ddl = procedure.Ddl
                })
                .ToArray();
            return Serialize(new { count = items.Length, procedures = items });
        }
        catch (InvalidOperationException exception)
        {
            return Serialize(new { error = exception.Message });
        }
    }

    [McpServerTool(Name = "list_sequences"), Description("Lists the sequences of the active database with their schema, start value, increment and last handed-out value (SharpCoreDB 2.3.17 publishes them through IMetadataProvider.GetSequences and the gRPC GetSchema sequences field). Optionally filtered by name.")]
    public async Task<string> ListSequencesAsync([Description("Optional case-insensitive name filter.")] string? filter = null)
    {
        using IServiceScope scope = _services.CreateScope();
        IMetadataService metadata = scope.ServiceProvider.GetRequiredService<IMetadataService>();
        try
        {
            IReadOnlyList<SequenceMetadata> sequences = await metadata.GetSequencesAsync().ConfigureAwait(false);
            string? normalized = string.IsNullOrWhiteSpace(filter) ? null : filter.Trim();
            var items = sequences
                .Where(sequence => normalized is null
                    || sequence.Name.Contains(normalized, StringComparison.OrdinalIgnoreCase))
                .Select(sequence => new
                {
                    name = sequence.Name,
                    schema = sequence.Schema,
                    localName = sequence.LocalName,
                    startWith = sequence.StartWith,
                    incrementBy = sequence.IncrementBy,
                    currentValue = sequence.CurrentValue
                })
                .ToArray();
            return Serialize(new { count = items.Length, sequences = items });
        }
        catch (InvalidOperationException exception)
        {
            return Serialize(new { error = exception.Message });
        }
    }

    [McpServerTool(Name = "list_schemas"), Description("Lists the schemas of the active database: public, the engine's own schemas and every schema a table or sequence name implies (SharpCoreDB 2.3.17 publishes them through IMetadataProvider.GetSchemas and the gRPC GetSchema schemas field).")]
    public async Task<string> ListSchemasAsync()
    {
        using IServiceScope scope = _services.CreateScope();
        IMetadataService metadata = scope.ServiceProvider.GetRequiredService<IMetadataService>();
        try
        {
            IReadOnlyList<string> schemas = await metadata.GetSchemasAsync().ConfigureAwait(false);
            return Serialize(new { count = schemas.Count, schemas });
        }
        catch (InvalidOperationException exception)
        {
            return Serialize(new { error = exception.Message });
        }
    }

    [McpServerTool(Name = "list_backups"), Description("Lists the backups of the active connection (a local SCDMS backup folder or the server's own backups) plus whether this connection may create or restore one.")]
    public async Task<string> ListBackupsAsync()
    {
        using IServiceScope scope = _services.CreateScope();
        IDatabaseBackupService backups = scope.ServiceProvider.GetRequiredService<IDatabaseBackupService>();
        try
        {
            DatabaseBackupList list = await backups.ListAsync().ConfigureAwait(false);
            return Serialize(list);
        }
        catch (InvalidOperationException exception)
        {
            return Serialize(new { error = exception.Message });
        }
    }

    [McpServerTool(Name = "create_backup"), Description("Creates a backup of the active database. A local connection uses targetPath (optional: the SCDMS Backups folder) and mode logicalCopy|snapshot; a server connection uses kind full|incremental|differential plus an optional baseId (a differential requires a full backup). Does not modify the live database.")]
    public async Task<string> CreateBackupAsync(
        [Description("Local only: where the backup database goes. Omit to use the SCDMS Backups folder (single-file .scdb).")] string? targetPath = null,
        [Description("Local only: master password for the backup; omit to reuse the connection's password so the backup opens the same way.")] string? targetPassword = null,
        [Description("Local only: logicalCopy (default) or snapshot.")] string mode = "logicalCopy",
        [Description("Server only: full (default), incremental or differential.")] string kind = "full",
        [Description("Server only: the backup a delta is measured against. An incremental defaults to the newest backup; a differential requires a full backup.")] string? baseId = null)
    {
        if (!TryParseEnum(mode, DatabaseBackupMode.LogicalCopy, out DatabaseBackupMode backupMode))
        {
            return Serialize(new { error = $"'{mode}' is not a backup mode; use logicalCopy or snapshot." });
        }

        if (!TryParseEnum(kind, DatabaseBackupKind.Full, out DatabaseBackupKind backupKind))
        {
            return Serialize(new { error = $"'{kind}' is not a backup kind; use full, incremental or differential." });
        }

        using IServiceScope scope = _services.CreateScope();
        IDatabaseBackupService backups = scope.ServiceProvider.GetRequiredService<IDatabaseBackupService>();
        try
        {
            DatabaseBackupOutcome outcome = await backups
                .CreateAsync(new DatabaseBackupRequest
                {
                    TargetPath = targetPath,
                    TargetPassword = targetPassword,
                    Mode = backupMode,
                    Kind = backupKind,
                    BaseId = baseId
                })
                .ConfigureAwait(false);
            return Serialize(outcome);
        }
        catch (Exception exception) when (exception is InvalidOperationException or ArgumentException)
        {
            return Serialize(new { error = exception.Message });
        }
    }

    [McpServerTool(Name = "restore_backup"), Description("Restores a server backup in place. Destructive: it replaces the database's files, so it requires confirmDestructive and is refused while the MCP server is read-only. The server validates the restored database and rolls the restore back when validation fails.")]
    public async Task<string> RestoreBackupAsync(
        [Description("The backup id from list_backups.")] string backupId,
        [Description("Set true to confirm the destructive restore.")] bool confirmDestructive = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(backupId);
        if (_mcp.ReadOnly)
        {
            return Serialize(new
            {
                error = "The MCP server is read-only (SCDMS:Mcp:ReadOnly=true), so a destructive restore is refused."
            });
        }

        using IServiceScope scope = _services.CreateScope();
        IDatabaseBackupService backups = scope.ServiceProvider.GetRequiredService<IDatabaseBackupService>();
        try
        {
            DatabaseRestoreOutcome outcome = await backups
                .RestoreAsync(new DatabaseRestoreRequest
                {
                    BackupId = backupId,
                    ConfirmDestructive = confirmDestructive
                })
                .ConfigureAwait(false);
            return Serialize(outcome);
        }
        catch (Exception exception) when (exception is InvalidOperationException or ArgumentException)
        {
            return Serialize(new { error = exception.Message });
        }
    }

    private static bool TryParseEnum<TEnum>(string? value, TEnum fallback, out TEnum parsed)
        where TEnum : struct, Enum
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            parsed = fallback;
            return true;
        }

        return Enum.TryParse(value.Trim(), ignoreCase: true, out parsed) && Enum.IsDefined(parsed);
    }

    [McpServerTool(Name = "validate_sql"), Description("Parses SQL and reports destructive/read-only classification WITHOUT executing it.")]
    public string ValidateSql([Description("One or more SQL statements separated by semicolons.")] string sql)
    {
        ArgumentNullException.ThrowIfNull(sql);
        IReadOnlyList<SqlStatement> statements = SqlStatementParser.ParseBatch(sql);
        if (statements.Count == 0)
        {
            return Serialize(new { valid = false, error = "No executable SQL statements." });
        }

        return Serialize(new
        {
            valid = true,
            statements = statements.Select((statement, index) => new
            {
                index = index + 1,
                sql = statement.ExecutableSql,
                readOnly = IsReadOnly(statement.ExecutableSql),
                destructiveReason = SqlSafetyClassifier.GetDestructiveReason(statement.ExecutableSql)
            })
        });
    }

    [McpServerTool(Name = "execute_readonly_query"), Description("Executes read-only SQL (SELECT/VALUES/EXPLAIN/PRAGMA) and returns typed result rows (bounded by SCDMS:ResultRowLimit).")]
    public Task<string> ExecuteReadonlyQueryAsync(
        [Description("Read-only SQL statements.")] string sql,
        McpServer server)
    {
        ArgumentNullException.ThrowIfNull(sql);
        IReadOnlyList<SqlStatement> statements = SqlStatementParser.ParseBatch(sql);
        if (statements.Count == 0)
        {
            return Task.FromResult(Serialize(new { error = "No executable SQL statements." }));
        }

        if (!statements.All(statement => IsReadOnly(statement.ExecutableSql)))
        {
            return Task.FromResult(Serialize(new
            {
                error = "execute_readonly_query only accepts read-only statements (SELECT/VALUES/EXPLAIN/PRAGMA). Use execute_write_query for data or schema changes."
            }));
        }

        return RunAsync(sql, parametersJson: null, confirmDestructive: false, server, mayChangeSchema: false);
    }

    [McpServerTool(Name = "execute_write_query"), Description("Executes INSERT/UPDATE/DELETE/DDL. Disabled when the MCP server runs in read-only mode (default).")]
    public Task<string> ExecuteWriteQueryAsync(
        [Description("SQL statements to execute.")] string sql,
        McpServer server,
        [Description("Set true to confirm destructive statements (DROP/TRUNCATE/ALTER or UPDATE/DELETE without WHERE).")] bool confirmDestructive = false)
    {
        ArgumentNullException.ThrowIfNull(sql);
        if (_mcp.ReadOnly)
        {
            return Task.FromResult(Serialize(new
            {
                error = "The MCP server is read-only (SCDMS:Mcp:ReadOnly=true). Start it with read-write enabled to allow writes."
            }));
        }

        return RunAsync(sql, parametersJson: null, confirmDestructive, server, mayChangeSchema: true);
    }

    [McpServerTool(Name = "save_query"), Description("Saves a SQL query to the workspace so it appears in scdms://queries/saved. Does not execute it.")]
    public async Task<string> SaveQueryAsync(
        [Description("The SQL text to save.")] string sql,
        [Description("Optional friendly name; derived from the SQL when omitted.")] string? name = null,
        McpServer? server = null)
    {
        ArgumentNullException.ThrowIfNull(sql);
        if (string.IsNullOrWhiteSpace(sql))
        {
            return Serialize(new { error = "Enter SQL before saving a query." });
        }

        using IServiceScope scope = _services.CreateScope();
        IViewerConnectionService connections = scope.ServiceProvider.GetRequiredService<IViewerConnectionService>();
        IQueryWorkspaceStore store = scope.ServiceProvider.GetRequiredService<IQueryWorkspaceStore>();
        ViewerSessionState? session = connections.GetCurrentSession();
        if (session is null)
        {
            return Serialize(new { error = "No active MCP database connection." });
        }

        string trimmedSql = sql.Trim();
        string fallbackName = trimmedSql.Length <= 60 ? trimmedSql : trimmedSql[..60];
        string queryName = string.IsNullOrWhiteSpace(name) ? fallbackName : name.Trim();
        if (queryName.Length > 80)
        {
            queryName = queryName[..80];
        }

        string? targetKey = ConnectionTargetKey.Build(session);
        QueryWorkspaceState workspace = await store.LoadAsync().ConfigureAwait(false);
        DateTimeOffset now = DateTimeOffset.UtcNow;
        SavedQueryItem saved = new()
        {
            Id = Guid.NewGuid(),
            Name = queryName,
            Sql = sql,
            ConnectionMode = session.ConnectionMode,
            TargetKey = targetKey,
            TargetDisplay = session.DisplayTarget,
            CreatedAtUtc = now,
            LastUsedUtc = now
        };

        List<SavedQueryItem> savedQueries = workspace.SavedQueries
            .Where(item => !WorkspaceVisibility.IsSameSavedQuerySlot(item, queryName, session.ConnectionMode, targetKey))
            .Append(saved)
            .ToList();

        await SaveSavedQueriesAsync(store, workspace, savedQueries).ConfigureAwait(false);

        if (server is not null)
        {
            await NotifyChangedAsync(server, [McpResourceUris.SavedQueries]).ConfigureAwait(false);
        }

        return Serialize(saved);
    }

    [McpServerTool(Name = "delete_saved_query"), Description("Deletes a saved query (by id) from the workspace. Does not touch database data.")]
    public async Task<string> DeleteSavedQueryAsync(
        [Description("The saved-query id returned by save_query or listed in scdms://queries/saved.")] string id,
        McpServer? server = null)
    {
        ArgumentNullException.ThrowIfNull(id);
        if (!Guid.TryParse(id, out Guid queryId))
        {
            return Serialize(new { error = $"'{id}' is not a valid saved-query id." });
        }

        using IServiceScope scope = _services.CreateScope();
        (SavedQueryItem? saved, QueryWorkspaceState workspace, IQueryWorkspaceStore store) =
            await LoadSavedQueryAsync(scope, queryId).ConfigureAwait(false);
        if (saved is null)
        {
            return Serialize(new { error = $"Saved query '{id}' was not found for the active target." });
        }

        await SaveSavedQueriesAsync(store, workspace, [.. workspace.SavedQueries.Where(item => item.Id != queryId)])
            .ConfigureAwait(false);

        if (server is not null)
        {
            await NotifyChangedAsync(server, [McpResourceUris.SavedQueries]).ConfigureAwait(false);
        }

        return Serialize(new { deleted = queryId });
    }

    [McpServerTool(Name = "run_saved_query"), Description("Executes a saved query by id. Read-only mode blocks write statements; destructive statements need confirmDestructive.")]
    public async Task<string> RunSavedQueryAsync(
        [Description("The saved-query id (Guid) returned by save_query or scdms://queries/saved.")] string id,
        McpServer server,
        [Description("Set true to confirm destructive statements contained in the saved query.")] bool confirmDestructive = false)
    {
        ArgumentNullException.ThrowIfNull(id);
        if (!Guid.TryParse(id, out Guid queryId))
        {
            return Serialize(new { error = $"'{id}' is not a valid saved-query id." });
        }

        using IServiceScope scope = _services.CreateScope();
        (SavedQueryItem? saved, _, _) = await LoadSavedQueryAsync(scope, queryId).ConfigureAwait(false);
        if (saved is null)
        {
            return Serialize(new { error = $"Saved query '{id}' was not found for the active target." });
        }
        IReadOnlyList<SqlStatement> statements = SqlStatementParser.ParseBatch(saved.Sql);
        if (statements.Count == 0)
        {
            return Serialize(new { error = "The saved query contains no executable SQL statements." });
        }

        bool readOnlySql = statements.All(statement => IsReadOnly(statement.ExecutableSql));
        if (!readOnlySql && _mcp.ReadOnly)
        {
            return Serialize(new
            {
                error = "The saved query contains write statements and the MCP server is read-only (SCDMS:Mcp:ReadOnly=true)."
            });
        }

        return await RunAsync(saved.Sql, parametersJson: null, confirmDestructive, server, mayChangeSchema: !readOnlySql).ConfigureAwait(false);
    }

    [McpServerTool(Name = "export_result"), Description("Executes one read-only statement and spools the result to a CSV or JSON file (bounded by the export row/size limits). Returns the file path.")]
    public async Task<string> ExportResultAsync(
        [Description("A single read-only SQL statement (SELECT/VALUES/EXPLAIN/PRAGMA).")] string sql,
        [Description("Export format: 'csv' or 'json' (default csv).")] string format = "csv")
    {
        ArgumentNullException.ThrowIfNull(sql);
        IReadOnlyList<SqlStatement> statements = SqlStatementParser.ParseBatch(sql);
        if (statements.Count != 1)
        {
            return Serialize(new { error = "export_result requires exactly one read-only statement." });
        }

        string statementSql = statements[0].ExecutableSql;
        if (!IsReadOnly(statementSql))
        {
            return Serialize(new { error = "export_result only accepts a read-only statement (SELECT/VALUES/EXPLAIN/PRAGMA)." });
        }

        ExportFormat exportFormat = string.Equals(format, "json", StringComparison.OrdinalIgnoreCase)
            ? ExportFormat.Json
            : ExportFormat.Csv;

        using IServiceScope scope = _services.CreateScope();
        IViewerConnectionService connections = scope.ServiceProvider.GetRequiredService<IViewerConnectionService>();
        IQueryExportService exporter = scope.ServiceProvider.GetRequiredService<IQueryExportService>();
        ScdmsOptions options = scope.ServiceProvider.GetRequiredService<IOptions<ScdmsOptions>>().Value;
        ViewerSessionState? session = connections.GetCurrentSession();
        if (session is null)
        {
            return Serialize(new { error = "No active MCP database connection." });
        }

        ExportSource source = new()
        {
            Sql = statementSql,
            Parameters = new Dictionary<string, object?>(StringComparer.Ordinal),
            ConnectionMode = session.ConnectionMode,
            ConnectionString = session.ConnectionMode == ViewerConnectionMode.Server
                ? connections.BuildServerConnectionString(session)
                : connections.BuildLocalConnectionString(session),
            TimeoutSeconds = options.QueryTimeoutSeconds
        };

        try
        {
            SpooledExport export = await exporter.CreateAsync(source, exportFormat).ConfigureAwait(false);
            return Serialize(new
            {
                format = exportFormat.ToString().ToLowerInvariant(),
                file = export.FilePath,
                fileName = export.FileName,
                rows = export.Rows,
                bytes = export.Bytes
            });
        }
        catch (ExportLimitExceededException exception)
        {
            return Serialize(new { error = exception.Message });
        }
    }

    private async Task<string> RunAsync(
        string sql,
        string? parametersJson,
        bool confirmDestructive,
        McpServer server,
        bool mayChangeSchema)
    {
        using IServiceScope scope = _services.CreateScope();
        IViewerConnectionService connections = scope.ServiceProvider.GetRequiredService<IViewerConnectionService>();
        IExecutionCoordinator coordinator = scope.ServiceProvider.GetRequiredService<IExecutionCoordinator>();
        ScdmsOptions options = scope.ServiceProvider.GetRequiredService<IOptions<ScdmsOptions>>().Value;

        ViewerSessionState? session = connections.GetCurrentSession();
        if (session is null)
        {
            return Serialize(new
            {
                error = "No active MCP database connection. Configure SCDMS:DefaultServerHost (server mode) or SCDMS:DefaultDatabasePath (local mode)."
            });
        }

        string connectionString = session.ConnectionMode == ViewerConnectionMode.Server
            ? connections.BuildServerConnectionString(session)
            : connections.BuildLocalConnectionString(session);

        ExecutionStartContext context = new(
            session.ConnectionMode,
            connectionString,
            session.DisplayTarget,
            OwnerKey,
            Transaction: null,
            TargetKey: ConnectionTargetKey.Build(session),
            SafeModeEnabled: session.SafeModeEnabled);
        StartExecutionRequest request = new()
        {
            Sql = sql,
            ParametersJson = parametersJson,
            ConfirmDestructive = confirmDestructive
        };

        ExecutionSnapshot snapshot;
        try
        {
            snapshot = coordinator.Start(request, context);
        }
        catch (Exception exception) when (exception is SafeModeViolationException or ArgumentException or InvalidOperationException)
        {
            return Serialize(new { error = exception.Message });
        }

        DateTimeOffset deadline = DateTimeOffset.UtcNow.AddSeconds(Math.Max(1, options.QueryTimeoutSeconds) + 10);
        while (snapshot.Status is ExecutionLifecycle.Queued or ExecutionLifecycle.Running or ExecutionLifecycle.Cancelling
               && DateTimeOffset.UtcNow < deadline)
        {
            await Task.Delay(50).ConfigureAwait(false);
            snapshot = coordinator.Get(snapshot.Id, OwnerKey) ?? snapshot;
        }

        await NotifyAfterExecutionAsync(server, snapshot, mayChangeSchema).ConfigureAwait(false);
        return Serialize(snapshot);
    }

    /// <summary>
    /// Pushes <c>notifications/resources/updated</c> for the resources that changed, but only for URIs
    /// the client actually subscribed to (MCP requires servers not to send unsolicited resource updates).
    /// </summary>
    private async Task NotifyAfterExecutionAsync(McpServer server, ExecutionSnapshot snapshot, bool mayChangeSchema)
    {
        if (snapshot.Status is not (ExecutionLifecycle.Succeeded
            or ExecutionLifecycle.Failed
            or ExecutionLifecycle.Cancelled))
        {
            return;
        }

        List<string> changed = [McpResourceUris.History];
        if (mayChangeSchema && snapshot.Status is ExecutionLifecycle.Succeeded)
        {
            changed.Add(McpResourceUris.Schema);
        }

        await NotifyChangedAsync(server, changed).ConfigureAwait(false);
    }

    /// <summary>
    /// Pushes updates for <paramref name="changedUris"/> to classic subscribers (on the caller's session)
    /// and to any active <c>subscriptions/listen</c> streams (2026-07-28 clients).
    /// </summary>
    private async Task NotifyChangedAsync(McpServer server, IReadOnlyList<string> changedUris)
    {
        foreach (string changedUri in changedUris)
        {
            foreach (string subscribed in _subscriptions.GetMatchingSubscriptions(changedUri))
            {
                await SendResourceUpdatedAsync(server, subscribed).ConfigureAwait(false);
            }
        }

        _subscriptions.PublishToListeners(changedUris);
    }

    private async Task SendResourceUpdatedAsync(McpServer server, string uri)
    {
        try
        {
            await server.SendNotificationAsync(
                NotificationMethods.ResourceUpdatedNotification,
                new ResourceUpdatedNotificationParams { Uri = uri }).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // Delivery is best-effort: a disconnected client must never fail the query that triggered it.
            _logger.LogDebug(exception, "Failed to send a resource-updated notification for {Uri}.", uri);
        }
    }

    private static async Task<(SavedQueryItem? Saved, QueryWorkspaceState Workspace, IQueryWorkspaceStore Store)> LoadSavedQueryAsync(
        IServiceScope scope,
        Guid queryId)
    {
        IServiceProvider services = scope.ServiceProvider;
        IViewerConnectionService connections = services.GetRequiredService<IViewerConnectionService>();
        IQueryWorkspaceStore store = services.GetRequiredService<IQueryWorkspaceStore>();
        string? targetKey = ConnectionTargetKey.Build(connections.GetCurrentSession());
        QueryWorkspaceState workspace = await store.LoadAsync().ConfigureAwait(false);
        return (WorkspaceVisibility.FindVisibleSavedQuery(workspace, queryId, targetKey), workspace, store);
    }

    private static Task SaveSavedQueriesAsync(
        IQueryWorkspaceStore store,
        QueryWorkspaceState workspace,
        IReadOnlyList<SavedQueryItem> savedQueries) =>
        store.SaveAsync(new QueryWorkspaceState
        {
            SavedQueries = savedQueries,
            History = workspace.History
        });

    private static bool IsReadOnly(string sql)
    {
        if (SqlSafetyClassifier.GetDestructiveReason(sql) is not null)
        {
            return false;
        }

        string keyword = FirstKeyword(sql);
        return keyword is "SELECT" or "VALUES" or "EXPLAIN" or "PRAGMA";
    }

    private static string FirstKeyword(string sql)
    {
        ReadOnlySpan<char> trimmed = sql.AsSpan().TrimStart();
        int length = 0;
        while (length < trimmed.Length && char.IsLetter(trimmed[length]))
        {
            length++;
        }

        return trimmed[..length].ToString().ToUpperInvariant();
    }

    private static string Serialize<T>(T value) => JsonSerializer.Serialize(value, JsonOptions);
}
