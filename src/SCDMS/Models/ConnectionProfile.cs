namespace Scdms.Models;

/// <summary>
/// Represents a saved non-sensitive connection profile for fast reconnect workflows.
/// </summary>
public sealed record class ConnectionProfile
{
    public required string Name { get; init; }

    public required ViewerConnectionMode ConnectionMode { get; init; }

    public string? LocalDatabasePath { get; init; }

    public DatabaseStorageMode LocalStorageMode { get; init; } = DatabaseStorageMode.Directory;

    /// <summary>SQL dialect profile of a local connection (SharpCoreDB 2.3.16).</summary>
    public SqlDialectProfile LocalSqlDialect { get; init; } = SqlDialectProfile.Native;

    /// <summary>SQLite rowid mode of a local connection (SharpCoreDB 2.3.16).</summary>
    public SqliteRowIdBehavior LocalSqliteRowIdMode { get; init; } = SqliteRowIdBehavior.NativeUlid;

    /// <summary>Writer concurrency of a local connection (SharpCoreDB 2.3.18; provider option 2.3.19; MVCC transactions 2.3.20, requirement R-CW).</summary>
    public LocalConcurrencyMode LocalConcurrencyMode { get; init; } = LocalConcurrencyMode.SingleWriter;

    public bool LocalReadOnly { get; init; }

    public bool SafeModeEnabled { get; init; } = true;

    public string? ServerHost { get; init; }

    public int ServerPort { get; init; } = 5001;

    public bool ServerUseSsl { get; init; } = true;

    public bool ServerPreferHttp3 { get; init; } = false;

    public string? ServerDatabase { get; init; }

    public string? ServerUsername { get; init; }

    public DateTimeOffset LastUsedUtc { get; init; } = DateTimeOffset.UtcNow;

    public string DisplayTarget => ConnectionMode == ViewerConnectionMode.Server
        ? $"{ServerHost}:{ServerPort}/{ServerDatabase}"
        : LocalDatabasePath ?? string.Empty;
}

public enum ViewerConnectionMode
{
    Local = 0,
    Server = 1
}

public enum DatabaseStorageMode
{
    Directory = 0,
    SingleFile = 1
}

/// <summary>
/// SQL dialect profile of a local connection (SharpCoreDB 2.3.16). The engine never guesses a dialect
/// per statement, so the studio passes the selected profile on every local open and query connection.
/// </summary>
public enum SqlDialectProfile
{
    /// <summary>Default: SQLite-like semantics plus the SharpCoreDB extensions.</summary>
    Native = 0,

    /// <summary>Strict SQLite compatibility; implies 64-bit INTEGER affinity.</summary>
    Sqlite = 1,

    /// <summary>PostgreSQL profile (casts, SERIAL, PostgreSQL functions; rowid names refused).</summary>
    Postgres = 2,

    /// <summary>T-SQL / SQL Server profile (TOP, OUTPUT, DECLARE, GO, T-SQL functions and catalogs).</summary>
    TSql = 3
}

/// <summary>
/// How <c>rowid</c>/<c>oid</c>/<c>_rowid_</c> resolve on a keyless table (SharpCoreDB 2.3.16).
/// </summary>
public enum SqliteRowIdBehavior
{
    /// <summary>Default: the native hidden ULID <c>_rowid</c>; plain <c>rowid</c> is refused on keyless tables.</summary>
    NativeUlid = 0,

    /// <summary>SQLite compatibility: keyless tables also carry a persisted virtual integer rowid.</summary>
    VirtualInteger = 1
}

/// <summary>
/// Writer concurrency of a local connection (SharpCoreDB 2.3.18, requirement R-CW). The default,
/// <see cref="SingleWriter"/>, is the existing engine; <see cref="MultiWriter"/> keeps the database's tables on the
/// MVCC row store — overlapping writers, snapshot readers, per-row first-committer-wins conflicts, transactions on
/// the MVCC store (2.3.20) — in the directory layout only. SharpCoreDB 2.3.19 carries <c>ConcurrencyMode</c>
/// through the ADO.NET provider, records the multi-writer layout (<c>mvcc.layout</c>) and refuses a single-writer
/// open of a multi-writer directory; 2.3.20 refuses opening a single-writer directory as MultiWriter (convert it
/// with DatabaseFactory.ConvertToMultiWriter) and leaves the original database intact when it does.
/// </summary>
public enum LocalConcurrencyMode
{
    /// <summary>Default: one writer at a time (the existing engine, directory or single-file layout).</summary>
    SingleWriter = 0,

    /// <summary>MVCC row store with overlapping writers; directory layout only.</summary>
    MultiWriter = 1
}

/// <summary>
/// Internal registry entry. <see cref="Session"/> contains credentials and must never be serialized
/// to a client response; use <see cref="ConnectionDescriptor"/> for UI/API data.
/// </summary>
public sealed record class RegisteredConnection
{
    public required Guid Id { get; init; }

    public required ViewerSessionState Session { get; init; }

    public DateTimeOffset LastUsedUtc { get; init; } = DateTimeOffset.UtcNow;
}

public sealed class SetSafeModeRequest
{
    public bool Enabled { get; set; }
}

/// <summary>
/// Credential-free connection descriptor with the capability contract for that connection.
/// </summary>
public sealed record class ConnectionDescriptor
{
    public required Guid Id { get; init; }

    public required string Name { get; init; }

    public required ViewerConnectionMode ConnectionMode { get; init; }

    public required string DisplayTarget { get; init; }

    public string? LocalStorageMode { get; init; }

    public string? LocalSqlDialect { get; init; }

    public string? LocalSqliteRowIdMode { get; init; }

    public string? LocalConcurrencyMode { get; init; }

    public bool LocalReadOnly { get; init; }

    public bool SafeModeEnabled { get; init; } = true;

    public bool IsActive { get; init; }

    public DateTimeOffset ConnectedAtUtc { get; init; }

    public DateTimeOffset LastUsedUtc { get; init; }

    public required CapabilityContract Capabilities { get; init; }
}
