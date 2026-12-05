using Scdms.Models;

namespace Scdms.Services;

/// <summary>
/// Streams a query result into a temporary spool file for a later browser download.
/// </summary>
public interface IQueryExportService
{
    Task<SpooledExport> CreateAsync(
        ExportSource source,
        ExportFormat format,
        CancellationToken cancellationToken = default);

    void Delete(SpooledExport export);
}
