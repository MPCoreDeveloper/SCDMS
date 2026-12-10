using System.Globalization;
using System.Text;
using Microsoft.Extensions.Options;
using Scdms.Models;

namespace Scdms.Services;

/// <summary>
/// Builds safe table previews on top of the shared execution pipeline. The preview is bounded and
/// reports whether more rows exist; staged editing is layered on the same row-identity metadata.
/// </summary>
public sealed class TableDataService(
    IMetadataService metadataService,
    IViewerQueryService queryService,
    IViewerConnectionService connectionService,
    IOptions<ScdmsOptions> options) : ITableDataService
{
    public const int MaxPreviewRows = 200;

    private readonly IMetadataService _metadataService = metadataService;
    private readonly IViewerQueryService _queryService = queryService;
    private readonly IViewerConnectionService _connectionService = connectionService;
    private readonly ScdmsOptions _options = options.Value;

    /// <inheritdoc />
    public async Task<TableDataPage?> GetPageAsync(
        string tableName,
        int limit,
        string? orderBy,
        bool descending,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(tableName);

        var metadata = await _metadataService
            .GetTableMetadataAsync(tableName.Trim(), cancellationToken)
            .ConfigureAwait(false);
        if (metadata is null)
        {
            return null;
        }

        ViewerSessionState session = _connectionService.GetCurrentSession()
            ?? throw new InvalidOperationException("No active database connection is available.");

        var allColumns = metadata.Columns.ToList();
        IReadOnlyList<string> identityColumns = ResolveIdentityColumns(metadata);
        IEnumerable<string> missingIdentityColumns = identityColumns.Where(identity =>
            !allColumns.Any(column => string.Equals(column.Name, identity, StringComparison.OrdinalIgnoreCase)));
        foreach (string identity in missingIdentityColumns)
        {
            // GetColumns omits the hidden _rowid, but it is still selectable as the row locator.
            allColumns.Add(new TableColumnMetadata
            {
                Name = identity,
                DataType = "TEXT",
                IsHidden = true
            });
        }

        TableColumnMetadata[] visibleColumns = [.. allColumns.Where(static column => !column.IsHidden)];
        if (visibleColumns.Length == 0)
        {
            throw new ArgumentException("The selected table has no visible columns.", nameof(tableName));
        }

        var selectColumns = new List<TableColumnMetadata>(visibleColumns);
        foreach (string identity in identityColumns)
        {
            TableColumnMetadata identityColumn = allColumns.First(column =>
                string.Equals(column.Name, identity, StringComparison.OrdinalIgnoreCase));
            if (!selectColumns.Any(column => string.Equals(column.Name, identity, StringComparison.OrdinalIgnoreCase)))
            {
                selectColumns.Add(identityColumn);
            }
        }

        TableColumnMetadata orderColumn = ResolveOrderColumn(visibleColumns, allColumns, orderBy, identityColumns);
        int pageLimit = Math.Clamp(
            limit <= 0 ? 100 : limit,
            1,
            Math.Min(MaxPreviewRows, Math.Max(1, _options.ResultRowLimit)));

        string sql = BuildPreviewSql(metadata.Name, selectColumns, orderColumn.Name, descending, pageLimit + 1);
        QueryExecutionResult result = await _queryService
            .ExecuteAsync(
                new QueryExecutionRequest
                {
                    Sql = sql,
                    ConfirmDestructive = false
                },
                cancellationToken)
            .ConfigureAwait(false);

        IReadOnlyList<QueryResultRow> returnedRows = result.Rows;
        IReadOnlyList<IReadOnlyList<string?>> rows = [.. returnedRows
            .Take(pageLimit)
            .Select(row => (IReadOnlyList<string?>)row.Values.Take(visibleColumns.Length).ToArray())];
        IReadOnlyList<IReadOnlyDictionary<string, string?>> rowKeys = [.. returnedRows
            .Take(pageLimit)
            .Select(row => BuildRowKey(row, selectColumns, identityColumns))];

        bool writable = session.ConnectionMode == ViewerConnectionMode.Server
            || (session.ConnectionMode == ViewerConnectionMode.Local && !session.LocalReadOnly);
        bool editingSupported = writable && identityColumns.Count > 0;

        return new TableDataPage
        {
            Table = metadata.Name,
            Columns = [.. visibleColumns.Select(column => new TableDataColumn
            {
                Name = column.Name,
                DataType = column.DataType,
                IsNullable = column.IsNullable,
                IsPrimaryKey = IsIdentityColumn(identityColumns, column.Name),
                IsIdentity = IsIdentityColumn(identityColumns, column.Name),
                IsEditable = !IsIdentityColumn(identityColumns, column.Name)
            })],
            Rows = rows,
            IdentityColumns = identityColumns,
            RowKeys = rowKeys,
            Limit = pageLimit,
            OrderBy = orderColumn.Name,
            Descending = descending,
            HasMore = result.Truncated || returnedRows.Count > pageLimit,
            DurationMs = result.ExecutionTimeMs,
            Truncated = result.Truncated,
            EditingSupported = editingSupported,
            EditingReason = editingSupported ? null : BuildEditingReason(session, identityColumns, metadata.IsView)
        };
    }

    private static bool IsIdentityColumn(IReadOnlyList<string> identityColumns, string columnName) =>
        identityColumns.Any(identity => string.Equals(identity, columnName, StringComparison.OrdinalIgnoreCase));

    private static IReadOnlyList<string> ResolveIdentityColumns(TableMetadata metadata)
    {
        if (metadata.PrimaryKeyColumns.Count > 0)
        {
            return metadata.PrimaryKeyColumns;
        }

        return string.IsNullOrWhiteSpace(metadata.RowIdColumn)
            ? []
            : [metadata.RowIdColumn];
    }

    private static string BuildEditingReason(
        ViewerSessionState session,
        IReadOnlyList<string> identityColumns,
        bool isView)
    {
        if (isView)
        {
            return "A view is read-only; edit the underlying table instead.";
        }

        if (identityColumns.Count == 0)
        {
            return "This table has no primary key or documented row locator, so a row cannot be identified safely.";
        }

        if (session.ConnectionMode == ViewerConnectionMode.Local && session.LocalReadOnly)
        {
            return "This connection is read-only.";
        }

        return "Staged editing is not available for this connection mode.";
    }

    private static IReadOnlyDictionary<string, string?> BuildRowKey(
        QueryResultRow row,
        IReadOnlyList<TableColumnMetadata> selectColumns,
        IReadOnlyList<string> identityColumns)
    {
        var key = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        foreach (string identity in identityColumns)
        {
            int index = -1;
            for (var columnIndex = 0; columnIndex < selectColumns.Count; columnIndex++)
            {
                if (string.Equals(selectColumns[columnIndex].Name, identity, StringComparison.OrdinalIgnoreCase))
                {
                    index = columnIndex;
                    break;
                }
            }

            key[identity] = index >= 0 ? row.Values.ElementAtOrDefault(index) : null;
        }

        return key;
    }

    private static TableColumnMetadata ResolveOrderColumn(
        IReadOnlyList<TableColumnMetadata> visibleColumns,
        IReadOnlyList<TableColumnMetadata> allColumns,
        string? orderBy,
        IReadOnlyList<string> identityColumns)
    {
        if (!string.IsNullOrWhiteSpace(orderBy))
        {
            return visibleColumns.FirstOrDefault(column =>
                    string.Equals(column.Name, orderBy.Trim(), StringComparison.OrdinalIgnoreCase))
                ?? throw new ArgumentException(
                    $"Sort column '{orderBy}' is not part of the selected table.",
                    nameof(orderBy));
        }

        if (identityColumns.Count > 0)
        {
            TableColumnMetadata? identityColumn = allColumns.FirstOrDefault(column =>
                string.Equals(column.Name, identityColumns[0], StringComparison.OrdinalIgnoreCase));
            if (identityColumn is not null)
            {
                return identityColumn;
            }
        }

        return visibleColumns[0];
    }

    private static string BuildPreviewSql(
        string tableName,
        IReadOnlyList<TableColumnMetadata> columns,
        string orderBy,
        bool descending,
        int limit)
    {
        var builder = new StringBuilder("SELECT ");
        for (var index = 0; index < columns.Count; index++)
        {
            if (index > 0)
            {
                builder.Append(", ");
            }

            builder.Append(QuoteIdentifier(columns[index].Name));
        }

        builder.Append(" FROM ").Append(QuoteIdentifier(tableName));
        builder.Append(" ORDER BY ").Append(QuoteIdentifier(orderBy));
        builder.Append(descending ? " DESC" : " ASC");
        builder.Append(" LIMIT ").Append(limit.ToString(CultureInfo.InvariantCulture));
        return builder.ToString();
    }

    private static string QuoteIdentifier(string identifier) =>
        string.Concat("\"", identifier.Replace("\"", "\"\"", StringComparison.Ordinal), "\"");
}
