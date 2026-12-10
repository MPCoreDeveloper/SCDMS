using Scdms.Models;

namespace Scdms.Services;

/// <summary>
/// Provides schema metadata for the active web viewer session.
/// </summary>
public interface IMetadataService
{
    /// <summary>
    /// Gets table names for the active database. Views are deliberately excluded: the data grid edits
    /// rows by primary key or row locator, which a view does not have.
    /// </summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>An ordered table-name list.</returns>
    Task<IReadOnlyList<string>> GetTableNamesAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Gets every catalog object (tables and views) for the object explorer and Open Anything.
    /// </summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Objects ordered by name, each tagged table or view.</returns>
    Task<IReadOnlyList<DatabaseObjectMetadata>> GetObjectsAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Gets metadata for a selected table or view.
    /// </summary>
    /// <param name="tableName">Table or view name.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Selected object metadata, or <see langword="null"/> when the object is unavailable.</returns>
    Task<TableMetadata?> GetTableMetadataAsync(string tableName, CancellationToken cancellationToken = default);
}
