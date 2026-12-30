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
        "Columns, types, defaults, primary/unique keys, foreign keys, CHECK constraints, indexes, views, " +
        "stored procedures and row locators come from the server's GetSchema, including the engine's " +
        "round-trip CREATE TABLE script (SharpCoreDB 2.3.11).";

    private const string ServerEditReason =
        "Double-click a cell to stage an update, use × to stage a row delete or drop a new row, and Add row to stage an insert; Save applies the set in one " +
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
                Protocol = isServer ? "gRPC" : "Embedded",
                SqlDialect = isServer ? null : session.LocalSqlDialect.ToString(),
                SqliteRowIdMode = isServer ? null : session.LocalSqliteRowIdMode.ToString(),
                ConcurrencyMode = isServer ? null : session.LocalConcurrencyMode.ToString()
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
        Feature(
            "sql.dialect",
            CapabilityState.Available,
            isServer ? CapabilityState.Unavailable : CapabilityState.Available,
            DialectReason(isServer)),
        Feature(
            "sql.multi-writer",
            CapabilityState.Available,
            MultiWriterStudioState(session, isServer),
            MultiWriterReason(session, isServer)),
        Feature(
            "sql.generated-columns",
            CapabilityState.Available,
            CapabilityState.Available,
            GeneratedColumnsReason(isServer)),
        Feature("schema.metadata", CapabilityState.Available, CapabilityState.Available, MetadataReason(isServer)),
        Feature("schema.sequences", CapabilityState.Available, CapabilityState.Available, SequencesReason(isServer)),
        Feature("schema.schemas", CapabilityState.Available, CapabilityState.Available, SchemasReason(isServer)),
        Feature(
            "schema.design",
            CapabilityState.Available,
            CapabilityState.Available,
            "The table designer builds CREATE TABLE and CREATE INDEX DDL from typed columns, generated "
            + "columns, identity columns (ALWAYS or BY DEFAULT with START WITH and INCREMENT BY), keys, "
            + "CHECK expressions, foreign keys and indexes, previews the script and runs it through the "
            + "normal execution path; altering an existing table stays in a query tab."),
        Feature("data.browse", engineSqlState, CapabilityState.Available, "The Data activity shows a bounded, sorted table preview with typed filters and offset paging."),
        Feature(
            "data.edit",
            CapabilityState.Available,
            EditStudioState(session, isServer),
            EditStudioReason(isServer, session.LocalReadOnly)),
        Feature(
            "data.sql-export",
            CapabilityState.Available,
            CapabilityState.Available,
            "The SQL File dialog exports the whole database as a SQL script in ANSI, T-SQL, PostgreSQL or "
            + "MySQL dialect (CREATE SCHEMA, CREATE SEQUENCE, tables in foreign-key order with declared "
            + "constraint names, computed and identity columns, indexes, views, procedures and/or data "
            + "as one INSERT per row, streamed from a spool file)."),
        Feature(
            "data.sql-import",
            CapabilityState.Available,
            SqlImportStudioState(session),
            SqlImportStudioReason(session)),
        Feature("analytics.aggregations", engineSqlState, CapabilityState.Unavailable, "The Analytics Studio is not implemented yet."),
        Feature("search.fulltext", CapabilityState.Available, CapabilityState.Unavailable, "Full-text search exists in the engine, but the SCDMS Search Studio is not implemented yet."),
        Feature("vector.search", CapabilityState.Unknown, CapabilityState.Unavailable, "VectorSearch is an optional package and not yet wired into this SCDMS build."),
        Feature("graph.traversal", CapabilityState.Unknown, CapabilityState.Unavailable, "Graph is an optional package and not yet wired into this SCDMS build."),
        Feature("admin.vacuum", CapabilityState.Unknown, CapabilityState.Unavailable, "No safe SCDMS maintenance workflow is exposed yet."),
        Feature(
            "admin.backup",
            CapabilityState.Available,
            BackupStudioState(session, isServer),
            BackupReason(isServer, session.LocalReadOnly)),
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

    /// <summary>
    /// SharpCoreDB 2.3.16 selects a SQL dialect profile (Native, SQLite, PostgreSQL, T-SQL) and the SQLite
    /// rowid mode per local connection; a server database picks its dialect in the server's own
    /// configuration, so the studio cannot select one per gRPC session.
    /// </summary>
    private static string DialectReason(bool isServer) => isServer
        ? "The SharpCoreDB server chooses a database's SQL dialect in its own configuration; the gRPC client contract does not select a dialect per session."
        : "SharpCoreDB 2.3.16 selects a SQL dialect profile (Native, SQLite, PostgreSQL, T-SQL) and the SQLite rowid mode per local connection; the studio passes the selected profile to the engine on every open.";

    /// <summary>
    /// SharpCoreDB 2.3.18 makes the writer concurrency opt-in per database (<c>ConcurrencyMode.MultiWriter</c>,
    /// requirement R-CW); 2.3.19 carries the mode through the ADO.NET provider and records the multi-writer layout
    /// (<c>mvcc.layout</c>), and 2.3.20 runs transactions on the MVCC store for every embedded entry point and
    /// refuses opening a single-writer directory as MultiWriter (<c>DatabaseFactory.ConvertToMultiWriter</c>
    /// converts one). A local directory connection can select it; the server chooses the mode in its own
    /// configuration.
    /// </summary>
    private static CapabilityState MultiWriterStudioState(ViewerSessionState session, bool isServer) =>
        isServer || LocalDatabaseOptions.ConcurrencyModeRefusal(
            LocalConcurrencyMode.MultiWriter,
            session.LocalStorageMode) is not null
            ? CapabilityState.Unavailable
            : CapabilityState.Available;

    private static string MultiWriterReason(ViewerSessionState session, bool isServer)
    {
        if (isServer)
        {
            return "The SharpCoreDB server chooses a database's concurrency mode in its own configuration "
                + "(ServerConfiguration.ConcurrencyMode); the gRPC client contract does not select it per session.";
        }

        return LocalDatabaseOptions.ConcurrencyModeRefusal(
            LocalConcurrencyMode.MultiWriter,
            session.LocalStorageMode)
            ?? "SharpCoreDB 2.3.22 opens a local directory database with ConcurrencyMode.MultiWriter (requirement "
                + "R-CW): the 2.3.19 ADO.NET provider carries the mode so every studio connection opens the same "
                + "layout, transactions run on the MVCC row store for every embedded entry point with crash-atomic "
                + "commit (#930), and the directory records its layout (mvcc.layout) so a single-writer open of a "
                + "multi-writer database is refused; the studio passes the selected mode to the engine and the "
                + "provider connection string on every open.";
    }

    /// <summary>
    /// SharpCoreDB 2.3.17 reports <c>GENERATED ALWAYS AS (expr) [STORED|VIRTUAL]</c> columns (expression
    /// and storage) on <c>ColumnInfo</c>, <c>information_schema.columns</c> and gRPC <c>GetSchema</c>, and
    /// keeps the clause in its round-trip CREATE TABLE script (issue #874). SCDMS falls back to the
    /// recorded <c>sqlite_master.sql</c> text for an older engine, scripts the column per export dialect
    /// and leaves it out of INSERTs — SharpCoreDB 2.3.17 refuses a write to a computed column.
    /// </summary>
    private static string GeneratedColumnsReason(bool isServer) => isServer
        ? "SharpCoreDB 2.3.17 reports GENERATED ALWAYS AS (expr) columns on gRPC GetSchema and keeps the clause in its CREATE TABLE script; the studio scripts it per export dialect, leaves generated columns out of INSERTs and marks them read-only in the grid. An older server is read through sqlite_master.sql over the same gRPC session."
        : "SharpCoreDB 2.3.17 reports GENERATED ALWAYS AS (expr) columns (expression, storage, plus GENERATED AS IDENTITY columns) through ColumnInfo and keeps the clause in its round-trip CREATE TABLE script; the studio marks the metadata column, scripts it per export dialect, leaves generated columns out of INSERTs and read-only in the data grid, and the table designer can declare them. An older engine is read through sqlite_master.sql.";

    /// <summary>
    /// SharpCoreDB 2.3.17 exposes sequences through <c>IMetadataProvider.GetSequences</c>,
    /// <c>information_schema.sequences</c> and gRPC <c>GetSchema</c> (<c>include_sequences</c>, issue #874).
    /// The studio lists them in the object explorer with an inspector, scripts them in the SQL export
    /// and lists them through MCP.
    /// </summary>
    private static string SequencesReason(bool isServer) => isServer
        ? "SharpCoreDB 2.3.17 reports sequences over gRPC GetSchema (include_sequences) with their schema, start value, increment and last value; the object explorer opens a sequence inspector, the SQL export writes CREATE SEQUENCE and MCP lists them. An older server reports none."
        : "SharpCoreDB 2.3.17 reports sequences through IMetadataProvider.GetSequences (and information_schema.sequences) with their schema, start value, increment and last value; the object explorer opens a sequence inspector, the SQL export writes CREATE SEQUENCE and MCP lists them. An older engine reports none.";

    /// <summary>
    /// SharpCoreDB 2.3.17 reports schemas through <c>IMetadataProvider.GetSchemas</c>,
    /// <c>information_schema.schemata</c> and gRPC <c>GetSchema</c> (<c>SchemaResponse.schemas</c> and
    /// <c>TableSchema.schema_name</c>, issue #874). The studio shows the schema in the inspector and
    /// writes <c>CREATE SCHEMA</c> with part-by-part quoted names in the SQL export.
    /// </summary>
    private static string SchemasReason(bool isServer) => isServer
        ? "SharpCoreDB 2.3.17 reports every schema over gRPC GetSchema (SchemaResponse.schemas and TableSchema.schema_name); the studio shows the schema in the inspector and writes CREATE SCHEMA with part-by-part quoted names in the SQL export."
        : "SharpCoreDB 2.3.17 reports every schema through IMetadataProvider.GetSchemas (and information_schema.schemata); the studio shows the schema in the inspector and writes CREATE SCHEMA with part-by-part quoted names in the SQL export.";

    /// <summary>
    /// Both routes exist since SharpCoreDB 2.3.11: the embedded <c>DatabaseFactory.CreateBackup</c>
    /// (issue #660) and the typed client wrapper over the server's backup RPCs (issue #659). SCDMS only
    /// withholds the action where it cannot honour it — a read-only local connection.
    /// </summary>
    private static CapabilityState BackupStudioState(ViewerSessionState session, bool isServer) =>
        !isServer && session.LocalReadOnly ? CapabilityState.Unavailable : CapabilityState.Available;

    private static string BackupReason(bool isServer, bool localReadOnly)
    {
        if (isServer)
        {
            return "SharpCoreDB 2.3.11 wraps the server's StartBackup/ListBackups/RestoreBackup RPCs "
                + "(issue #659), so SCDMS lists and creates backups and can restore one. The RPCs are "
                + "administrator-only, and a restore replaces the database's files — the server validates "
                + "the result and rolls it back when validation fails — so SCDMS requires explicit confirmation.";
        }

        return localReadOnly
            ? "This local connection is read-only, so SCDMS does not write a backup next to it."
            : "SharpCoreDB 2.3.11 adds DatabaseFactory.CreateBackup (issue #660): a logical copy replays "
                + "schema and rows into a new database, a snapshot copies a matching single-file database "
                + "verbatim. Backups land in the SCDMS Backups folder, and using one means connecting to it.";
    }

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
            : "Columns, primary/unique keys, foreign keys, CHECK constraints, indexes, views and stored procedures " +
              "come from the embedded provider, together with the engine's round-trip CREATE TABLE script " +
              "(SharpCoreDB 2.3.11).";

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
            : "Double-click a cell to stage an update, use × to stage a row delete or drop a new row, and Add row to stage an insert; Save applies the set atomically.";
    }

    private static CapabilityState SqlImportStudioState(ViewerSessionState session) =>
        session.ConnectionMode == ViewerConnectionMode.Local && session.LocalReadOnly
            ? CapabilityState.Unavailable
            : CapabilityState.Available;

    private static string? SqlImportStudioReason(ViewerSessionState session) =>
        session.ConnectionMode == ViewerConnectionMode.Local && session.LocalReadOnly
            ? "This local connection is read-only, so a SQL script cannot be imported. Reopen it without Read-only."
            : null;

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
