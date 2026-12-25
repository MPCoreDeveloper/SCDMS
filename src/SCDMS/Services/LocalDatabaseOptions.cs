using SharpCoreDB;
using Scdms.Models;

namespace Scdms.Services;

/// <summary>
/// Maps the studio's local connection settings to SharpCoreDB options. The SQL dialect profile
/// (Native, SQLite, PostgreSQL, T-SQL), the SQLite rowid mode and the writer concurrency mode
/// (SingleWriter, or MultiWriter on the MVCC row store in the directory layout) are chosen per connection and
/// passed on every open: the engine never guesses a dialect per statement. SharpCoreDB 2.3.19 carries
/// <c>ConcurrencyMode</c> through the ADO.NET provider (pool keys keyed by the mode), and 2.3.20 runs transactions
/// on the MVCC store for every embedded entry point and guards the layouts both ways: a multi-writer directory
/// records <c>mvcc.layout</c> and refuses a single-writer open, while a single-writer directory is refused as
/// MultiWriter (<see cref="DatabaseFactory.ConvertToMultiWriter"/> converts one). MultiWriter therefore needs the
/// directory layout.
/// </summary>
public static class LocalDatabaseOptions
{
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
    /// MultiWriter needs the directory layout (a single-file database keeps the single-writer engine, and the
    /// SharpCoreDB factory refuses the mode for a <c>.scdb</c> path); the engine open itself always receives the
    /// mode. A directory database chooses its layout on its first open: a multi-writer directory refuses a
    /// single-writer open (2.3.19 layout marker) and an existing single-writer directory is refused as MultiWriter
    /// (2.3.20), convertible with <see cref="DatabaseFactory.ConvertToMultiWriter"/>.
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

        return null;
    }
}
