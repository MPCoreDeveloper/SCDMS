namespace Scdms.Models;

/// <summary>
/// What a local backup copies (SharpCoreDB 2.3.11, issue #660). The engine names the mode because the
/// two give different guarantees: a logical copy is a portable, constraint-checked database built by
/// replaying schema and rows, a snapshot copies a matching single-file database verbatim.
/// </summary>
[System.Text.Json.Serialization.JsonConverter(typeof(System.Text.Json.Serialization.JsonStringEnumConverter<DatabaseBackupMode>))]
public enum DatabaseBackupMode
{
    LogicalCopy,
    Snapshot
}

/// <summary>
/// The kind of server backup (SharpCoreDB 2.3.11, issue #659). Mirrors the engine's typed
/// <c>BackupKind</c> instead of leaking the wire spelling <c>full|incremental|differential</c>.
/// </summary>
[System.Text.Json.Serialization.JsonConverter(typeof(System.Text.Json.Serialization.JsonStringEnumConverter<DatabaseBackupKind>))]
public enum DatabaseBackupKind
{
    Full,
    Incremental,
    Differential
}

/// <summary>
/// Request to create a backup of the active connection. A local connection uses
/// <see cref="TargetPath"/>/<see cref="TargetPassword"/>/<see cref="Mode"/>; a server connection uses
/// <see cref="Kind"/>/<see cref="BaseId"/> and lets the server choose where the backup lands.
/// </summary>
public sealed record class DatabaseBackupRequest
{
    /// <summary>
    /// Where a local backup goes; <see langword="null"/> uses
    /// <c>&lt;data root&gt;/Backups/&lt;database&gt;-&lt;timestamp&gt;.scdb</c>. A <c>.scdb</c>
    /// suffix means single-file, anything else means the directory layout.
    /// </summary>
    public string? TargetPath { get; init; }

    /// <summary>
    /// Master password for a local backup. <see langword="null"/> reuses the active connection's
    /// password, so the backup opens exactly like the database it copied.
    /// </summary>
    public string? TargetPassword { get; init; }

    /// <summary>Local copy mode; ignored for a server connection.</summary>
    public DatabaseBackupMode Mode { get; init; } = DatabaseBackupMode.LogicalCopy;

    /// <summary>Server backup kind; ignored for a local connection.</summary>
    public DatabaseBackupKind Kind { get; init; } = DatabaseBackupKind.Full;

    /// <summary>
    /// Server delta base: empty means "the newest backup" for an incremental, and a differential
    /// requires a full backup — the client refuses that locally instead of a guaranteed-failing round trip.
    /// </summary>
    public string? BaseId { get; init; }
}

/// <summary>
/// One backup the active connection can see. A local backup is a database SCDMS produced (its path and
/// size are facts from the filesystem); a server backup is the server's own descriptor.
/// </summary>
public sealed record class DatabaseBackupDescriptor
{
    /// <summary>Server-assigned id, or the file name of a local backup.</summary>
    public required string Id { get; init; }

    /// <summary>The database the backup was taken from.</summary>
    public required string Database { get; init; }

    /// <summary><c>local</c> or <c>server</c> — which route produced this entry.</summary>
    public required string Source { get; init; }

    /// <summary>
    /// For a local backup the copy mode, for a server backup the kind. Empty when the route does not
    /// report one.
    /// </summary>
    public string Kind { get; init; } = string.Empty;

    /// <summary>Full path of the backup, when the route reveals it.</summary>
    public string? Path { get; init; }

    public long SizeBytes { get; init; }

    public DateTimeOffset? CreatedUtc { get; init; }

    /// <summary>The backup a delta is measured against; <see langword="null"/> for a full backup.</summary>
    public string? BaseId { get; init; }
}

/// <summary>
/// The backups visible right now, plus what the active connection may still do with them. Restore is
/// only offered where the engine owns the target files (a server database), because a local restore is
/// "open the backup" — no destructive file swap is needed.
/// </summary>
public sealed record class DatabaseBackupList
{
    /// <summary><c>local</c> or <c>server</c>.</summary>
    public required string Source { get; init; }

    /// <summary>The active database the backups belong to.</summary>
    public required string Database { get; init; }

    public IReadOnlyList<DatabaseBackupDescriptor> Backups { get; init; } = [];

    /// <summary>Where local backups are collected by default (empty for a server connection).</summary>
    public string? Directory { get; init; }

    public bool CanCreate { get; init; }

    public bool CanRestore { get; init; }

    /// <summary>Why a backup action is unavailable, or <see langword="null"/> when it is available.</summary>
    public string? UnavailableReason { get; init; }
}

/// <summary>
/// Result of creating a backup. On failure the engine removed the target and nothing changed.
/// </summary>
public sealed record class DatabaseBackupOutcome
{
    public bool Success { get; init; }

    public string? Error { get; init; }

    /// <summary>The produced backup; <see langword="null"/> when nothing was produced.</summary>
    public DatabaseBackupDescriptor? Backup { get; init; }

    /// <summary>Tables a logical copy created; <c>0</c> for a snapshot or a server backup.</summary>
    public int TablesCopied { get; init; }

    /// <summary>Rows a logical copy inserted; <c>0</c> for a snapshot or a server backup.</summary>
    public long RowsCopied { get; init; }
}

/// <summary>
/// Request to restore a server backup. Restore is destructive — it replaces the database's files — and
/// the server validates the result and rolls it back when validation fails.
/// </summary>
public sealed record class DatabaseRestoreRequest
{
    /// <summary>
    /// The backup to restore. The endpoint also accepts it from the route, so a caller that uses
    /// <c>POST /api/database/backups/{id}/restore</c> only sends the confirmation.
    /// </summary>
    public string? BackupId { get; init; }

    /// <summary>
    /// Safe Mode confirmation. Restoring replaces the live database, so it is refused without it.
    /// </summary>
    public bool ConfirmDestructive { get; init; }
}

/// <summary>
/// What a server restore did, reported unchanged from the engine: whether it validated the restored
/// database and whether it rolled the restore back (in which case the live database is untouched).
/// </summary>
public sealed record class DatabaseRestoreOutcome
{
    public bool Success { get; init; }

    public string? Error { get; init; }

    public required string BackupId { get; init; }

    public string? Database { get; init; }

    public string? RestoredPath { get; init; }

    public long BytesRestored { get; init; }

    public bool Validated { get; init; }

    public bool RolledBack { get; init; }
}
