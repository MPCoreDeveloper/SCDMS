using Scdms.Models;

namespace Scdms.Services;

/// <summary>
/// Maps metadata service results into credential-free Studio catalog payloads.
/// </summary>
public sealed class CatalogService(IMetadataService metadataService) : ICatalogService
{
    private const int MaxSearchResults = 200;

    private readonly IMetadataService _metadataService = metadataService;

    public async Task<IReadOnlyList<CatalogObjectInfo>> SearchAsync(
        string? query,
        CancellationToken cancellationToken = default)
    {
        IReadOnlyList<DatabaseObjectMetadata> objects = await _metadataService
            .GetObjectsAsync(cancellationToken)
            .ConfigureAwait(false);
        string? normalized = string.IsNullOrWhiteSpace(query) ? null : query.Trim();

        return [.. objects
            .Where(item => normalized is null
                || item.Name.Contains(normalized, StringComparison.OrdinalIgnoreCase))
            .Take(MaxSearchResults)
            .Select(item => new CatalogObjectInfo
            {
                Kind = ToCatalogKind(item),
                Name = item.Name,
                Detail = ToCatalogDetail(item)
            })];
    }

    /// <summary>Open Anything's kind spelling; the metadata route reports the engine's own casing.</summary>
    private static string ToCatalogKind(DatabaseObjectMetadata item) =>
        string.Equals(item.Kind, DatabaseObjectKinds.Procedure, StringComparison.OrdinalIgnoreCase)
            ? "procedure"
            : string.Equals(item.Kind, DatabaseObjectKinds.Sequence, StringComparison.OrdinalIgnoreCase)
                ? "sequence"
                : item.IsView ? "view" : "table";

    private static string ToCatalogDetail(DatabaseObjectMetadata item) =>
        string.Equals(item.Kind, DatabaseObjectKinds.Procedure, StringComparison.OrdinalIgnoreCase)
            ? "Stored procedure"
            : string.Equals(item.Kind, DatabaseObjectKinds.Sequence, StringComparison.OrdinalIgnoreCase)
                ? "Sequence"
                : item.IsView ? "View" : "Table";

    public async Task<CatalogSequenceDetails?> InspectSequenceAsync(
        string sequenceName,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sequenceName);

        IReadOnlyList<SequenceMetadata> sequences = await _metadataService
            .GetSequencesAsync(cancellationToken)
            .ConfigureAwait(false);
        SequenceMetadata? sequence = sequences.FirstOrDefault(candidate =>
            string.Equals(candidate.Name, sequenceName, StringComparison.OrdinalIgnoreCase));
        if (sequence is null)
        {
            return null;
        }

        return new CatalogSequenceDetails
        {
            Name = sequence.Name,
            StartWith = sequence.StartWith,
            IncrementBy = sequence.IncrementBy,
            CurrentValue = sequence.CurrentValue,
            Ddl = SqlScriptWriter.BuildSequenceStatement(
                sequence,
                SqlExportDialect.Parse(SqlExportDialect.Ansi)).Statement
                ?? string.Empty,
            DdlIsApproximate = false
        };
    }

    public async Task<CatalogTableDetails?> InspectAsync(
        string tableName,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(tableName);

        TableMetadata? metadata = await _metadataService
            .GetTableMetadataAsync(tableName, cancellationToken)
            .ConfigureAwait(false);
        if (metadata is null)
        {
            return null;
        }

        return new CatalogTableDetails
        {
            Name = metadata.Name,
            Kind = metadata.Kind,
            Definition = metadata.Definition,
            IsMaterialized = metadata.IsMaterialized,
            Columns = [.. metadata.Columns.Select(column => new CatalogColumnInfo
            {
                Name = column.Name,
                DataType = column.DataType,
                IsNullable = column.IsNullable,
                IsHidden = column.IsHidden,
                IsPrimaryKey = column.IsPrimaryKey,
                IsUnique = column.IsUnique,
                IsAutoIncrement = column.IsAutoIncrement,
                DefaultValue = column.DefaultValue,
                DefaultExpression = column.DefaultExpression,
                IsGenerated = column.IsGenerated,
                GenerationExpression = column.GenerationExpression,
                GeneratedStorage = column.GeneratedStorage,
                IsIdentity = column.IsIdentity,
                IdentityGeneration = column.IdentityGeneration,
                IdentityStart = column.IdentityStart,
                IdentityIncrement = column.IdentityIncrement
            })],
            PrimaryKeyColumns = metadata.PrimaryKeyColumns,
            UniqueConstraints = metadata.UniqueConstraints,
            RowIdColumn = metadata.RowIdColumn,
            Indexes = metadata.Indexes,
            IndexDefinitions = metadata.IndexDefinitions,
            Triggers = metadata.Triggers,
            Constraints = metadata.Constraints,
            Ddl = metadata.Ddl,
            DdlIsApproximate = metadata.DdlIsApproximate
        };
    }

    public async Task<CatalogProcedureDetails?> InspectProcedureAsync(
        string procedureName,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(procedureName);

        ProcedureMetadata? procedure = await _metadataService
            .GetProcedureAsync(procedureName, cancellationToken)
            .ConfigureAwait(false);

        return procedure is null
            ? null
            : new CatalogProcedureDetails
            {
                Name = procedure.Name,
                Parameters = procedure.Parameters,
                Body = procedure.Body,
                Ddl = procedure.Ddl,
                DdlIsApproximate = procedure.DdlIsApproximate
            };
    }
}
