using SharpCoreDB;
using Scdms.Models;

namespace Scdms.Services;

/// <summary>
/// Maps the studio's local connection settings to SharpCoreDB 2.3.17 options. The SQL dialect profile
/// (Native, SQLite, PostgreSQL, T-SQL) and the SQLite rowid mode are chosen per connection and passed on
/// every open, because the engine never guesses a dialect per statement and the profile changes how a
/// statement is parsed and how new tables are laid out.
/// </summary>
public static class LocalDatabaseOptions
{
    /// <summary>Builds the embedded options for a local session (storage mode, read-only, dialect, rowid).</summary>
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
            SqliteRowIdMode = ToEngineRowIdMode(session.LocalSqliteRowIdMode)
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
}
