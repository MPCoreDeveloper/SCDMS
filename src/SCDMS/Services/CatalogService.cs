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
        IReadOnlyList<string> tables = await _metadataService
            .GetTableNamesAsync(cancellationToken)
            .ConfigureAwait(false);
        string? normalized = string.IsNullOrWhiteSpace(query) ? null : query.Trim();

        return [.. tables
            .Where(table => normalized is null
                || table.Contains(normalized, StringComparison.OrdinalIgnoreCase))
            .Take(MaxSearchResults)
            .Select(table => new CatalogObjectInfo
            {
                Kind = "table",
                Name = table,
                Detail = "Table"
            })];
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
                DefaultExpression = column.DefaultExpression
            })],
            PrimaryKeyColumns = metadata.PrimaryKeyColumns,
            UniqueConstraints = metadata.UniqueConstraints,
            RowIdColumn = metadata.RowIdColumn,
            Indexes = metadata.Indexes,
            Triggers = metadata.Triggers,
            Ddl = metadata.Ddl,
            DdlIsApproximate = true
        };
    }
}
