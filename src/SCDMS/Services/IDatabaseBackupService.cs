using Scdms.Models;

namespace Scdms.Services;

/// <summary>
/// Creates, lists and restores backups of the active connection. SharpCoreDB 2.3.11 exposed both halves
/// SCDMS was waiting for: the embedded API (<c>DatabaseFactory.CreateBackup</c>, issue #660) and a typed
/// client wrapper over the server's backup RPCs (<c>SharpCoreDBConnection.ListBackupsAsync</c> /
/// <c>StartBackupAsync</c> / <c>RestoreBackupAsync</c>, issue #659).
/// </summary>
/// <remarks>
/// The two routes are deliberately asymmetric, because the engine's guarantees differ:
/// a <b>local</b> backup produces a new portable database (nothing is overwritten, so a "restore" is
/// simply connecting to it), while a <b>server</b> restore replaces the database's files and is
/// destructive — the server validates the result and rolls it back when validation fails.
/// </remarks>
public interface IDatabaseBackupService
{
    /// <summary>
    /// Lists the backups the active connection can see. A local connection lists the databases in
    /// SCDMS's backups folder; a server connection asks the server, which may refuse a non-administrator.
    /// </summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The backups plus which actions the connection may still take.</returns>
    /// <exception cref="InvalidOperationException">No active connection is available.</exception>
    Task<DatabaseBackupList> ListAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Creates a backup of the active database.
    /// </summary>
    /// <param name="request">Local path/password/mode, or the server's kind and delta base.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The outcome; on failure the target was removed and nothing changed.</returns>
    /// <exception cref="InvalidOperationException">
    /// No active connection, a read-only local connection, or a local restore was attempted.
    /// </exception>
    /// <exception cref="ArgumentException">The request is incomplete for the active connection mode.</exception>
    Task<DatabaseBackupOutcome> CreateAsync(DatabaseBackupRequest request, CancellationToken cancellationToken = default);

    /// <summary>
    /// Restores a server backup. Destructive: the server replaces the database's files, validates the
    /// result and rolls the restore back when validation fails.
    /// </summary>
    /// <param name="request">The backup id plus the Safe Mode confirmation.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>What the server did, reported unchanged.</returns>
    /// <exception cref="InvalidOperationException">
    /// No active connection, a local connection (a local restore is "open the backup"), or no confirmation.
    /// </exception>
    /// <exception cref="ArgumentException">The backup id is missing.</exception>
    Task<DatabaseRestoreOutcome> RestoreAsync(DatabaseRestoreRequest request, CancellationToken cancellationToken = default);
}
