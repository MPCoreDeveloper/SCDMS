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

    /// <summary>
    /// Gets one page of rows with an offset and typed filters. Columns and operators are validated
    /// against live metadata and an allowlist; filter values are bound as parameters, so the browser
    /// never contributes SQL text.
    /// </summary>
    /// <param name="tableName">Table to preview.</param>
    /// <param name="limit">Requested row count; the implementation clamps this to a safe maximum.</param>
    /// <param name="orderBy">Optional column to sort by; defaults to the first visible column.</param>
    /// <param name="descending">Whether the preview order is descending.</param>
    /// <param name="offset">Rows to skip before the page starts; negative values are treated as zero.</param>
    /// <param name="filters">Optional column filters combined with <c>AND</c>.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The preview, or <see langword="null"/> when the table does not exist.</returns>
    Task<TableDataPage?> GetPageAsync(
        string tableName,
        int limit,
        string? orderBy,
        bool descending,
        int offset,
        IReadOnlyList<TableDataFilter>? filters,
        CancellationToken cancellationToken = default);
}
