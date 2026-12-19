using Scdms.Models;

namespace Scdms.Services;

/// <summary>
/// Validates a table design and turns it into runnable DDL, and creates the designed table on the
/// active connection.
/// </summary>
public interface ITableDesignerService
{
    /// <summary>
    /// Validates the design against live metadata and returns the generated <c>CREATE TABLE</c> and
    /// <c>CREATE INDEX</c> statements. Read-only: nothing is executed.
    /// </summary>
    /// <param name="request">The designed table.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The script plus every validation error that would block creation.</returns>
    Task<TableDesignPreview> PreviewAsync(TableDesignRequest request, CancellationToken cancellationToken = default);

    /// <summary>
    /// Validates the design and runs the generated script through the shared execution pipeline on the
    /// active connection. Validation failures are returned, not thrown.
    /// </summary>
    /// <param name="request">The designed table.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The outcome with the executed statement count and duration.</returns>
    Task<TableDesignOutcome> CreateAsync(TableDesignRequest request, CancellationToken cancellationToken = default);
}