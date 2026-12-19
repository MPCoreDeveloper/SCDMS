using Scdms.Models;

namespace Scdms.Services;

/// <summary>
/// Runs a SQL script file against the active connection: statements execute in order on one
/// dedicated connection and the import stops at the first failure, reporting where it stopped.
/// </summary>
public interface ISqlScriptImportService
{
    /// <summary>Imports the script described by the request.</summary>
    /// <param name="request">File name, script text and Safe Mode confirmation.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The import report.</returns>
    Task<SqlImportResult> ImportAsync(SqlImportRequest request, CancellationToken cancellationToken = default);
}