using System.ComponentModel;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using Scdms.Models;
using Scdms.Services;

namespace Scdms.Mcp;

/// <summary>
/// Read-only MCP resources that expose the active connection, live schema and workspace as browsable
/// context for agents. All resource contents are credential-free and resolved per request from a DI
/// scope, so they work for both the stdio and HTTP transports.
/// </summary>
[McpServerResourceType]
public sealed class McpResources
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    private readonly IServiceProvider _services;

    public McpResources(IServiceProvider services) => _services = services;

    [McpServerResource(UriTemplate = McpResourceUris.Connection, Name = "Active connection", MimeType = "application/json")]
    [Description("The active MCP database target, mode and read-only/safe-mode flags (no credentials).")]
    public string Connection()
    {
        using IServiceScope scope = _services.CreateScope();
        IViewerConnectionService connections = scope.ServiceProvider.GetRequiredService<IViewerConnectionService>();
        McpOptions mcp = scope.ServiceProvider.GetRequiredService<IOptions<McpOptions>>().Value;
        ViewerSessionState? session = connections.GetCurrentSession();
        if (session is null)
        {
            return JsonSerializer.Serialize(new { connected = false }, JsonOptions);
        }

        return JsonSerializer.Serialize(new
        {
            connected = true,
            mode = session.ConnectionMode.ToString(),
            target = session.DisplayTarget,
            storageMode = session.LocalStorageMode.ToString(),
            readOnly = mcp.ReadOnly,
            safeMode = session.SafeModeEnabled
        }, JsonOptions);
    }

    [McpServerResource(UriTemplate = McpResourceUris.Accounts, Name = "Database accounts", MimeType = "application/json")]
    [Description("The database user names of the active local connection plus whether the master password can be rotated (SharpCoreDB 2.3.9 persists the user store on both storage layouts). Names only, never a credential; a server connection returns an error payload because the gRPC contract exposes no user-management RPC.")]
    public async Task<string> Accounts()
    {
        using IServiceScope scope = _services.CreateScope();
        IDatabaseAccountService accounts = scope.ServiceProvider.GetRequiredService<IDatabaseAccountService>();
        try
        {
            DatabaseAccountsInfo info = await accounts.GetAccountsAsync().ConfigureAwait(false);
            return JsonSerializer.Serialize(info, JsonOptions);
        }
        catch (InvalidOperationException exception)
        {
            return ErrorPayload(exception.Message);
        }
    }

    [McpServerResource(UriTemplate = McpResourceUris.Schema, Name = "Database schema", MimeType = "application/json")]
    [Description("A JSON snapshot of all schemas, tables, views, stored procedures and sequences in the active database, with their columns, constraints and key metadata.")]
    public async Task<string> Schema()
    {
        using IServiceScope scope = _services.CreateScope();
        IMetadataService metadata = scope.ServiceProvider.GetRequiredService<IMetadataService>();
        IReadOnlyList<DatabaseObjectMetadata> objects = await metadata.GetObjectsAsync().ConfigureAwait(false);
        IReadOnlyList<SequenceMetadata> sequences = await metadata.GetSequencesAsync().ConfigureAwait(false);
        IReadOnlyList<string> schemas = await metadata.GetSchemasAsync().ConfigureAwait(false);
        List<object> snapshot = [];
        foreach (DatabaseObjectMetadata item in objects)
        {
            if (string.Equals(item.Kind, DatabaseObjectKinds.Procedure, StringComparison.OrdinalIgnoreCase))
            {
                // Procedures carry no columns: the engine's registry reports parameters and a body
                // (SharpCoreDB 2.3.11, issue #658).
                ProcedureMetadata? procedure = await metadata.GetProcedureAsync(item.Name).ConfigureAwait(false);
                if (procedure is not null)
                {
                    snapshot.Add(new
                    {
                        name = procedure.Name,
                        kind = "procedure",
                        parameters = DescribeParameters(procedure.Parameters),
                        body = procedure.Body,
                        ddl = procedure.Ddl
                    });
                }

                continue;
            }

            if (string.Equals(item.Kind, DatabaseObjectKinds.Sequence, StringComparison.OrdinalIgnoreCase))
            {
                // Sequences carry a start value, an increment and the last handed-out value
                // (SharpCoreDB 2.3.17, issue #874).
                SequenceMetadata? sequence = sequences.FirstOrDefault(candidate =>
                    string.Equals(candidate.Name, item.Name, StringComparison.OrdinalIgnoreCase));
                if (sequence is not null)
                {
                    snapshot.Add(new
                    {
                        name = sequence.Name,
                        kind = "sequence",
                        schema = sequence.Schema,
                        localName = sequence.LocalName,
                        startWith = sequence.StartWith,
                        incrementBy = sequence.IncrementBy,
                        currentValue = sequence.CurrentValue
                    });
                }

                continue;
            }

            TableMetadata? info = await metadata.GetTableMetadataAsync(item.Name).ConfigureAwait(false);
            if (info is null)
            {
                continue;
            }

            snapshot.Add(new
            {
                name = info.Name,
                kind = info.IsView ? "view" : "table",
                schema = info.Schema,
                localName = info.LocalName,
                materialized = info.IsMaterialized,
                definition = info.Definition,
                indexes = info.IndexDefinitions,
                primaryKey = info.PrimaryKeyColumns,
                rowId = info.RowIdColumn,
                columns = info.Columns.Select(column => new
                {
                    name = column.Name,
                    type = column.DataType,
                    nullable = column.IsNullable,
                    primaryKey = column.IsPrimaryKey,
                    unique = column.IsUnique,
                    generated = column.IsGenerated,
                    generationExpression = column.GenerationExpression,
                    generatedStorage = column.GeneratedStorage,
                    identity = column.IsIdentity,
                    identityGeneration = column.IdentityGeneration,
                    identityStart = column.IdentityStart,
                    identityIncrement = column.IdentityIncrement
                }),
                constraints = info.Constraints.Select(constraint => new
                {
                    name = constraint.Name,
                    kind = constraint.Kind,
                    declaredName = constraint.IsDeclaredName,
                    columns = constraint.Columns,
                    expression = constraint.Expression,
                    referencedTable = constraint.ReferencedTable,
                    referencedColumns = constraint.ReferencedColumns,
                    onUpdate = constraint.OnUpdate,
                    onDelete = constraint.OnDelete
                })
            });
        }

        return JsonSerializer.Serialize(new { schemas, objectCount = snapshot.Count, objects = snapshot }, JsonOptions);
    }

    [McpServerResource(UriTemplate = McpResourceUris.Backups, Name = "Database backups", MimeType = "application/json")]
    [Description("The backups of the active connection plus which actions are possible. A local connection lists the databases in the SCDMS Backups folder; a server connection lists the server's own backups (administrator-only, so a non-admin account reports the permission reason instead).")]
    public async Task<string> Backups()
    {
        using IServiceScope scope = _services.CreateScope();
        IDatabaseBackupService backups = scope.ServiceProvider.GetRequiredService<IDatabaseBackupService>();
        try
        {
            DatabaseBackupList list = await backups.ListAsync().ConfigureAwait(false);
            return JsonSerializer.Serialize(list, JsonOptions);
        }
        catch (InvalidOperationException exception)
        {
            return ErrorPayload(exception.Message);
        }
    }

    private static IEnumerable<object> DescribeParameters(IReadOnlyList<ProcedureParameterMetadata> parameters) =>
        parameters.Select(parameter => new
        {
            name = parameter.Name,
            type = parameter.TypeName,
            mode = parameter.Mode
        });

    [McpServerResource(UriTemplate = McpResourceUris.TableTemplate, Name = "Table schema", MimeType = "application/json")]
    [Description("Columns, keys, constraints, indexes, triggers and DDL for one table or view (e.g. scdms://table/welcome).")]
    public async Task<ResourceContents> TableSchema(RequestContext<ReadResourceRequestParams> requestContext, string name)
    {
        using IServiceScope scope = _services.CreateScope();
        ICatalogService catalog = scope.ServiceProvider.GetRequiredService<ICatalogService>();
        CatalogTableDetails? details = await catalog.InspectAsync(name).ConfigureAwait(false);
        return TextResource(
            details is null ? ErrorPayload($"Table or view '{name}' was not found.") : JsonSerializer.Serialize(details, JsonOptions),
            requestContext);
    }

    private static async Task<(string? Target, QueryWorkspaceState Workspace)> LoadWorkspaceAsync(IServiceScope scope)
    {
        IServiceProvider services = scope.ServiceProvider;
        IViewerConnectionService connections = services.GetRequiredService<IViewerConnectionService>();
        IQueryWorkspaceStore store = services.GetRequiredService<IQueryWorkspaceStore>();
        string? target = ConnectionTargetKey.Build(connections.GetCurrentSession());
        QueryWorkspaceState workspace = await store.LoadAsync().ConfigureAwait(false);
        return (target, workspace);
    }

    [McpServerResource(UriTemplate = McpResourceUris.SavedQueries, Name = "Saved queries", MimeType = "application/json")]
    [Description("Saved queries visible for the active MCP target (name and SQL, without bound parameter values).")]
    public async Task<string> SavedQueries()
    {
        using IServiceScope scope = _services.CreateScope();
        (string? target, QueryWorkspaceState workspace) = await LoadWorkspaceAsync(scope).ConfigureAwait(false);
        var items = workspace.SavedQueries
            .Where(item => WorkspaceVisibility.IsVisibleForTarget(item.TargetKey, target))
            .Select(item => new { id = item.Id, name = item.Name, sql = item.Sql, target = item.TargetKey })
            .ToArray();
        return JsonSerializer.Serialize(new { count = items.Length, savedQueries = items }, JsonOptions);
    }

    [McpServerResource(UriTemplate = McpResourceUris.SavedQueryTemplate, Name = "Saved query", MimeType = "application/json")]
    [Description("A single saved query by id (e.g. scdms://queries/saved/6f1c0b7e-…), including its SQL and target.")]
    public async Task<ResourceContents> SavedQuery(RequestContext<ReadResourceRequestParams> requestContext, string id)
    {
        using IServiceScope scope = _services.CreateScope();
        (string? target, QueryWorkspaceState workspace) = await LoadWorkspaceAsync(scope).ConfigureAwait(false);
        SavedQueryItem? saved = Guid.TryParse(id, out Guid queryId)
            ? WorkspaceVisibility.FindVisibleSavedQuery(workspace, queryId, target)
            : null;

        string json = saved is null
            ? ErrorPayload($"Saved query '{id}' was not found for the active target.")
            : JsonSerializer.Serialize(new
            {
                id = saved.Id,
                name = saved.Name,
                sql = saved.Sql,
                target = saved.TargetKey,
                createdAtUtc = saved.CreatedAtUtc,
                lastUsedUtc = saved.LastUsedUtc
            }, JsonOptions);

        return TextResource(json, requestContext);
    }

    [McpServerResource(UriTemplate = McpResourceUris.TableIndexesTemplate, Name = "Table indexes", MimeType = "application/json")]
    [Description("Indexes, constraints, triggers, DDL and the approximate flag for one table or view (e.g. scdms://schema/welcome/indexes).")]
    public async Task<ResourceContents> TableIndexes(RequestContext<ReadResourceRequestParams> requestContext, string table)
    {
        using IServiceScope scope = _services.CreateScope();
        ICatalogService catalog = scope.ServiceProvider.GetRequiredService<ICatalogService>();
        CatalogTableDetails? details = await catalog.InspectAsync(table).ConfigureAwait(false);
        if (details is null)
        {
            return TextResource(ErrorPayload($"Table or view '{table}' was not found."), requestContext);
        }

        string kind = details.IsView ? "view" : "table";
        string json = JsonSerializer.Serialize(new
        {
            table = details.Name,
            kind,
            materialized = details.IsMaterialized,
            definition = details.Definition,
                primaryKey = details.PrimaryKeyColumns,
                rowId = details.RowIdColumn,
                uniqueConstraints = details.UniqueConstraints,
                constraints = details.Constraints,
                indexes = details.Indexes,
            indexDefinitions = details.IndexDefinitions,
                triggers = details.Triggers,
                ddl = details.Ddl,
                ddlApproximate = details.DdlIsApproximate
            }, JsonOptions);

        return TextResource(json, requestContext);
    }

    [McpServerResource(UriTemplate = McpResourceUris.History, Name = "Query history", MimeType = "application/json")]
    [Description("The 25 most recent query executions (SQL, status, target and duration; no bound parameter values).")]
    public async Task<string> History()
    {
        using IServiceScope scope = _services.CreateScope();
        (string? target, QueryWorkspaceState workspace) = await LoadWorkspaceAsync(scope).ConfigureAwait(false);
        var items = workspace.History
            .Where(item => WorkspaceVisibility.IsVisibleForTarget(item.TargetKey, target))
            .Take(25)
            .Select(item => new
            {
                id = item.Id,
                sql = item.Sql,
                succeeded = item.Succeeded,
                target = item.TargetKey,
                executedAtUtc = item.ExecutedAtUtc
            })
            .ToArray();
        return JsonSerializer.Serialize(new { count = items.Length, history = items }, JsonOptions);
    }

    private static string ErrorPayload(string message) =>
        JsonSerializer.Serialize(new { error = message }, JsonOptions);

    private static ResourceContents TextResource(string json, RequestContext<ReadResourceRequestParams> requestContext) =>
        new TextResourceContents
        {
            Text = json,
            MimeType = "application/json",
            Uri = requestContext.Params.Uri
        };
}
