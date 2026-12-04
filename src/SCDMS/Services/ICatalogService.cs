using Scdms.Models;

namespace Scdms.Services;

/// <summary>
/// Read-only catalog browsing for the Studio object explorer and Open Anything.
/// </summary>
public interface ICatalogService
{
    Task<IReadOnlyList<CatalogObjectInfo>> SearchAsync(
        string? query,
        CancellationToken cancellationToken = default);

    Task<CatalogTableDetails?> InspectAsync(
        string tableName,
        CancellationToken cancellationToken = default);
}
