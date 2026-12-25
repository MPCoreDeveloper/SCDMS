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

    /// <summary>
    /// Loads one stored procedure for the inspector. SharpCoreDB 2.3.11 publishes procedures through
    /// the embedded provider and the gRPC <c>GetSchema</c> (issue #658).
    /// </summary>
    /// <param name="procedureName">Procedure name.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The procedure, or <see langword="null"/> when it does not exist.</returns>
    Task<CatalogProcedureDetails?> InspectProcedureAsync(
        string procedureName,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Loads one sequence for the inspector. SharpCoreDB 2.3.17 publishes sequences through the
    /// embedded provider and the gRPC <c>GetSchema</c> (issue #874).
    /// </summary>
    /// <param name="sequenceName">Sequence name.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The sequence, or <see langword="null"/> when it does not exist.</returns>
    Task<CatalogSequenceDetails?> InspectSequenceAsync(
        string sequenceName,
        CancellationToken cancellationToken = default);
}
