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

    [McpServerResource(UriTemplate = McpResourceUris.Schema, Name = "Database schema", MimeType = "application/json")]
    [Description("A JSON snapshot of all tables and their columns in the active database.")]
    public async Task<string> Schema()
    {
        using IServiceScope scope = _services.CreateScope();
        IMetadataService metadata = scope.ServiceProvider.GetRequiredService<IMetadataService>();
        IReadOnlyList<string> tables = await metadata.GetTableNamesAsync().ConfigureAwait(false);
        List<object> snapshot = [];
        foreach (string table in tables)
        {
            TableMetadata? info = await metadata.GetTableMetadataAsync(table).ConfigureAwait(false);
            if (info is null)
            {
                continue;
            }

            snapshot.Add(new
            {
                name = info.Name,
                primaryKey = info.PrimaryKeyColumns,
                rowId = info.RowIdColumn,
                columns = info.Columns.Select(column => new
                {
                    name = column.Name,
                    type = column.DataType,
                    nullable = column.IsNullable,
                    primaryKey = column.IsPrimaryKey,
                    unique = column.IsUnique
                })
            });
        }

        return JsonSerializer.Serialize(new { tableCount = snapshot.Count, tables = snapshot }, JsonOptions);
    }

    [McpServerResource(UriTemplate = McpResourceUris.TableTemplate, Name = "Table schema", MimeType = "application/json")]
    [Description("Columns, keys, indexes, triggers and approximate DDL for one table (e.g. scdms://table/welcome).")]
    public async Task<ResourceContents> TableSchema(RequestContext<ReadResourceRequestParams> requestContext, string name)
    {
        using IServiceScope scope = _services.CreateScope();
        ICatalogService catalog = scope.ServiceProvider.GetRequiredService<ICatalogService>();
        CatalogTableDetails? details = await catalog.InspectAsync(name).ConfigureAwait(false);
        string json = details is null
            ? JsonSerializer.Serialize(new { error = $"Table '{name}' was not found." }, JsonOptions)
            : JsonSerializer.Serialize(details, JsonOptions);
        return new TextResourceContents
        {
            Text = json,
            MimeType = "application/json",
            Uri = requestContext.Params.Uri
        };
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
            ? JsonSerializer.Serialize(new { error = $"Saved query '{id}' was not found for the active target." }, JsonOptions)
            : JsonSerializer.Serialize(new
            {
                id = saved.Id,
                name = saved.Name,
                sql = saved.Sql,
                target = saved.TargetKey,
                createdAtUtc = saved.CreatedAtUtc,
                lastUsedUtc = saved.LastUsedUtc
            }, JsonOptions);

        return new TextResourceContents
        {
            Text = json,
            MimeType = "application/json",
            Uri = requestContext.Params.Uri
        };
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
}
