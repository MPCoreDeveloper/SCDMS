using Scdms.Models;

namespace Scdms.Services;

/// <summary>
/// Applies a staged table changeset atomically on the active local connection.
/// </summary>
public interface ITableDataEditService
{
    /// <summary>
    /// Applies inserts, updates and deletes inside one provider transaction.
    /// </summary>
    /// <param name="tableName">Target table.</param>
    /// <param name="request">Staged changeset.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Applied change counts.</returns>
    Task<TableChangesetResult> ApplyAsync(
        string tableName,
        TableChangesetRequest request,
        CancellationToken cancellationToken = default);
}
