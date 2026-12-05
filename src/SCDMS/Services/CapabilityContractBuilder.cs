using System.Reflection;
using Scdms.Models;
using SharpCoreDB;

namespace Scdms.Services;

/// <summary>
/// Builds credential-free capability contracts from the active session. The builder has no browser
/// or database side effects, so every decision is unit-testable.
/// </summary>
public sealed class CapabilityContractBuilder
{
    private const string SingleFileSqlReason =
        "SharpCoreDB single-file mode does not support all advanced SQL features available in directory mode.";

    private const string ServerMetadataReason =
        "Columns, types, defaults, primary/unique keys, indexes and row locators come from the server's GetSchema; " +
        "generated DDL remains approximate for foreign keys and checks.";

    private const string ServerEditReason =
        "Double-click a cell to stage an update, or use × to stage a row delete; Save applies the set in one " +
        "server transaction (SharpCoreDB 2.3.3).";

    public CapabilityContract Build(ViewerSessionState? session)
    {
        string engineVersion = ResolveEngineVersion();

        if (session is null)
        {
            return new CapabilityContract
            {
                Connected = false,
                Engine = new CapabilityEngineInfo
                {
                    Name = "SharpCoreDB",
                    Version = engineVersion,
                    StudioVersion = ScdmsVersion.Current
                },
                Features = []
            };
        }

        bool isServer = session.ConnectionMode == ViewerConnectionMode.Server;
        bool isSingleFile = session.LocalStorageMode == DatabaseStorageMode.SingleFile;
        CapabilityState engineSqlState = isSingleFile ? CapabilityState.Limited : CapabilityState.Available;
        string? engineSqlReason = isSingleFile ? SingleFileSqlReason : null;

        return new CapabilityContract
        {
            Connected = true,
            Engine = new CapabilityEngineInfo
            {
                Name = "SharpCoreDB",
                Version = engineVersion,
                StudioVersion = ScdmsVersion.Current
            },
            Connection = new CapabilityConnectionInfo
            {
                Name = session.Name,
                Mode = session.ConnectionMode.ToString(),
                Target = session.DisplayTarget,
                StorageMode = session.LocalStorageMode.ToString(),
                ReadOnly = !isServer && session.LocalReadOnly,
                SafeMode = session.SafeModeEnabled,
                Protocol = isServer ? "gRPC" : "Embedded"
            },
            Features =
            [
                Feature("sql.query", engineSqlState, CapabilityState.Available, engineSqlReason),
                Feature("sql.parameters", engineSqlState, CapabilityState.Available, engineSqlReason),
                Feature(
                    "sql.transactions",
                    CapabilityState.Available,
                    !isServer && session.LocalReadOnly ? CapabilityState.Limited : CapabilityState.Available,
                    isServer
                        ? null
                        : session.LocalReadOnly
                            ? "This local connection is read-only, so a transaction cannot commit changes."
                            : null),
                Feature(
                    "sql.safe-mode",
                    CapabilityState.Available,
                    session.SafeModeEnabled ? CapabilityState.Available : CapabilityState.Limited,
                    session.SafeModeEnabled
                        ? "Destructive statements require explicit confirmation."
                        : "Safe Mode is disabled for this connection."),
                Feature(
                    "schema.metadata",
                    CapabilityState.Available,
                    CapabilityState.Available,
                    isServer
                        ? ServerMetadataReason
                        : "Columns, primary/unique keys and row locators are available; generated DDL remains approximate for foreign keys and checks."),
                Feature(
                    "data.browse",
                    engineSqlState,
                    CapabilityState.Available,
                    "The Data activity shows a bounded, sorted table preview."),
                Feature(
                    "data.edit",
                    CapabilityState.Available,
                    !isServer && session.LocalReadOnly
                        ? CapabilityState.Unavailable
                        : CapabilityState.Available,
                    isServer
                        ? ServerEditReason
                        : session.LocalReadOnly
                            ? "This local connection is read-only, so staged saves cannot be applied."
                            : "Double-click a cell to stage an update, or use × to stage a row delete; Save applies the set atomically."),
                Feature(
                    "analytics.aggregations",
                    engineSqlState,
                    CapabilityState.Unavailable,
                    "The Analytics Studio is not implemented yet."),
                Feature(
                    "search.fulltext",
                    CapabilityState.Available,
                    CapabilityState.Unavailable,
                    "Full-text search exists in the engine, but the SCDMS Search Studio is not implemented yet."),
                Feature(
                    "vector.search",
                    CapabilityState.Unknown,
                    CapabilityState.Unavailable,
                    "VectorSearch is an optional package and not yet wired into this SCDMS build."),
                Feature(
                    "graph.traversal",
                    CapabilityState.Unknown,
                    CapabilityState.Unavailable,
                    "Graph is an optional package and not yet wired into this SCDMS build."),
                Feature(
                    "admin.vacuum",
                    CapabilityState.Unknown,
                    CapabilityState.Unavailable,
                    "No safe SCDMS maintenance workflow is exposed yet."),
                Feature(
                    "admin.backup",
                    CapabilityState.Unknown,
                    CapabilityState.Unavailable,
                    "No safe SCDMS backup/restore workflow is exposed yet."),
                Feature(
                    "server.metrics",
                    isServer ? CapabilityState.Unknown : CapabilityState.Unavailable,
                    CapabilityState.Unavailable,
                    isServer
                        ? "The server exposes GetMetrics and GetServerInfo, but SCDMS does not consume them yet."
                        : "Server metrics are unavailable for an embedded database.")
            ]
        };
    }

    private static FeatureCapability Feature(
        string id,
        CapabilityState engine,
        CapabilityState studio,
        string? reason = null) => new()
    {
        Id = id,
        Engine = engine,
        Studio = studio,
        Reason = reason
    };

    private static string ResolveEngineVersion()
    {
        Assembly? engineAssembly = typeof(DatabaseFactory).Assembly;
        return engineAssembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
            .Split('+')[0]
            ?? engineAssembly.GetName().Version?.ToString(3)
            ?? "unknown";
    }
}
