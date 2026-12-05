using Scdms.Models;

namespace Scdms.Services;

/// <summary>
/// Reads bounded, read-only table previews for the active connection.
/// </summary>
public interface ITableDataService
{
    /// <summary>
    /// Gets a bounded page of rows from one table. Table and column names are validated against
    /// live metadata and quoted before they reach the SQL builder.
    /// </summary>
    /// <param name="tableName">Table to preview.</param>
    /// <param name="limit">Requested row count; the implementation clamps this to a safe maximum.</param>
    /// <param name="orderBy">Optional column to sort by; defaults to the first visible column.</param>
    /// <param name="descending">Whether the preview order is descending.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The preview, or <see langword="null"/> when the table does not exist.</returns>
    Task<TableDataPage?> GetPageAsync(
        string tableName,
        int limit,
        string? orderBy,
        bool descending,
        CancellationToken cancellationToken = default);
}
