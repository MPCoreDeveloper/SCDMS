using System.Globalization;
using System.Text;
using SharpCoreDB;
using SharpCoreDB.Client;
using SharpCoreDB.Interfaces;
using Scdms.Models;
using Proto = SharpCoreDB.Server.Protocol;

namespace Scdms.Services;

/// <summary>
/// Loads schema metadata for the active SharpCoreDB web viewer session.
/// </summary>
public sealed class MetadataService(IViewerConnectionService connectionService, DatabaseFactory databaseFactory) : IMetadataService
{
    private readonly IViewerConnectionService _connectionService = connectionService;
    private readonly DatabaseFactory _databaseFactory = databaseFactory;

    /// <inheritdoc />
    public async Task<IReadOnlyList<string>> GetTableNamesAsync(CancellationToken cancellationToken = default)
    {
        var session = _connectionService.GetCurrentSession()
            ?? throw new InvalidOperationException("No active database connection is available.");

        return session.ConnectionMode switch
        {
            ViewerConnectionMode.Server => await GetServerTableNamesAsync(session, cancellationToken).ConfigureAwait(false),
            _ => await GetLocalTableNamesAsync(session, cancellationToken).ConfigureAwait(false)
        };
    }

    /// <inheritdoc />
    public async Task<TableMetadata?> GetTableMetadataAsync(string tableName, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(tableName);

        var session = _connectionService.GetCurrentSession()
            ?? throw new InvalidOperationException("No active database connection is available.");

        return session.ConnectionMode switch
        {
            ViewerConnectionMode.Server => await GetServerTableMetadataAsync(session, tableName, cancellationToken).ConfigureAwait(false),
            _ => await GetLocalTableMetadataAsync(session, tableName, cancellationToken).ConfigureAwait(false)
        };
    }

    private async Task<IReadOnlyList<string>> GetLocalTableNamesAsync(ViewerSessionState session, CancellationToken cancellationToken)
    {
        await using var database = await OpenLocalDatabaseAsync(session, cancellationToken).ConfigureAwait(false);
        if (database is not IMetadataProvider metadataProvider)
        {
            throw new InvalidOperationException("The active database does not expose schema metadata.");
        }

        return [.. metadataProvider.GetTables()
            .Select(static table => table.Name)
            .OrderBy(static tableName => tableName, StringComparer.OrdinalIgnoreCase)];
    }

    private async Task<TableMetadata?> GetLocalTableMetadataAsync(ViewerSessionState session, string tableName, CancellationToken cancellationToken)
    {
        await using var database = await OpenLocalDatabaseAsync(session, cancellationToken).ConfigureAwait(false);
        if (database is not IMetadataProvider metadataProvider)
        {
            throw new InvalidOperationException("The active database does not expose schema metadata.");
        }

        if (!database.TryGetTable(tableName, out _))
        {
            return null;
        }

        var tableInfo = metadataProvider.GetTables()
            .FirstOrDefault(table => string.Equals(table.Name, tableName, StringComparison.OrdinalIgnoreCase));

        var columns = metadataProvider.GetColumns(tableName)
            .Select(static column => new TableColumnMetadata
            {
                Name = column.Name,
                DataType = column.DataType,
                IsNullable = column.IsNullable,
                IsHidden = column.IsHidden,
                IsPrimaryKey = column.IsPrimaryKey,
                IsUnique = column.IsUnique,
                IsAutoIncrement = column.IsAutoIncrement,
                DefaultValue = FormatDefault(column.DefaultValue),
                DefaultExpression = column.DefaultExpression
            })
            .ToArray();

        IReadOnlyList<string> primaryKeyColumns = tableInfo?.PrimaryKeyColumns ?? [];
        IReadOnlyList<IReadOnlyList<string>> uniqueConstraints =
            tableInfo?.UniqueConstraints is { } constraints
                ? [.. constraints.Select(static constraint => (IReadOnlyList<string>)[.. constraint])]
                : [];

        var escapedTableName = tableName.Replace("'", "''", StringComparison.Ordinal);
        var indexes = TryGetLocalObjectNames(database, $"SELECT name FROM sqlite_master WHERE type='index' AND tbl_name='{escapedTableName}' ORDER BY name");
        var triggers = TryGetLocalObjectNames(database, $"SELECT name FROM sqlite_master WHERE type='trigger' AND tbl_name='{escapedTableName}' ORDER BY name");

        return new TableMetadata
        {
            Name = tableInfo?.Name ?? tableName,
            Columns = columns,
            PrimaryKeyColumns = primaryKeyColumns,
            UniqueConstraints = uniqueConstraints,
            RowIdColumn = tableInfo?.RowIdColumn,
            Indexes = indexes,
            Triggers = triggers,
            Ddl = BuildDdl(tableInfo?.Name ?? tableName, columns, primaryKeyColumns, uniqueConstraints)
        };
    }

    private async Task<IReadOnlyList<string>> GetServerTableNamesAsync(ViewerSessionState session, CancellationToken cancellationToken)
    {
        await using var connection = CreateServerConnection(session);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);

        // GetSchema is the server's own metadata contract (columns, keys, indexes, row locator); the
        // sqlite_master/PRAGMA scraping this method used before is gone since SharpCoreDB 2.3.3.
        Proto.SchemaResponse schema = await connection
            .GetSchemaAsync(tableName: null, includeIndexes: false, includeConstraints: false, cancellationToken)
            .ConfigureAwait(false);

        return [.. schema.Tables
            .Select(static table => table.Name)
            .Where(static name => !string.IsNullOrWhiteSpace(name))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(static name => name, StringComparer.OrdinalIgnoreCase)];
    }

    private SharpCoreDB.Client.SharpCoreDBConnection CreateServerConnection(ViewerSessionState session) =>
        new(_connectionService.BuildServerConnectionString(session));

    private async Task<TableMetadata?> GetServerTableMetadataAsync(ViewerSessionState session, string tableName, CancellationToken cancellationToken)
    {
        await using var connection = CreateServerConnection(session);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);

        Proto.SchemaResponse schema = await connection
            .GetSchemaAsync(tableName, includeIndexes: true, includeConstraints: true, cancellationToken)
            .ConfigureAwait(false);

        Proto.TableSchema? table = schema.Tables.FirstOrDefault(candidate =>
            string.Equals(candidate.Name, tableName, StringComparison.OrdinalIgnoreCase));
        if (table is null)
        {
            return null;
        }

        IReadOnlyList<string> primaryKeyColumns = ReadConstraintColumns(table, Proto.ConstraintType.PrimaryKey);
        TableColumnMetadata[] columns = [.. table.Columns
            .OrderBy(static column => column.Ordinal)
            .Select(column => new TableColumnMetadata
            {
                Name = column.Name,
                DataType = ToSqlTypeName(column.Type),
                IsNullable = column.Nullable,
                IsPrimaryKey = primaryKeyColumns.Any(name =>
                    string.Equals(name, column.Name, StringComparison.OrdinalIgnoreCase)),
                IsUnique = column.IsUnique,
                IsAutoIncrement = column.IsAutoIncrement,
                DefaultValue = FormatServerDefault(column),
                DefaultExpression = string.IsNullOrWhiteSpace(column.DefaultExpression)
                    ? null
                    : column.DefaultExpression
            })];

        IReadOnlyList<IReadOnlyList<string>> uniqueConstraints = ReadUniqueConstraints(table, primaryKeyColumns);
        IReadOnlyList<string> indexes = [.. schema.Indexes
            .Where(index => string.Equals(index.TableName, table.Name, StringComparison.OrdinalIgnoreCase))
            .Select(static index => index.Name)
            .Where(static name => !string.IsNullOrWhiteSpace(name))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(static name => name, StringComparer.OrdinalIgnoreCase)];
        IReadOnlyList<string> triggers = await ReadServerTriggerNamesAsync(connection, table.Name, cancellationToken)
            .ConfigureAwait(false);

        return new TableMetadata
        {
            Name = table.Name,
            Columns = columns,
            PrimaryKeyColumns = primaryKeyColumns,
            UniqueConstraints = uniqueConstraints,
            RowIdColumn = string.IsNullOrWhiteSpace(table.RowIdColumn) ? null : table.RowIdColumn,
            Indexes = indexes,
            Triggers = triggers,
            Ddl = BuildDdl(table.Name, columns, primaryKeyColumns, uniqueConstraints)
        };
    }

    private static IReadOnlyList<string> ReadConstraintColumns(Proto.TableSchema table, Proto.ConstraintType type) =>
        [.. table.Constraints
            .Where(constraint => constraint.Type == type)
            .SelectMany(static constraint => constraint.Columns)
            .Where(static name => !string.IsNullOrWhiteSpace(name))
            .Distinct(StringComparer.OrdinalIgnoreCase)];

    private static IReadOnlyList<IReadOnlyList<string>> ReadUniqueConstraints(
        Proto.TableSchema table,
        IReadOnlyList<string> primaryKeyColumns) =>
        [.. table.Constraints
            .Where(static constraint => constraint.Type == Proto.ConstraintType.Unique)
            .Select(static constraint => (IReadOnlyList<string>)[.. constraint.Columns])
            .Where(static constraint => constraint.Count > 1)
            .Where(constraint => !constraint.SequenceEqual(primaryKeyColumns, StringComparer.OrdinalIgnoreCase))];

    /// <summary>Maps the protocol's column type to the SQL type name SCDMS displays and reconstructs.</summary>
    private static string ToSqlTypeName(Proto.DataType dataType) => dataType switch
    {
        Proto.DataType.Integer => "INTEGER",
        Proto.DataType.Long => "BIGINT",
        Proto.DataType.Real => "REAL",
        Proto.DataType.String => "TEXT",
        Proto.DataType.Blob => "BLOB",
        Proto.DataType.Boolean => "BOOLEAN",
        Proto.DataType.Datetime => "DATETIME",
        Proto.DataType.Guid => "GUID",
        Proto.DataType.Ulid => "ULID",
        Proto.DataType.Rowref => "ROWREF",
        Proto.DataType.Vector => "VECTOR",
        Proto.DataType.Decimal => "DECIMAL",
        _ => "TEXT"
    };

    /// <summary>
    /// Formats a declared literal default. An expression default (e.g. <c>CURRENT_TIMESTAMP</c>) is
    /// reported through <see cref="TableColumnMetadata.DefaultExpression"/> instead.
    /// </summary>
    private static string? FormatServerDefault(Proto.ColumnMetadata column)
    {
        if (!string.IsNullOrWhiteSpace(column.DefaultExpression) || column.DefaultValue is not { } value)
        {
            return null;
        }

        return value.ValueCase switch
        {
            Proto.ParameterValue.ValueOneofCase.IntValue => value.IntValue.ToString(CultureInfo.InvariantCulture),
            Proto.ParameterValue.ValueOneofCase.LongValue => value.LongValue.ToString(CultureInfo.InvariantCulture),
            Proto.ParameterValue.ValueOneofCase.DoubleValue => value.DoubleValue.ToString(CultureInfo.InvariantCulture),
            Proto.ParameterValue.ValueOneofCase.StringValue => value.StringValue,
            Proto.ParameterValue.ValueOneofCase.BoolValue => value.BoolValue ? "1" : "0",
            Proto.ParameterValue.ValueOneofCase.BytesValue => Convert.ToHexString(value.BytesValue.ToByteArray()),
            Proto.ParameterValue.ValueOneofCase.TimestampValue => value.TimestampValue
                .ToDateTimeOffset()
                .ToString("O", CultureInfo.InvariantCulture),
            Proto.ParameterValue.ValueOneofCase.GuidValue => value.GuidValue,
            Proto.ParameterValue.ValueOneofCase.UlidValue => value.UlidValue,
            _ => null
        };
    }

    /// <summary>
    /// Reads trigger names for one table. <c>GetSchema</c> does not carry triggers, and since
    /// SharpCoreDB 2.3.3 <c>sqlite_master</c> honours the projection and the <c>tbl_name</c> filter.
    /// </summary>
    private static async Task<IReadOnlyList<string>> ReadServerTriggerNamesAsync(
        SharpCoreDB.Client.SharpCoreDBConnection connection,
        string tableName,
        CancellationToken cancellationToken)
    {
        var escapedTableName = tableName.Replace("'", "''", StringComparison.Ordinal);
        var command = connection.CreateCommand();
        command.CommandText =
            $"SELECT name FROM sqlite_master WHERE type='trigger' AND tbl_name='{escapedTableName}'";

        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);

        var names = new List<string>();
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            var value = reader.GetValue(0);
            if (value is not null and not DBNull
                && Convert.ToString(value, CultureInfo.InvariantCulture) is { Length: > 0 } name)
            {
                names.Add(name);
            }
        }

        return [.. names
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(static name => name, StringComparer.OrdinalIgnoreCase)];
    }

    private static string? FormatDefault(object? value)
    {
        if (value is null or DBNull)
        {
            return null;
        }

        return value switch
        {
            string text => text,
            DateTime dateTime => dateTime.ToString("O", CultureInfo.InvariantCulture),
            DateTimeOffset dateTimeOffset => dateTimeOffset.ToString("O", CultureInfo.InvariantCulture),
            bool boolean => boolean ? "1" : "0",
            IFormattable formattable => formattable.ToString(null, CultureInfo.InvariantCulture),
            _ => value.ToString()
        };
    }

    /// <summary>
    /// Reconstructs a CREATE TABLE statement from live column and key metadata.
    /// Foreign keys, checks and triggers are not fully represented, so callers still mark the
    /// script as approximate before offering it for execution.
    /// </summary>
    private static string BuildDdl(
        string tableName,
        IReadOnlyList<TableColumnMetadata> columns,
        IReadOnlyList<string> primaryKeyColumns,
        IReadOnlyList<IReadOnlyList<string>> uniqueConstraints)
    {
        var builder = new StringBuilder();
        AppendDdlPreamble(builder, tableName);
        List<string> tableConstraints = BuildTableConstraints(primaryKeyColumns, uniqueConstraints);

        for (var index = 0; index < columns.Count; index++)
        {
            bool isLastColumn = index == columns.Count - 1 && tableConstraints.Count == 0;
            AppendColumnDefinition(builder, columns[index], primaryKeyColumns, isLastColumn);
        }

        AppendTableConstraints(builder, tableConstraints);
        builder.Append(");");
        return builder.ToString();
    }

    private static void AppendDdlPreamble(StringBuilder builder, string tableName)
    {
        builder.AppendLine("-- DDL reconstructed from live table metadata.");
        builder.AppendLine("-- Foreign keys, checks and triggers may be incomplete; review before executing.");
        builder.Append("CREATE TABLE ").Append(QuoteIdentifier(tableName)).AppendLine(" (");
    }

    private static List<string> BuildTableConstraints(
        IReadOnlyList<string> primaryKeyColumns,
        IReadOnlyList<IReadOnlyList<string>> uniqueConstraints)
    {
        var tableConstraints = new List<string>();
        if (primaryKeyColumns.Count > 1)
        {
            tableConstraints.Add($"PRIMARY KEY ({string.Join(", ", primaryKeyColumns.Select(QuoteIdentifier))})");
        }

        foreach (IReadOnlyList<string> constraint in uniqueConstraints)
        {
            if (constraint.Count > 1 && !constraint.SequenceEqual(primaryKeyColumns, StringComparer.OrdinalIgnoreCase))
            {
                tableConstraints.Add($"UNIQUE ({string.Join(", ", constraint.Select(QuoteIdentifier))})");
            }
        }

        return tableConstraints;
    }

    private static void AppendColumnDefinition(
        StringBuilder builder,
        TableColumnMetadata column,
        IReadOnlyList<string> primaryKeyColumns,
        bool isLastColumn)
    {
        builder.Append("    ").Append(QuoteIdentifier(column.Name)).Append(' ').Append(column.DataType.ToUpperInvariant());

        if (primaryKeyColumns.Count == 1 && column.IsPrimaryKey)
        {
            builder.Append(" PRIMARY KEY");
        }

        if (column.IsAutoIncrement)
        {
            builder.Append(column.IsPrimaryKey ? " AUTOINCREMENT" : " AUTO");
        }

        if (column.IsUnique && !column.IsPrimaryKey)
        {
            builder.Append(" UNIQUE");
        }

        if (!column.IsNullable)
        {
            builder.Append(" NOT NULL");
        }

        AppendDefaultClause(builder, column);
        builder.AppendLine(isLastColumn ? string.Empty : ",");
    }

    private static void AppendDefaultClause(StringBuilder builder, TableColumnMetadata column)
    {
        if (!string.IsNullOrWhiteSpace(column.DefaultExpression))
        {
            builder.Append(" DEFAULT ").Append(column.DefaultExpression);
        }
        else if (column.DefaultValue is not null)
        {
            builder.Append(" DEFAULT ").Append(FormatDefaultLiteral(column.DefaultValue, column.DataType));
        }
    }

    private static void AppendTableConstraints(StringBuilder builder, List<string> tableConstraints)
    {
        for (var index = 0; index < tableConstraints.Count; index++)
        {
            builder.Append("    ").Append(tableConstraints[index]);
            builder.AppendLine(index < tableConstraints.Count - 1 ? "," : string.Empty);
        }
    }

    private static string FormatDefaultLiteral(string value, string dataType)
    {
        ReadOnlySpan<char> normalized = dataType.AsSpan().Trim();
        bool isNumeric = normalized.StartsWith("INT", StringComparison.OrdinalIgnoreCase)
            || normalized.StartsWith("BIGINT", StringComparison.OrdinalIgnoreCase)
            || normalized.StartsWith("SMALLINT", StringComparison.OrdinalIgnoreCase)
            || normalized.StartsWith("REAL", StringComparison.OrdinalIgnoreCase)
            || normalized.StartsWith("DOUBLE", StringComparison.OrdinalIgnoreCase)
            || normalized.StartsWith("FLOAT", StringComparison.OrdinalIgnoreCase)
            || normalized.StartsWith("DECIMAL", StringComparison.OrdinalIgnoreCase)
            || normalized.StartsWith("NUMERIC", StringComparison.OrdinalIgnoreCase);
        bool isBoolean = normalized.StartsWith("BOOL", StringComparison.OrdinalIgnoreCase);

        if (isNumeric || isBoolean)
        {
            return value;
        }

        return string.Concat("'", value.Replace("'", "''", StringComparison.Ordinal), "'");
    }

    private static string QuoteIdentifier(string identifier) =>
        string.Concat("\"", identifier.Replace("\"", "\"\"", StringComparison.Ordinal), "\"");

    private async ValueTask<IDatabase> OpenLocalDatabaseAsync(ViewerSessionState session, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        return await Task.Run(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (session.ConnectionMode != ViewerConnectionMode.Local)
            {
                throw new InvalidOperationException("The active session is not configured for local connection mode.");
            }

            ArgumentException.ThrowIfNullOrWhiteSpace(session.LocalDatabasePath);

            var options = session.LocalStorageMode switch
            {
                DatabaseStorageMode.SingleFile => DatabaseOptions.CreateSingleFileDefault(),
                _ => DatabaseOptions.CreateDirectoryDefault()
            };

            options.IsReadOnly = session.LocalReadOnly;
            return _databaseFactory.CreateWithOptions(session.LocalDatabasePath, session.Password, options);
        }, cancellationToken).ConfigureAwait(false);
    }

    private static IReadOnlyList<string> TryGetLocalObjectNames(IDatabase database, string sql)
    {
        try
        {
            return [.. database.ExecuteQuery(sql, [])
                .SelectMany(static row => row.Values.Take(1))
                .Select(static value => value?.ToString())
                .Where(static value => !string.IsNullOrWhiteSpace(value))
                .Select(static value => value ?? string.Empty)];
        }
        catch
        {
            // Best-effort: object-name queries can be unsupported or throw for some
            // engine/object combinations; missing metadata degrades gracefully to empty.
            return [];
        }
    }
}
