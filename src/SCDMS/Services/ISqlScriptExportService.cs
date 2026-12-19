using Scdms.Models;

namespace Scdms.Services;

/// <summary>
/// Exports the active database as a SQL script (schema and/or data) in one export dialect, spooled
/// to disk so the response streams without holding the whole script in memory.
/// </summary>
public interface ISqlScriptExportService
{
    /// <summary>Builds the script into a spool file and returns its location and counts.</summary>
    /// <param name="request">Dialect and section selection.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The spooled export.</returns>
    Task<SpooledSqlExport> CreateAsync(SqlScriptExportRequest request, CancellationToken cancellationToken = default);

    /// <summary>Deletes the spool file after the response has been copied.</summary>
    /// <param name="export">The export to clean up.</param>
    void Delete(SpooledSqlExport export);
}