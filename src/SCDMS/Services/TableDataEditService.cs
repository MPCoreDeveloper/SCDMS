using System.Diagnostics;
using System.Globalization;
using Scdms.Models;

namespace Scdms.Services;

/// <summary>
/// Applies a staged table changeset on a dedicated connection — the embedded provider for a local
/// connection, the gRPC client for a server connection (server transactions are real since
/// SharpCoreDB 2.3.3). Every change runs inside one transaction; any validation, concurrency or
/// engine error rolls the whole set back.
/// </summary>
public sealed class TableDataEditService(
    IMetadataService metadataService,
    IViewerConnectionService connectionService) : ITableDataEditService
{
    private const int MaxChanges = 1000;

    private readonly IMetadataService _metadataService = metadataService;
    private readonly IViewerConnectionService _connectionService = connectionService;

    /// <inheritdoc />
    public async Task<TableChangesetResult> ApplyAsync(
        string tableName,
        TableChangesetRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(tableName);
        ArgumentNullException.ThrowIfNull(request);

        ViewerSessionState session = _connectionService.GetCurrentSession()
            ?? throw new InvalidOperationException("No active database connection is available.");
        bool isServer = session.ConnectionMode == ViewerConnectionMode.Server;
        if (!isServer && session.ConnectionMode != ViewerConnectionMode.Local)
        {
            throw new NotSupportedException(
                $"Staged editing is not supported for connection mode '{session.ConnectionMode}'.");
        }

        if (!isServer && session.LocalReadOnly)
        {
            throw new InvalidOperationException("The active connection is read-only.");
        }

        if (request.Changes.Count == 0)
        {
            throw new ArgumentException("The changeset contains no changes.", nameof(request));
        }

        if (request.Changes.Count > MaxChanges)
        {
            throw new ArgumentException(
                $"A changeset may contain at most {MaxChanges} changes.",
                nameof(request));
        }

        if (session.SafeModeEnabled && !request.ConfirmDestructive)
        {
            throw new InvalidOperationException(
                "Safe Mode is enabled. Confirm the destructive data edit before applying it.");
        }

        TableMetadata metadata = await _metadataService
            .GetTableMetadataAsync(tableName.Trim(), cancellationToken)
            .ConfigureAwait(false)
            ?? throw new ArgumentException($"Table '{tableName}' was not found.", nameof(tableName));

        if (metadata.IsView)
        {
            throw new InvalidOperationException(
                "A view is read-only. Edit the underlying table instead.");
        }

        IReadOnlyList<string> identityColumns = ResolveIdentityColumns(metadata);
        if (identityColumns.Count == 0)
        {
            throw new InvalidOperationException(
                "This table has no primary key or documented row locator, so rows cannot be identified safely.");
        }
        var columns = metadata.Columns.ToDictionary(
            static column => column.Name,
            StringComparer.OrdinalIgnoreCase);
        if (metadata.RowIdColumn is { } rowIdColumn && !columns.ContainsKey(rowIdColumn))
        {
            columns[rowIdColumn] = new TableColumnMetadata
            {
                Name = rowIdColumn,
                DataType = "TEXT",
                IsHidden = true
            };
        }

        string connectionString = isServer
            ? _connectionService.BuildServerConnectionString(session)
            : _connectionService.BuildLocalConnectionString(session);
        var stopwatch = Stopwatch.StartNew();
        await using IChangesetSession changeset = isServer
            ? await ServerChangesetSession.OpenAsync(connectionString, cancellationToken).ConfigureAwait(false)
            : await LocalChangesetSession.OpenAsync(connectionString, cancellationToken).ConfigureAwait(false);

        (int inserted, int updated, int deleted) = await ApplyChangesAsync(
                changeset,
                metadata,
                columns,
                identityColumns,
                request,
                cancellationToken)
            .ConfigureAwait(false);

        stopwatch.Stop();
        return new TableChangesetResult
        {
            Table = metadata.Name,
            Inserted = inserted,
            Updated = updated,
            Deleted = deleted,
            DurationMs = stopwatch.ElapsedMilliseconds
        };
    }

    private static async Task<(int Inserted, int Updated, int Deleted)> ApplyChangesAsync(
        IChangesetSession changeset,
        TableMetadata metadata,
        IReadOnlyDictionary<string, TableColumnMetadata> columns,
        IReadOnlyList<string> identityColumns,
        TableChangesetRequest request,
        CancellationToken cancellationToken)
    {
        int inserted = 0;
        int updated = 0;
        int deleted = 0;
        try
        {
            for (var index = 0; index < request.Changes.Count; index++)
            {
                TableRowChange change = request.Changes[index];
                string kind = (change.Kind ?? string.Empty).Trim().ToLowerInvariant();
                switch (kind)
                {
                    case "insert":
                        await ApplyInsertAsync(changeset, metadata.Name, columns, change, index, cancellationToken)
                            .ConfigureAwait(false);
                        inserted++;
                        break;
                    case "update":
                        await ApplyUpdateAsync(
                                changeset,
                                metadata.Name,
                                columns,
                                identityColumns,
                                change,
                                index,
                                cancellationToken)
                            .ConfigureAwait(false);
                        updated++;
                        break;
                    case "delete":
                        await ApplyDeleteAsync(
                                changeset,
                                metadata.Name,
                                columns,
                                identityColumns,
                                change,
                                index,
                                cancellationToken)
                            .ConfigureAwait(false);
                        deleted++;
                        break;
                    default:
                        throw new ArgumentException(
                            $"Change {index + 1} has unsupported kind '{change.Kind}'.");
                }
            }

            await changeset.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            await TryRollbackAsync(changeset, cancellationToken).ConfigureAwait(false);
            throw;
        }

        return (inserted, updated, deleted);
    }

    private static async Task TryRollbackAsync(IChangesetSession changeset, CancellationToken cancellationToken)
    {
        try
        {
            await changeset.RollbackAsync(cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            // Preserve the original failure; rollback is best-effort after a failed engine call.
        }
    }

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

    private static async Task ApplyInsertAsync(
        IChangesetSession changeset,
        string tableName,
        IReadOnlyDictionary<string, TableColumnMetadata> columns,
        TableRowChange change,
        int changeIndex,
        CancellationToken cancellationToken)
    {
        if (change.Values.Count == 0)
        {
            throw new ArgumentException($"Insert change {changeIndex + 1} has no values.");
        }

        using IChangesetCommand command = changeset.CreateCommand();

        var names = new List<string>();
        var parameters = new List<string>();
        var parameterIndex = 0;
        bool suppliesIdentityAlways = false;
        foreach ((string name, string? value) in change.Values)
        {
            TableColumnMetadata column = RequireColumn(columns, name, changeIndex);
            if (column.IsHidden)
            {
                throw new ArgumentException(
                    $"Insert change {changeIndex + 1} cannot write hidden column '{name}'.");
            }

            if (column.IsGenerated)
            {
                // SharpCoreDB 2.3.17 refuses an INSERT that names a computed column, so the changeset
                // refuses it here with a message that says what to do instead of an engine error.
                throw new ArgumentException(
                    $"Insert change {changeIndex + 1} cannot write generated column '{name}'; leave it out and the engine derives it.");
            }

            if (column.IsAutoIncrement && string.IsNullOrWhiteSpace(value))
            {
                continue;
            }

            if (column.IsIdentity
                && string.Equals(column.IdentityGeneration, "ALWAYS", StringComparison.OrdinalIgnoreCase))
            {
                // PostgreSQL's rule, which SharpCoreDB 2.3.17 enforces: an explicit value for a
                // GENERATED ALWAYS AS IDENTITY column needs OVERRIDING SYSTEM VALUE on the INSERT.
                suppliesIdentityAlways = true;
            }

            string parameterName = $"@v{changeIndex}_{parameterIndex++}";
            names.Add(QuoteIdentifier(column.Name));
            parameters.Add(parameterName);
            command.AddParameter(
                parameterName,
                ConvertParameter(value, column.DataType, changeIndex, column.Name));
        }

        if (names.Count == 0)
        {
            throw new ArgumentException($"Insert change {changeIndex + 1} has no writable values.");
        }

        string overriding = suppliesIdentityAlways ? " OVERRIDING SYSTEM VALUE" : string.Empty;
        command.CommandText =
            $"INSERT INTO {QuoteIdentifier(tableName)} ({string.Join(", ", names)}){overriding} VALUES ({string.Join(", ", parameters)})";
        _ = await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    private static async Task ApplyUpdateAsync(
        IChangesetSession changeset,
        string tableName,
        IReadOnlyDictionary<string, TableColumnMetadata> columns,
        IReadOnlyList<string> identityColumns,
        TableRowChange change,
        int changeIndex,
        CancellationToken cancellationToken)
    {
        if (change.Values.Count == 0)
        {
            throw new ArgumentException($"Update change {changeIndex + 1} has no values.");
        }

        using IChangesetCommand command = changeset.CreateCommand();

        var setClauses = new List<string>();
        var parameterIndex = 0;
        foreach ((string name, string? value) in change.Values)
        {
            if (IsIdentityColumn(identityColumns, name))
            {
                throw new ArgumentException(
                    $"Update change {changeIndex + 1} cannot change row identity column '{name}'.");
            }

            TableColumnMetadata column = RequireColumn(columns, name, changeIndex);
            if (column.IsHidden)
            {
                throw new ArgumentException(
                    $"Update change {changeIndex + 1} cannot write hidden column '{name}'.");
            }

            if (column.IsGenerated)
            {
                // SharpCoreDB 2.3.17 refuses an UPDATE that assigns a computed column.
                throw new ArgumentException(
                    $"Update change {changeIndex + 1} cannot write generated column '{name}'; the engine derives it.");
            }

            if (column.IsIdentity
                && string.Equals(column.IdentityGeneration, "ALWAYS", StringComparison.OrdinalIgnoreCase))
            {
                // SharpCoreDB 2.3.17 allows only DEFAULT on a GENERATED ALWAYS AS IDENTITY column.
                throw new ArgumentException(
                    $"Update change {changeIndex + 1} cannot change identity column '{name}': it is GENERATED ALWAYS AS IDENTITY.");
            }

            string parameterName = $"@v{changeIndex}_{parameterIndex++}";
            setClauses.Add($"{QuoteIdentifier(column.Name)} = {parameterName}");
            command.AddParameter(
                parameterName,
                ConvertParameter(value, column.DataType, changeIndex, column.Name));
        }

        string whereClause = BuildWhereClause(
            command,
            columns,
            identityColumns,
            change.Key,
            change.OriginalValues,
            changeIndex,
            ref parameterIndex);
        command.CommandText =
            $"UPDATE {QuoteIdentifier(tableName)} SET {string.Join(", ", setClauses)} WHERE {whereClause}";

        int affected = await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        if (affected == 0)
        {
            throw ConcurrencyError(changeIndex);
        }
    }

    private static async Task ApplyDeleteAsync(
        IChangesetSession changeset,
        string tableName,
        IReadOnlyDictionary<string, TableColumnMetadata> columns,
        IReadOnlyList<string> identityColumns,
        TableRowChange change,
        int changeIndex,
        CancellationToken cancellationToken)
    {
        using IChangesetCommand command = changeset.CreateCommand();

        var parameterIndex = 0;
        string whereClause = BuildWhereClause(
            command,
            columns,
            identityColumns,
            change.Key,
            change.OriginalValues,
            changeIndex,
            ref parameterIndex);
        command.CommandText = $"DELETE FROM {QuoteIdentifier(tableName)} WHERE {whereClause}";

        int affected = await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        if (affected == 0)
        {
            throw ConcurrencyError(changeIndex);
        }
    }

    private static string BuildWhereClause(
        IChangesetCommand command,
        IReadOnlyDictionary<string, TableColumnMetadata> columns,
        IReadOnlyList<string> identityColumns,
        IReadOnlyDictionary<string, string?> key,
        IReadOnlyDictionary<string, string?> originalValues,
        int changeIndex,
        ref int parameterIndex)
    {
        var clauses = new List<string>();
        foreach (string identity in identityColumns)
        {
            if (!key.TryGetValue(identity, out string? value))
            {
                throw new ArgumentException(
                    $"Change {changeIndex + 1} is missing identity column '{identity}'.");
            }

            if (value is null)
            {
                throw new ArgumentException(
                    $"Change {changeIndex + 1} has a null identity value for '{identity}'.");
            }

            TableColumnMetadata column = RequireColumn(columns, identity, changeIndex);
            string parameterName = $"@k{changeIndex}_{parameterIndex++}";
            clauses.Add($"{QuoteIdentifier(column.Name)} = {parameterName}");
            command.AddParameter(
                parameterName,
                ConvertParameter(value, column.DataType, changeIndex, column.Name));
        }

        foreach ((string name, string? value) in originalValues)
        {
            if (IsIdentityColumn(identityColumns, name))
            {
                continue;
            }

            TableColumnMetadata column = RequireColumn(columns, name, changeIndex);
            string parameterName = $"@o{changeIndex}_{parameterIndex++}";
            string quotedName = QuoteIdentifier(column.Name);
            command.AddParameter(
                parameterName,
                ConvertParameter(value, column.DataType, changeIndex, column.Name));
            clauses.Add($"({quotedName} = {parameterName} OR ({quotedName} IS NULL AND {parameterName} IS NULL))");
        }

        if (clauses.Count == 0)
        {
            throw new ArgumentException($"Change {changeIndex + 1} has no row identity.");
        }

        return string.Join(" AND ", clauses);
    }

    private static TableColumnMetadata RequireColumn(
        IReadOnlyDictionary<string, TableColumnMetadata> columns,
        string name,
        int changeIndex)
    {
        return columns.TryGetValue(name, out TableColumnMetadata? column)
            ? column
            : throw new ArgumentException(
                $"Change {changeIndex + 1} references unknown column '{name}'.");
    }

    private static object ConvertParameter(
        string? value,
        string dataType,
        int changeIndex,
        string columnName)
    {
        if (value is null)
        {
            return DBNull.Value;
        }

        string normalized = dataType.Trim().ToUpperInvariant();
        if (IsIntegerType(normalized))
        {
            return ParseInteger(value, changeIndex, columnName);
        }

        if (IsRealType(normalized))
        {
            return ParseReal(value, changeIndex, columnName);
        }

        if (IsDecimalType(normalized))
        {
            return ParseDecimal(value, changeIndex, columnName);
        }

        if (IsBooleanType(normalized))
        {
            return ParseBoolean(value, changeIndex, columnName);
        }

        if (IsDateTimeType(normalized))
        {
            return ParseDateTime(value, changeIndex, columnName);
        }

        return value;
    }

    private static bool IsIntegerType(string normalized) =>
        normalized.StartsWith("INT", StringComparison.Ordinal)
        || normalized.StartsWith("BIGINT", StringComparison.Ordinal)
        || normalized.StartsWith("SMALLINT", StringComparison.Ordinal);

    private static bool IsRealType(string normalized) =>
        normalized.StartsWith("REAL", StringComparison.Ordinal)
        || normalized.StartsWith("DOUBLE", StringComparison.Ordinal)
        || normalized.StartsWith("FLOAT", StringComparison.Ordinal);

    private static bool IsDecimalType(string normalized) =>
        normalized.StartsWith("DECIMAL", StringComparison.Ordinal)
        || normalized.StartsWith("NUMERIC", StringComparison.Ordinal);

    private static bool IsBooleanType(string normalized) =>
        normalized.StartsWith("BOOL", StringComparison.Ordinal);

    private static bool IsDateTimeType(string normalized) =>
        normalized.StartsWith("DATE", StringComparison.Ordinal)
        || normalized.StartsWith("TIME", StringComparison.Ordinal);

    private static object ParseInteger(string value, int changeIndex, string columnName)
    {
        if (long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out long integer))
        {
            return integer;
        }

        throw InvalidValue(changeIndex, columnName, "an integer", value);
    }

    private static object ParseReal(string value, int changeIndex, string columnName)
    {
        if (double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out double number))
        {
            return number;
        }

        throw InvalidValue(changeIndex, columnName, "a number", value);
    }

    private static object ParseDecimal(string value, int changeIndex, string columnName)
    {
        if (decimal.TryParse(value, NumberStyles.Number, CultureInfo.InvariantCulture, out decimal number))
        {
            return number;
        }

        throw InvalidValue(changeIndex, columnName, "a decimal number", value);
    }

    private static object ParseBoolean(string value, int changeIndex, string columnName)
    {
        if (bool.TryParse(value, out bool boolean))
        {
            return boolean;
        }

        if (value is "1" or "0")
        {
            return value == "1";
        }

        throw InvalidValue(changeIndex, columnName, "true/false or 1/0", value);
    }

    private static object ParseDateTime(string value, int changeIndex, string columnName)
    {
        if (DateTime.TryParse(
                value,
                CultureInfo.InvariantCulture,
                DateTimeStyles.RoundtripKind,
                out DateTime dateTime))
        {
            return dateTime;
        }

        throw InvalidValue(changeIndex, columnName, "an ISO date/time", value);
    }

    private static ArgumentException InvalidValue(
        int changeIndex,
        string columnName,
        string expected,
        string value) =>
        new($"Change {changeIndex + 1} column '{columnName}' expects {expected}; received '{value}'.");

    private static InvalidOperationException ConcurrencyError(int changeIndex) =>
        new($"Change {changeIndex + 1} matched no row. The row was changed or deleted by another writer; no changes were applied.");

    private static bool IsIdentityColumn(IReadOnlyList<string> identityColumns, string columnName) =>
        identityColumns.Any(identity => string.Equals(identity, columnName, StringComparison.OrdinalIgnoreCase));

    private static string QuoteIdentifier(string identifier) =>
        string.Concat("\"", identifier.Replace("\"", "\"\"", StringComparison.Ordinal), "\"");
}


