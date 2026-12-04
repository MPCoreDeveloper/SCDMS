using System.Globalization;
using System.Text;
using SharpCoreDB;
using SharpCoreDB.Client;
using SharpCoreDB.Interfaces;
using Scdms.Models;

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
        // The server runs sqlite_master against the engine's virtual table, which answers with its own
        // five columns (type, name, tbl_name, rootpage, sql), ignores the projection and the ORDER BY,
        // and sends no column names. Asking for those five columns in that order keeps the positional
        // read valid if a later server starts honouring the projection.
        var result = await ExecuteServerQueryAsync(
            session,
            "SELECT type, name, tbl_name, rootpage, sql FROM sqlite_master WHERE type='table'",
            cancellationToken).ConfigureAwait(false);

        return [.. result
            .Select(static row => ReadSqliteMasterName(row, rowIndex: 1))
            .Where(static name => !string.IsNullOrWhiteSpace(name))
            .Select(static name => name!)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(static name => name, StringComparer.OrdinalIgnoreCase)];
    }

    /// <summary>
    /// Reads one value out of a <c>sqlite_master</c> row. The documented shape is
    /// <c>type, name, tbl_name, rootpage, sql</c>; a server that honours the projection returns only
    /// the requested column, which is then the single column of the row.
    /// </summary>
    private static string? ReadSqliteMasterName(IReadOnlyList<string?> row, int rowIndex) =>
        row.Count switch
        {
            0 => null,
            1 => row[0],
            _ => row[rowIndex]
        };

    /// <summary>
    /// Reads the object names of a <c>sqlite_master</c> result for one table. The server does not
    /// apply the <c>tbl_name</c> filter, so rows are filtered here when the row carries that column.
    /// </summary>
    private static IReadOnlyList<string> ReadServerObjectNames(
        IReadOnlyList<IReadOnlyList<string?>> rows,
        string tableName) =>
        [.. rows
            .Where(row => row.Count < 3
                || string.Equals(row[2], tableName, StringComparison.OrdinalIgnoreCase))
            .Select(static row => ReadSqliteMasterName(row, rowIndex: 1))
            .Where(static name => !string.IsNullOrWhiteSpace(name))
            .Select(static name => name!)
            .Distinct(StringComparer.OrdinalIgnoreCase)];

    private async Task<TableMetadata?> GetServerTableMetadataAsync(ViewerSessionState session, string tableName, CancellationToken cancellationToken)
    {
        var escapedTableName = tableName.Replace("'", "''", StringComparison.Ordinal);

        var columnRows = await ExecuteServerQueryAsync(
            session,
            $"PRAGMA table_info('{escapedTableName}')",
            cancellationToken).ConfigureAwait(false);

        if (columnRows.Count == 0)
        {
            return null;
        }

        var columns = columnRows
            .Select(static row => new TableColumnMetadata
            {
                Name = row.ElementAtOrDefault(1) ?? string.Empty,
                DataType = row.ElementAtOrDefault(2) ?? "TEXT",
                IsNullable = row.ElementAtOrDefault(3) != "1",
                IsHidden = false,
                IsPrimaryKey = row.ElementAtOrDefault(5) is { } primaryKey && primaryKey != "0",
                DefaultValue = row.ElementAtOrDefault(4)
            })
            .ToArray();

        IReadOnlyList<string> primaryKeyColumns =
            [.. columns.Where(static column => column.IsPrimaryKey).Select(static column => column.Name)];

        var indexRows = await ExecuteServerQueryAsync(
            session,
            $"SELECT type, name, tbl_name, rootpage, sql FROM sqlite_master WHERE type='index' AND tbl_name='{escapedTableName}'",
            cancellationToken).ConfigureAwait(false);

        var triggerRows = await ExecuteServerQueryAsync(
            session,
            $"SELECT type, name, tbl_name, rootpage, sql FROM sqlite_master WHERE type='trigger' AND tbl_name='{escapedTableName}'",
            cancellationToken).ConfigureAwait(false);

        return new TableMetadata
        {
            Name = tableName,
            Columns = columns,
            PrimaryKeyColumns = primaryKeyColumns,
            Indexes = ReadServerObjectNames(indexRows, tableName),
            Triggers = ReadServerObjectNames(triggerRows, tableName),
            Ddl = BuildDdl(tableName, columns, primaryKeyColumns, [])
        };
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
        builder.AppendLine("-- DDL reconstructed from live table metadata.");
        builder.AppendLine("-- Foreign keys, checks and triggers may be incomplete; review before executing.");
        builder.Append("CREATE TABLE ").Append(QuoteIdentifier(tableName)).AppendLine(" (");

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

        for (var index = 0; index < columns.Count; index++)
        {
            TableColumnMetadata column = columns[index];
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

            if (!string.IsNullOrWhiteSpace(column.DefaultExpression))
            {
                builder.Append(" DEFAULT ").Append(column.DefaultExpression);
            }
            else if (column.DefaultValue is not null)
            {
                builder.Append(" DEFAULT ").Append(FormatDefaultLiteral(column.DefaultValue, column.DataType));
            }

            builder.AppendLine(index < columns.Count - 1 || tableConstraints.Count > 0 ? "," : string.Empty);
        }

        for (var index = 0; index < tableConstraints.Count; index++)
        {
            builder.Append("    ").Append(tableConstraints[index]);
            builder.AppendLine(index < tableConstraints.Count - 1 ? "," : string.Empty);
        }

        builder.Append(");");
        return builder.ToString();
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

    private async Task<IReadOnlyList<IReadOnlyList<string?>>> ExecuteServerQueryAsync(
        ViewerSessionState session,
        string sql,
        CancellationToken cancellationToken)
    {
        await using var connection = new SharpCoreDB.Client.SharpCoreDBConnection(_connectionService.BuildServerConnectionString(session));
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);

        var command = connection.CreateCommand();
        command.CommandText = sql;

        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);

        var rows = new List<IReadOnlyList<string?>>();
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            var values = new string?[reader.FieldCount];
            for (var index = 0; index < reader.FieldCount; index++)
            {
                var value = reader.GetValue(index);
                values[index] = value is DBNull ? null : Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture);
            }

            rows.Add(values);
        }

        return rows;
    }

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
