using Scdms.Models;

namespace Scdms.Services;

/// <summary>
/// Converts the active <b>local</b> database between the directory (multi-file) and single-file
/// (<c>.scdb</c>) layouts. SharpCoreDB 2.3.9 replaced the old block copy — which produced an empty
/// database — with a logical copy: the source is opened, its schema replayed as DDL (tables with their
/// CHECK constraints and column extras, then indexes, views and procedures) and the rows copied with SQL,
/// so every constraint, default and codec behaves as in a freshly created database. The source is never
/// modified, and the engine refuses an existing target.
/// </summary>
public interface IDatabaseStorageConversionService
{
    /// <summary>
    /// Converts the active local database to the layout its target path implies.
    /// </summary>
    /// <param name="targetPath">New database path; must not exist yet.</param>
    /// <param name="targetPassword">Master password for the new database.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The conversion result, including what the engine copied.</returns>
    /// <exception cref="InvalidOperationException">
    /// The active session is a server connection, or it is read-only, or no local path is known.
    /// </exception>
    Task<DatabaseConversionOutcome> ConvertAsync(
        string targetPath,
        string targetPassword,
        CancellationToken cancellationToken = default);
}
