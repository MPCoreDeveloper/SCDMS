using System.Globalization;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Options;
using Scdms.Models;

namespace Scdms.Services;

/// <summary>
/// Builds safe table previews on top of the shared execution pipeline. The preview is bounded,
/// supports offset paging and typed <c>AND</c>-combined filters, and reports whether more rows
/// exist; staged editing is layered on the same row-identity metadata.
/// </summary>
public sealed class TableDataService(
    IMetadataService metadataService,
    IViewerQueryService queryService,
    IViewerConnectionService connectionService,
    IOptions<ScdmsOptions> options) : ITableDataService
{
    public const int MaxPreviewRows = 200;

    /// <summary>Maximum number of column filters one preview accepts.</summary>
    public const int MaxFilters = 10;

    private const char LikeEscapeCharacter = '~';

    private static readonly Dictionary<string, string> FilterOperators = new(StringComparer.OrdinalIgnoreCase)
    {
        ["eq"] = "eq",
        ["ne"] = "ne",
        ["lt"] = "lt",
        ["lte"] = "lte",
        ["gt"] = "gt",
        ["gte"] = "gte",
        ["contains"] = "contains",
        ["startsWith"] = "startsWith",
        ["endsWith"] = "endsWith",
        ["isNull"] = "isNull",
        ["isNotNull"] = "isNotNull"
    };

    private static readonly Dictionary<string, string> ComparisonOperators = new(StringComparer.Ordinal)
    {
        ["eq"] = "=",
        ["ne"] = "<>",
        ["lt"] = "<",
        ["lte"] = "<=",
        ["gt"] = ">",
        ["gte"] = ">="
    };

    private readonly IMetadataService _metadataService = metadataService;
    private readonly IViewerQueryService _queryService = queryService;
    private readonly IViewerConnectionService _connectionService = connectionService;
    private readonly ScdmsOptions _options = options.Value;

    /// <inheritdoc />
    public Task<TableDataPage?> GetPageAsync(
        string tableName,
        int limit,
        string? orderBy,
        bool descending,
        CancellationToken cancellationToken = default) =>
        GetPageAsync(tableName, limit, orderBy, descending, offset: 0, filters: null, cancellationToken);

    /// <inheritdoc />
    public async Task<TableDataPage?> GetPageAsync(
        string tableName,
        int limit,
        string? orderBy,
        bool descending,
        int offset,
        IReadOnlyList<TableDataFilter>? filters,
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
        int pageOffset = Math.Max(0, offset);
        IReadOnlyList<TableDataFilter> normalizedFilters = NormalizeFilters(filters, visibleColumns);
        var parameters = new Dictionary<string, object?>(StringComparer.Ordinal);
        string whereClause = BuildFilterSql(normalizedFilters, visibleColumns, parameters);

        string sql = BuildPreviewSql(
            metadata.Name,
            selectColumns,
            orderColumn.Name,
            descending,
            pageLimit + 1,
            pageOffset,
            whereClause);
        QueryExecutionResult result = await _queryService
            .ExecuteAsync(
                new QueryExecutionRequest
                {
                    Sql = sql,
                    ParametersJson = parameters.Count == 0
                        ? string.Empty
                        : JsonSerializer.Serialize(parameters),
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
                IsAutoIncrement = column.IsAutoIncrement,
                IsGenerated = column.IsGenerated,
                IdentityGeneration = column.IdentityGeneration,
                // SharpCoreDB 2.3.17 refuses a write to a computed column, so the grid never offers one.
                IsEditable = !IsIdentityColumn(identityColumns, column.Name) && !column.IsGenerated
            })],
            Rows = rows,
            IdentityColumns = identityColumns,
            RowKeys = rowKeys,
            Limit = pageLimit,
            Offset = pageOffset,
            OrderBy = orderColumn.Name,
            Descending = descending,
            Filters = normalizedFilters,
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

    /// <summary>
    /// Validates the requested filters against the visible columns and the operator allowlist and
    /// returns them in canonical spelling. The browser never supplies SQL, a column outside the table
    /// or an unknown operator.
    /// </summary>
    private static IReadOnlyList<TableDataFilter> NormalizeFilters(
        IReadOnlyList<TableDataFilter>? filters,
        IReadOnlyList<TableColumnMetadata> visibleColumns)
    {
        if (filters is null || filters.Count == 0)
        {
            return [];
        }

        if (filters.Count > MaxFilters)
        {
            throw new ArgumentException(
                $"A table preview accepts at most {MaxFilters} filters.",
                nameof(filters));
        }

        var normalized = new List<TableDataFilter>(filters.Count);
        foreach (TableDataFilter filter in filters)
        {
            ArgumentNullException.ThrowIfNull(filter);
            if (string.IsNullOrWhiteSpace(filter.Column))
            {
                throw new ArgumentException("A filter needs a column name.", nameof(filters));
            }

            TableColumnMetadata column = visibleColumns.FirstOrDefault(candidate =>
                    string.Equals(candidate.Name, filter.Column.Trim(), StringComparison.OrdinalIgnoreCase))
                ?? throw new ArgumentException(
                    $"Filter column '{filter.Column}' is not part of the selected table.",
                    nameof(filters));

            string operatorName = FilterOperators.TryGetValue(filter.Operator?.Trim() ?? string.Empty, out string? canonical)
                ? canonical
                : throw new ArgumentException(
                    $"Filter operator '{filter.Operator}' is not supported. Use eq, ne, lt, lte, gt, gte, "
                    + "contains, startsWith, endsWith, isNull or isNotNull.",
                    nameof(filters));

            bool isNullOperator = operatorName is "isNull" or "isNotNull";
            if (!isNullOperator && filter.Value is null)
            {
                throw new ArgumentException(
                    $"Filter '{operatorName}' on '{column.Name}' needs a value.",
                    nameof(filters));
            }

            normalized.Add(new TableDataFilter
            {
                Column = column.Name,
                Operator = operatorName,
                Value = isNullOperator ? null : filter.Value
            });
        }

        return normalized;
    }


    /// <summary>
    /// Builds the parameterized <c>WHERE</c> clause for the validated filters. Every value is a bound
    /// parameter; identifiers are quoted only after the metadata validation in <see cref="NormalizeFilters"/>.
    /// </summary>
    private static string BuildFilterSql(
        IReadOnlyList<TableDataFilter> filters,
        IReadOnlyList<TableColumnMetadata> visibleColumns,
        IDictionary<string, object?> parameters)
    {
        if (filters.Count == 0)
        {
            return string.Empty;
        }

        var clauses = new List<string>(filters.Count);
        for (var index = 0; index < filters.Count; index++)
        {
            TableDataFilter filter = filters[index];
            TableColumnMetadata column = visibleColumns.First(candidate =>
                string.Equals(candidate.Name, filter.Column, StringComparison.OrdinalIgnoreCase));
            string quotedColumn = QuoteIdentifier(column.Name);

            if (filter.Operator == "isNull")
            {
                clauses.Add($"{quotedColumn} IS NULL");
                continue;
            }

            if (filter.Operator == "isNotNull")
            {
                clauses.Add($"{quotedColumn} IS NOT NULL");
                continue;
            }

            string parameterName = $"@f{index.ToString(CultureInfo.InvariantCulture)}";
            string value = filter.Value ?? string.Empty;
            if (filter.Operator is "contains" or "startsWith" or "endsWith")
            {
                parameters[parameterName] = BuildLikePattern(filter.Operator, value);
                clauses.Add($"{quotedColumn} LIKE {parameterName} ESCAPE '{LikeEscapeCharacter}'");
                continue;
            }

            parameters[parameterName] = ConvertFilterValue(value, column.DataType, column.Name);
            clauses.Add($"{quotedColumn} {ComparisonOperators[filter.Operator]} {parameterName}");
        }

        return string.Join(" AND ", clauses);
    }

    private static string BuildLikePattern(string operatorName, string value)
    {
        string escape = LikeEscapeCharacter.ToString();
        string escaped = value
            .Replace(escape, escape + escape, StringComparison.Ordinal)
            .Replace("%", escape + "%", StringComparison.Ordinal)
            .Replace("_", escape + "_", StringComparison.Ordinal);
        return operatorName switch
        {
            "startsWith" => $"{escaped}%",
            "endsWith" => $"%{escaped}",
            _ => $"%{escaped}%"
        };
    }


    /// <summary>
    /// Converts a filter value to the column's CLR type so the bound parameter compares with the stored
    /// value instead of comparing text. Unknown types (text, dates, GUID, JSON, …) stay strings.
    /// </summary>
    private static object ConvertFilterValue(string value, string dataType, string columnName)
    {
        string normalized = dataType.Trim().ToUpperInvariant();
        if (normalized.StartsWith("INT", StringComparison.Ordinal)
            || normalized.StartsWith("BIGINT", StringComparison.Ordinal)
            || normalized.StartsWith("SMALLINT", StringComparison.Ordinal)
            || normalized.StartsWith("TINYINT", StringComparison.Ordinal))
        {
            return long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out long integer)
                ? integer
                : throw InvalidFilterValue(columnName, "an integer", value);
        }

        if (normalized.StartsWith("REAL", StringComparison.Ordinal)
            || normalized.StartsWith("DOUBLE", StringComparison.Ordinal)
            || normalized.StartsWith("FLOAT", StringComparison.Ordinal))
        {
            return double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out double number)
                ? number
                : throw InvalidFilterValue(columnName, "a number", value);
        }

        if (normalized.StartsWith("DECIMAL", StringComparison.Ordinal)
            || normalized.StartsWith("NUMERIC", StringComparison.Ordinal))
        {
            return decimal.TryParse(value, NumberStyles.Number, CultureInfo.InvariantCulture, out decimal number)
                ? number
                : throw InvalidFilterValue(columnName, "a decimal number", value);
        }

        if (normalized.StartsWith("BOOL", StringComparison.Ordinal))
        {
            if (bool.TryParse(value, out bool boolean))
            {
                return boolean;
            }

            if (value is "1" or "0")
            {
                return value == "1";
            }

            throw InvalidFilterValue(columnName, "true/false or 1/0", value);
        }

        return value;
    }

    private static ArgumentException InvalidFilterValue(string columnName, string expected, string value) =>
        new($"Filter on column '{columnName}' expects {expected}; received '{value}'.");


    private static string BuildPreviewSql(
        string tableName,
        IReadOnlyList<TableColumnMetadata> columns,
        string orderBy,
        bool descending,
        int limit,
        int offset,
        string whereClause)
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
        if (whereClause.Length > 0)
        {
            builder.Append(" WHERE ").Append(whereClause);
        }

        builder.Append(" ORDER BY ").Append(QuoteIdentifier(orderBy));
        builder.Append(descending ? " DESC" : " ASC");
        builder.Append(" LIMIT ").Append(limit.ToString(CultureInfo.InvariantCulture));
        if (offset > 0)
        {
            builder.Append(" OFFSET ").Append(offset.ToString(CultureInfo.InvariantCulture));
        }

        return builder.ToString();
    }

    private static string QuoteIdentifier(string identifier) =>
        string.Concat("\"", identifier.Replace("\"", "\"\"", StringComparison.Ordinal), "\"");
}
