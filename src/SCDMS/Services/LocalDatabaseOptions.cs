using System.Reflection;
using SharpCoreDB;
using SharpCoreDB.Data.Provider;
using Scdms.Models;

namespace Scdms.Services;

/// <summary>
/// Maps the studio's local connection settings to SharpCoreDB options. The SQL dialect profile
/// (Native, SQLite, PostgreSQL, T-SQL), the SQLite rowid mode and the writer concurrency mode
/// (SingleWriter, or MultiWriter on the MVCC row store in the directory layout) are chosen per connection and
/// passed on every open: the engine never guesses a dialect per statement, and a multi-writer database opened as
/// SingleWriter would read the single-writer record files and report an empty database.
/// </summary>
public static class LocalDatabaseOptions
{
    private static readonly bool ProviderCarriesConcurrencyMode =
        typeof(SharpCoreDBConnectionStringBuilder)
            .GetProperty("ConcurrencyMode", BindingFlags.Public | BindingFlags.Instance) is not null;

    /// <summary>
    /// Whether the loaded SharpCoreDB ADO.NET provider understands the <c>ConcurrencyMode</c> connection-string
    /// option (first shipped after 2.3.18). Without it every provider connection (query, data preview/edit, export,
    /// import, MCP) would open a multi-writer directory as SingleWriter, so the studio refuses MultiWriter until the
    /// provider carries the mode instead of reading an empty database.
    /// </summary>
    public static bool ProviderSupportsConcurrencyMode => ProviderCarriesConcurrencyMode;

    /// <summary>Builds the embedded options for a local session (storage mode, read-only, dialect, rowid, concurrency).</summary>
    public static DatabaseOptions Create(ViewerSessionState session, bool? readOnly = null)
    {
        ArgumentNullException.ThrowIfNull(session);

        var options = session.LocalStorageMode switch
        {
            DatabaseStorageMode.SingleFile => DatabaseOptions.CreateSingleFileDefault(),
            _ => DatabaseOptions.CreateDirectoryDefault()
        };

        options.IsReadOnly = readOnly ?? session.LocalReadOnly;
        options.DatabaseConfig = new DatabaseConfig
        {
            SqlDialect = ToEngineDialect(session.LocalSqlDialect),
            SqliteRowIdMode = ToEngineRowIdMode(session.LocalSqliteRowIdMode),
            ConcurrencyMode = ToEngineConcurrencyMode(session.LocalConcurrencyMode)
        };
        return options;
    }

    /// <summary>Maps the studio enum to the engine's <see cref="SqlDialectKind"/>.</summary>
    public static SqlDialectKind ToEngineDialect(SqlDialectProfile dialect) => dialect switch
    {
        SqlDialectProfile.Sqlite => SqlDialectKind.Sqlite,
        SqlDialectProfile.Postgres => SqlDialectKind.Postgres,
        SqlDialectProfile.TSql => SqlDialectKind.TSql,
        _ => SqlDialectKind.Native
    };

    /// <summary>Maps the studio enum to the engine's <see cref="SharpCoreDB.SqliteRowIdMode"/>.</summary>
    public static SharpCoreDB.SqliteRowIdMode ToEngineRowIdMode(SqliteRowIdBehavior mode) => mode switch
    {
        SqliteRowIdBehavior.VirtualInteger => SharpCoreDB.SqliteRowIdMode.VirtualInteger,
        _ => SharpCoreDB.SqliteRowIdMode.NativeUlid
    };

    /// <summary>Maps the studio enum to the engine's <see cref="SharpCoreDB.ConcurrencyMode"/>.</summary>
    public static ConcurrencyMode ToEngineConcurrencyMode(LocalConcurrencyMode mode) => mode switch
    {
        LocalConcurrencyMode.MultiWriter => ConcurrencyMode.MultiWriter,
        _ => ConcurrencyMode.SingleWriter
    };

    /// <summary>
    /// Gets the reason a local connection cannot use <paramref name="mode"/>, or <see langword="null"/> when it can.
    /// MultiWriter needs the directory layout (a single-file database keeps the single-writer engine) and a provider
    /// connection that carries the option; the engine open itself always receives the mode.
    /// </summary>
    public static string? ConcurrencyModeRefusal(LocalConcurrencyMode mode, DatabaseStorageMode storageMode)
    {
        if (mode != LocalConcurrencyMode.MultiWriter)
        {
            return null;
        }

        if (storageMode == DatabaseStorageMode.SingleFile)
        {
            return "ConcurrencyMode.MultiWriter is available for the directory layout only: a single-file (.scdb) "
                + "database keeps the single-writer engine.";
        }

        if (!ProviderSupportsConcurrencyMode)
        {
            return "ConcurrencyMode.MultiWriter needs a SharpCoreDB provider that carries the ConcurrencyMode "
                + "connection-string option (after 2.3.18); this provider build cannot open a multi-writer database "
                + "through the studio.";
        }

        return null;
    }
}
