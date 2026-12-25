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
    /// Gets every catalog object (tables, views and stored procedures) for the object explorer and
    /// Open Anything.
    /// </summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Objects ordered by name, each tagged table, view or procedure.</returns>
    Task<IReadOnlyList<DatabaseObjectMetadata>> GetObjectsAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Gets the stored procedures of the active database. SharpCoreDB 2.3.11 publishes them on both
    /// routes (issue #658): the embedded provider's <c>GetProcedures</c> and the gRPC
    /// <c>GetSchema</c> procedures field.
    /// </summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Procedures ordered by name; empty when the database declares none.</returns>
    Task<IReadOnlyList<ProcedureMetadata>> GetProceduresAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Gets one stored procedure by name.
    /// </summary>
    /// <param name="procedureName">Procedure name.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The procedure, or <see langword="null"/> when it does not exist.</returns>
    Task<ProcedureMetadata?> GetProcedureAsync(string procedureName, CancellationToken cancellationToken = default);

    /// <summary>
    /// Gets the sequences of the active database. SharpCoreDB 2.3.17 publishes them on both routes
    /// (issue #874): the embedded provider's <c>IMetadataProvider.GetSequences</c> and the gRPC
    /// <c>GetSchema</c> sequences field (<c>include_sequences</c>).
    /// </summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Sequences ordered by name; empty when the database declares none or the engine is older.</returns>
    Task<IReadOnlyList<SequenceMetadata>> GetSequencesAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Gets the schemas of the active database (SharpCoreDB 2.3.17, issue #874): <c>public</c>, the
    /// engine's own schemas and every schema a table or sequence name implies. The embedded provider
    /// answers <c>GetSchemas()</c>; the gRPC route carries the same list on <c>SchemaResponse.schemas</c>.
    /// </summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Distinct schema names in case-insensitive order; at least <c>public</c>.</returns>
    Task<IReadOnlyList<string>> GetSchemasAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Gets metadata for a selected table or view.
    /// </summary>
    /// <param name="tableName">Table or view name.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Selected object metadata, or <see langword="null"/> when the object is unavailable.</returns>
    Task<TableMetadata?> GetTableMetadataAsync(string tableName, CancellationToken cancellationToken = default);
}
