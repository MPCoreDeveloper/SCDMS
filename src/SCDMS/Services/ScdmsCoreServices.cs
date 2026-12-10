using Microsoft.Extensions.DependencyInjection;
using Scdms.Mcp;
using SharpCoreDB;

namespace Scdms.Services;

/// <summary>
/// Registers the transport-agnostic SCDMS services shared by the web studio and the built-in MCP
/// server. Web-only concerns (Kestrel, sessions, security headers, Razor) stay in <see cref="ScdmsStartup"/>;
/// the connection state store is registered by each host because it differs per transport.
/// </summary>
public static class ScdmsCoreServices
{
    public static IServiceCollection AddScdmsCore(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.AddSharpCoreDB();
        services.AddSingleton<TransactionContextStore>();
        services.AddSingleton<IRecentConnectionsStore, RecentConnectionsStore>();
        services.AddSingleton<IQueryWorkspaceStore, QueryWorkspaceStore>();
        services.AddSingleton<IExecutionHistoryRecorder, ExecutionHistoryRecorder>();
        services.AddSingleton<ISampleDatabaseCatalog, SampleDatabaseCatalog>();
        services.AddScoped<IViewerConnectionService, ViewerConnectionService>();
        services.AddScoped<IConnectionRegistry, ConnectionRegistry>();
        services.AddScoped<IViewerTransactionService, ViewerTransactionService>();
        services.AddScoped<ViewerSessionServices>();
        services.AddScoped<IMetadataService, MetadataService>();
        services.AddScoped<ICatalogService, CatalogService>();
        services.AddScoped<IViewerQueryService, ViewerQueryService>();
        services.AddScoped<ITableDataService, TableDataService>();
        services.AddScoped<ITableDataEditService, TableDataEditService>();
    services.AddScoped<IDatabaseAccountService, DatabaseAccountService>();
    services.AddScoped<IDatabaseStorageConversionService, DatabaseStorageConversionService>();
        services.AddSingleton<CapabilityContractBuilder>();
        services.AddScoped<IStudioCapabilityService, StudioCapabilityService>();
        services.AddScoped<IStudioConnectionService, StudioConnectionService>();
        services.AddSingleton<IExecutionCoordinator, ExecutionCoordinator>();
        services.AddSingleton<IQueryExportService, QueryExportService>();
        services.AddSingleton<McpResourceSubscriptionRegistry>();
        return services;
    }
}
