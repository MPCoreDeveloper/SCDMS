using Scdms.Models;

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
        "Columns, types, defaults, primary/unique keys, foreign keys, CHECK constraints, indexes, views and " +
        "row locators come from the server's GetSchema, including the engine's round-trip CREATE TABLE script " +
        "(SharpCoreDB 2.3.7+).";

    private const string ServerEditReason =
        "Double-click a cell to stage an update, or use × to stage a row delete; Save applies the set in one " +
        "server transaction, and SharpCoreDB rolls it back as soon as the session closes or expires.";

    public CapabilityContract Build(ViewerSessionState? session)
    {
        string engineVersion = EngineVersionResolver.Resolve();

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
            Features = BuildFeatures(session, isServer, engineSqlState, engineSqlReason)
        };
    }

    private static IReadOnlyList<FeatureCapability> BuildFeatures(
        ViewerSessionState session,
        bool isServer,
        CapabilityState engineSqlState,
        string? engineSqlReason) =>
    [
        Feature("sql.query", engineSqlState, CapabilityState.Available, engineSqlReason),
        Feature("sql.parameters", engineSqlState, CapabilityState.Available, engineSqlReason),
        Feature(
            "sql.transactions",
            CapabilityState.Available,
            TransactionStudioState(session, isServer),
            TransactionStudioReason(isServer, session.LocalReadOnly)),
        Feature(
            "sql.safe-mode",
            CapabilityState.Available,
            SafeModeStudioState(session),
            SafeModeStudioReason(session)),
        Feature("schema.metadata", CapabilityState.Available, CapabilityState.Available, MetadataReason(isServer)),
        Feature("data.browse", engineSqlState, CapabilityState.Available, "The Data activity shows a bounded, sorted table preview."),
        Feature(
            "data.edit",
            CapabilityState.Available,
            EditStudioState(session, isServer),
            EditStudioReason(isServer, session.LocalReadOnly)),
        Feature("analytics.aggregations", engineSqlState, CapabilityState.Unavailable, "The Analytics Studio is not implemented yet."),
        Feature("search.fulltext", CapabilityState.Available, CapabilityState.Unavailable, "Full-text search exists in the engine, but the SCDMS Search Studio is not implemented yet."),
        Feature("vector.search", CapabilityState.Unknown, CapabilityState.Unavailable, "VectorSearch is an optional package and not yet wired into this SCDMS build."),
        Feature("graph.traversal", CapabilityState.Unknown, CapabilityState.Unavailable, "Graph is an optional package and not yet wired into this SCDMS build."),
        Feature("admin.vacuum", CapabilityState.Unknown, CapabilityState.Unavailable, "No safe SCDMS maintenance workflow is exposed yet."),
        Feature("admin.backup", CapabilityState.Unknown, CapabilityState.Unavailable, "No safe SCDMS backup/restore workflow is exposed yet."),
        Feature(
            "admin.users",
            AccountAdminEngineState(isServer),
            AccountAdminStudioState(session, isServer),
            AccountAdminReason(isServer, session.LocalReadOnly)),
        Feature(
            "admin.password",
            AccountAdminEngineState(isServer),
            AccountAdminStudioState(session, isServer),
            AccountAdminReason(isServer, session.LocalReadOnly)),
        Feature(
            "admin.convert-storage",
            AccountAdminEngineState(isServer),
            AccountAdminStudioState(session, isServer),
            ConvertStorageReason(isServer, session.LocalReadOnly)),
        Feature("server.metrics", ServerMetricsEngineState(isServer), CapabilityState.Unavailable, ServerMetricsReason(isServer))
    ];

    /// <summary>
    /// User management and the master password are engine operations on the embedded engine (SharpCoreDB
    /// 2.3.9) and have no gRPC counterpart, so the engine side is only available on a local connection.
    /// </summary>
    private static CapabilityState AccountAdminEngineState(bool isServer) =>
        isServer ? CapabilityState.Unavailable : CapabilityState.Available;

    private static CapabilityState AccountAdminStudioState(ViewerSessionState session, bool isServer) =>
        !isServer && session.LocalReadOnly ? CapabilityState.Unavailable : CapabilityState.Available;

    private static string AccountAdminReason(bool isServer, bool localReadOnly)
    {
        if (isServer)
        {
            return "The SharpCoreDB gRPC contract exposes no user-management RPC, so accounts and the master "
                + "password are managed on the server itself.";
        }

        return localReadOnly
            ? "This local connection is read-only, so user accounts and the master password cannot be changed."
            : "SharpCoreDB 2.3.9 manages database users on both storage layouts (GetUsers/DeleteUser/"
                + "ChangeUserPassword) and rotates the master password through DatabaseFactory.ChangePassword; "
                + "SCDMS drops the session after a rotation, so reconnect with the new password.";
    }

    /// <summary>
    /// A storage-format conversion is a local engine operation (SharpCoreDB 2.3.9's logical copy); the gRPC
    /// contract exposes no equivalent, so the engine side is only available on a local connection.
    /// </summary>
    private static string ConvertStorageReason(bool isServer, bool localReadOnly)
    {
        if (isServer)
        {
            return "A server database is converted on the server; the gRPC contract exposes no storage-format conversion.";
        }

        return localReadOnly
            ? "This local connection is read-only, so its database cannot be converted."
            : "SharpCoreDB 2.3.9 converts a database between the directory and single-file layouts through a "
                + "logical copy (schema as DDL, rows as SQL) that carries CHECK constraints, indexes, views, "
                + "procedures and the user store; the source is never modified.";
    }

    private static CapabilityState TransactionStudioState(ViewerSessionState session, bool isServer) =>
        !isServer && session.LocalReadOnly ? CapabilityState.Limited : CapabilityState.Available;

    private static string? TransactionStudioReason(bool isServer, bool localReadOnly)
    {
        if (isServer)
        {
            return null;
        }

        return localReadOnly
            ? "This local connection is read-only, so a transaction cannot commit changes."
            : null;
    }

    private static CapabilityState SafeModeStudioState(ViewerSessionState session) =>
        session.SafeModeEnabled ? CapabilityState.Available : CapabilityState.Limited;

    private static string SafeModeStudioReason(ViewerSessionState session) =>
        session.SafeModeEnabled
            ? "Destructive statements require explicit confirmation."
            : "Safe Mode is disabled for this connection.";

    private static string MetadataReason(bool isServer) =>
        isServer
            ? ServerMetadataReason
            : "Columns, primary/unique keys, foreign keys, CHECK constraints and row locators come from the embedded " +
              "provider, together with the engine's round-trip CREATE TABLE script (SharpCoreDB 2.3.7+).";

    private static CapabilityState EditStudioState(ViewerSessionState session, bool isServer) =>
        !isServer && session.LocalReadOnly ? CapabilityState.Unavailable : CapabilityState.Available;

    private static string EditStudioReason(bool isServer, bool localReadOnly)
    {
        if (isServer)
        {
            return ServerEditReason;
        }

        return localReadOnly
            ? "This local connection is read-only, so staged saves cannot be applied."
            : "Double-click a cell to stage an update, or use × to stage a row delete; Save applies the set atomically.";
    }

    private static CapabilityState ServerMetricsEngineState(bool isServer) =>
        isServer ? CapabilityState.Unknown : CapabilityState.Unavailable;

    private static string ServerMetricsReason(bool isServer) =>
        isServer
            ? "The server exposes GetMetrics and GetServerInfo, but SCDMS does not consume them yet."
            : "Server metrics are unavailable for an embedded database.";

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
}
