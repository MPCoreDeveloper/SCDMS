using System.Data.Common;
using System.Globalization;
using System.Text;
using Microsoft.Extensions.Options;
using Scdms.Models;
using SharpCoreDB.Client;
using SharpCoreDB.Data.Provider;

namespace Scdms.Services;

/// <summary>
/// Writes the active database as a SQL script into a spool file: schema (tables in foreign-key
/// order, indexes, views and — in the ANSI dialect — stored procedures) and/or data (one INSERT per
/// row, read through a dedicated typed connection). The script never contains credentials, and the
/// export is bounded by <see cref="ScdmsOptions.MaxExportRows"/> and <see cref="ScdmsOptions.MaxExportBytes"/>.
/// </summary>
public sealed class SqlScriptExportService(
    IMetadataService metadataService,
    IViewerConnectionService connectionService,
    IOptions<ScdmsOptions> options) : ISqlScriptExportService
{
    public const string ContentType = "application/sql; charset=utf-8";

    private readonly IMetadataService _metadataService = metadataService;
    private readonly IViewerConnectionService _connectionService = connectionService;
    private readonly ScdmsOptions _options = options.Value;

    /// <inheritdoc />
    public async Task<SpooledSqlExport> CreateAsync(
        SqlScriptExportRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        SqlExportDialect dialect = SqlExportDialect.Parse(request.Dialect);
        if (!request.IncludeSchema && !request.IncludeData)
        {
            throw new ArgumentException("Choose schema, data or both for the export.", nameof(request));
        }

        ViewerSessionState session = _connectionService.GetCurrentSession()
            ?? throw new InvalidOperationException("No active database connection is available.");

        string spoolDirectory = ResolveSpoolDirectory();
        Directory.CreateDirectory(spoolDirectory);
        PurgeStaleSpools(spoolDirectory);
        string filePath = Path.Combine(spoolDirectory, $"sql-{Guid.NewGuid():N}.sql");
        string fileName = BuildFileName(session, dialect);
        int maxRows = Math.Max(1, _options.MaxExportRows);
        long maxBytes = Math.Max(1024, _options.MaxExportBytes);

        try
        {
            await using FileStream stream = new(
                filePath,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None,
                bufferSize: 64 * 1024,
                FileOptions.Asynchronous | FileOptions.SequentialScan);
            await using var writer = new StreamWriter(
                stream,
                new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
                bufferSize: 64 * 1024,
                leaveOpen: true)
            {
                NewLine = "\n"
            };

            var output = new ScriptOutput(writer, maxBytes);
            return await WriteScriptAsync(
                    output,
                    stream,
                    dialect,
                    session,
                    request,
                    filePath,
                    fileName,
                    maxRows,
                    cancellationToken)
                .ConfigureAwait(false);
        }
        catch
        {
            TryDelete(filePath);
            throw;
        }
    }

    /// <inheritdoc />
    public void Delete(SpooledSqlExport export)
    {
        if (export is not null)
        {
            TryDelete(export.FilePath);
        }
    }

    private async Task<SpooledSqlExport> WriteScriptAsync(
        ScriptOutput output,
        FileStream stream,
        SqlExportDialect dialect,
        ViewerSessionState session,
        SqlScriptExportRequest request,
        string filePath,
        string fileName,
        int maxRows,
        CancellationToken cancellationToken)
    {
        IReadOnlyList<DatabaseObjectMetadata> objects = await _metadataService
            .GetObjectsAsync(cancellationToken)
            .ConfigureAwait(false);
        var tables = new List<TableMetadata>();
        var views = new List<TableMetadata>();
        foreach (DatabaseObjectMetadata item in objects)
        {
            if (string.Equals(item.Kind, DatabaseObjectKinds.Procedure, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            TableMetadata? metadata = await _metadataService
                .GetTableMetadataAsync(item.Name, cancellationToken)
                .ConfigureAwait(false);
            if (metadata is null)
            {
                continue;
            }

            if (metadata.IsView)
            {
                views.Add(metadata);
            }
            else
            {
                tables.Add(metadata);
            }
        }

        IReadOnlyList<ProcedureMetadata> procedures = await _metadataService
            .GetProceduresAsync(cancellationToken)
            .ConfigureAwait(false);
        IReadOnlyList<SequenceMetadata> sequences = await _metadataService
            .GetSequencesAsync(cancellationToken)
            .ConfigureAwait(false);
        IReadOnlyList<string> schemas = await _metadataService
            .GetSchemasAsync(cancellationToken)
            .ConfigureAwait(false);
        IReadOnlyList<string> userSchemas = [.. schemas.Where(static schema => !SqlScriptWriter.IsBuiltInSchema(schema))];
        IReadOnlyList<TableMetadata> orderedTables = SqlScriptWriter.OrderTablesByDependencies(tables);

        await output.WriteLineAsync(
            "-- SCDMS SQL export\n"
            + $"-- Dialect: {dialect.DisplayName} ({dialect.Id})\n"
            + $"-- Database: {session.Name}\n"
            + $"-- Generated: {DateTime.UtcNow.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)} UTC\n"
            + $"-- Schema: {userSchemas.Count} schema(s), {orderedTables.Count} table(s), {views.Count} view(s), "
            + $"{procedures.Count} procedure(s), {sequences.Count} sequence(s); "
            + $"data: {(request.IncludeData ? "included" : "excluded")}\n"
            + $"-- Restore notes: {RestoreNotes(dialect)}",
            cancellationToken).ConfigureAwait(false);

        int indexes = 0;
        if (request.IncludeSchema)
        {
            indexes = await WriteSchemaAsync(
                    output,
                    dialect,
                    userSchemas,
                    sequences,
                    orderedTables,
                    views,
                    procedures,
                    cancellationToken)
                .ConfigureAwait(false);
        }

        int rows = 0;
        if (request.IncludeData)
        {
            rows = await WriteDataAsync(output, dialect, session, orderedTables, maxRows, cancellationToken)
                .ConfigureAwait(false);
        }

        await output.FlushAsync(cancellationToken).ConfigureAwait(false);
        await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
        return new SpooledSqlExport
        {
            FilePath = filePath,
            ContentType = ContentType,
            FileName = fileName,
            Dialect = dialect.Id,
            Bytes = stream.Length,
            Rows = rows,
            Tables = orderedTables.Count,
            Views = views.Count,
            Procedures = request.IncludeSchema ? procedures.Count : 0,
            Sequences = request.IncludeSchema ? sequences.Count : 0,
            Schemas = request.IncludeSchema ? userSchemas.Count : 0,
            Indexes = indexes
        };
    }

    private static string RestoreNotes(SqlExportDialect dialect) => dialect.Id switch
    {
        SqlExportDialect.Ansi =>
            "re-imports into SharpCoreDB through the SQL import (SQL File / Import .sql); CREATE SCHEMA and CREATE SEQUENCE precede the tables.",
        SqlExportDialect.Tsql =>
            "GO lines separate sqlcmd/SSMS batches; explicit identity values are wrapped in SET IDENTITY_INSERT; declared constraint names are kept.",
        SqlExportDialect.PostgreSql =>
            "identity keys use GENERATED BY DEFAULT AS IDENTITY (with the declared START WITH / INCREMENT BY) so explicit values can be inserted.",
        _ =>
            "AUTO_INCREMENT keys accept explicit values and carry the declared start as a table option; MySQL has no sequences, so they are commented."
    };

    private static string BuildFileName(ViewerSessionState session, SqlExportDialect dialect)
    {
        var safeName = new StringBuilder();
        foreach (char character in session.Name)
        {
            safeName.Append(char.IsLetterOrDigit(character) || character is '-' or '_' ? character : '_');
        }

        string name = safeName.Length == 0 ? "database" : safeName.ToString();
        return $"scdms-{name}-{dialect.Id}-{DateTime.UtcNow:yyyyMMdd-HHmmss}.sql";
    }

    private static async Task<int> WriteSchemaAsync(
        ScriptOutput output,
        SqlExportDialect dialect,
        IReadOnlyList<string> schemas,
        IReadOnlyList<SequenceMetadata> sequences,
        IReadOnlyList<TableMetadata> tables,
        IReadOnlyList<TableMetadata> views,
        IReadOnlyList<ProcedureMetadata> procedures,
        CancellationToken cancellationToken)
    {
        await output.WriteLineAsync("\n-- ============ Schema ============", cancellationToken).ConfigureAwait(false);

        // Schemas first: a table or sequence name may live in a non-public schema (SharpCoreDB 2.3.17).
        foreach (string schema in schemas)
        {
            (string? statement, string? note) = SqlScriptWriter.BuildSchemaStatement(schema, dialect);
            await output.WriteLineAsync(string.Empty, cancellationToken).ConfigureAwait(false);
            if (note is not null)
            {
                await output.WriteLineAsync(note, cancellationToken).ConfigureAwait(false);
            }

            if (statement is not null)
            {
                await output.WriteLineAsync(statement, cancellationToken).ConfigureAwait(false);
                await WriteBatchSeparatorAsync(output, dialect, cancellationToken).ConfigureAwait(false);
            }
        }

        // Sequences next: a column default may call nextval() on one (SharpCoreDB 2.3.17, issue #874).
        foreach (SequenceMetadata sequence in sequences)
        {
            (string? statement, string? note) = SqlScriptWriter.BuildSequenceStatement(sequence, dialect);
            await output.WriteLineAsync(string.Empty, cancellationToken).ConfigureAwait(false);
            if (note is not null)
            {
                await output.WriteLineAsync(note, cancellationToken).ConfigureAwait(false);
            }

            if (statement is not null)
            {
                await output.WriteLineAsync(statement, cancellationToken).ConfigureAwait(false);
                await WriteBatchSeparatorAsync(output, dialect, cancellationToken).ConfigureAwait(false);
            }
        }

        int indexes = 0;
        foreach (TableMetadata table in tables)
        {
            string create = SqlScriptWriter.BuildCreateTable(table, dialect);
            if (create.Length == 0)
            {
                await output.WriteLineAsync(
                    $"-- Table {dialect.QuoteQualifiedName(table.Name)} has no visible column to script.",
                    cancellationToken).ConfigureAwait(false);
                continue;
            }

            await output.WriteLineAsync(string.Empty, cancellationToken).ConfigureAwait(false);
            await output.WriteLineAsync(create, cancellationToken).ConfigureAwait(false);
            await WriteBatchSeparatorAsync(output, dialect, cancellationToken).ConfigureAwait(false);
            foreach (string indexStatement in SqlScriptWriter.BuildIndexStatements(table, dialect))
            {
                await output.WriteLineAsync(indexStatement, cancellationToken).ConfigureAwait(false);
                await WriteBatchSeparatorAsync(output, dialect, cancellationToken).ConfigureAwait(false);
                indexes++;
            }
        }

        foreach (TableMetadata view in views)
        {
            (string? statement, string? note) = SqlScriptWriter.BuildViewStatement(view, dialect);
            await output.WriteLineAsync(string.Empty, cancellationToken).ConfigureAwait(false);
            if (note is not null)
            {
                await output.WriteLineAsync(note, cancellationToken).ConfigureAwait(false);
            }

            if (statement is not null)
            {
                await output.WriteLineAsync(statement, cancellationToken).ConfigureAwait(false);
                await WriteBatchSeparatorAsync(output, dialect, cancellationToken).ConfigureAwait(false);
            }
        }

        foreach (ProcedureMetadata procedure in procedures)
        {
            await output.WriteLineAsync(string.Empty, cancellationToken).ConfigureAwait(false);
            if (dialect.Id != SqlExportDialect.Ansi)
            {
                await output.WriteLineAsync(
                    $"-- Procedure {dialect.QuoteQualifiedName(procedure.Name)} is SharpCoreDB-specific (parameters and BEGIN … END body) and is not converted for {dialect.DisplayName}.",
                    cancellationToken).ConfigureAwait(false);
                continue;
            }

            string ddl = (procedure.Ddl ?? string.Empty).Trim();
            if (ddl.Length == 0)
            {
                await output.WriteLineAsync(
                    $"-- Procedure {dialect.QuoteQualifiedName(procedure.Name)}: the active connection does not expose its definition.",
                    cancellationToken).ConfigureAwait(false);
                continue;
            }

            if (!ddl.EndsWith(';'))
            {
                ddl += ";";
            }

            await output.WriteLineAsync($"-- Procedure {dialect.QuoteQualifiedName(procedure.Name)}", cancellationToken)
                .ConfigureAwait(false);
            await output.WriteLineAsync(ddl, cancellationToken).ConfigureAwait(false);
        }

        return indexes;
    }

    private static async Task WriteBatchSeparatorAsync(
        ScriptOutput output,
        SqlExportDialect dialect,
        CancellationToken cancellationToken)
    {
        if (dialect.UsesBatchSeparator)
        {
            await output.WriteLineAsync(dialect.BatchSeparator, cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task<int> WriteDataAsync(
        ScriptOutput output,
        SqlExportDialect dialect,
        ViewerSessionState session,
        IReadOnlyList<TableMetadata> tables,
        int maxRows,
        CancellationToken cancellationToken)
    {
        await output.WriteLineAsync("\n-- ============ Data ============", cancellationToken).ConfigureAwait(false);
        int rows = 0;
        await using ISourceConnection source = await OpenSourceAsync(session, cancellationToken).ConfigureAwait(false);
        foreach (TableMetadata table in tables)
        {
            // Computed (GENERATED ALWAYS AS) columns are derived by the database; the INSERTs leave
            // them out and the SELECT does not read them either.
            IReadOnlyList<TableColumnMetadata> columns = SqlScriptWriter.InsertableColumns(table);
            string select = SqlScriptWriter.BuildSelectSql(table);
            if (columns.Count == 0 || select.Length == 0)
            {
                continue;
            }

            await output.WriteLineAsync(string.Empty, cancellationToken).ConfigureAwait(false);
            await output.WriteLineAsync(
                $"-- Data for {dialect.QuoteQualifiedName(table.Name)}", cancellationToken).ConfigureAwait(false);
            bool identityInsert = dialect.Id == SqlExportDialect.Tsql
                && SqlScriptWriter.HasAutoIncrementColumn(table);
            if (identityInsert)
            {
                await output.WriteLineAsync(
                    $"SET IDENTITY_INSERT {dialect.QuoteQualifiedName(table.Name)} ON;", cancellationToken)
                    .ConfigureAwait(false);
            }

            await using ISourceQuery query = await source
                .ExecuteReaderAsync(select, cancellationToken)
                .ConfigureAwait(false);
            DbDataReader reader = query.Reader;
            bool hasRow = await reader.ReadAsync(cancellationToken).ConfigureAwait(false);
            while (hasRow)
            {
                if (rows >= maxRows)
                {
                    throw new ExportLimitExceededException(
                        $"The export exceeded the {maxRows:N0} row limit. Take a database backup instead.");
                }

                var values = new object?[columns.Count];
                for (var index = 0; index < columns.Count; index++)
                {
                    object? value = index < reader.FieldCount ? reader.GetValue(index) : DBNull.Value;
                    values[index] = value is DBNull ? null : value;
                }

                await output.WriteLineAsync(
                    SqlScriptWriter.BuildInsertStatement(table.Name, columns, values, dialect), cancellationToken)
                    .ConfigureAwait(false);
                rows++;
                hasRow = await reader.ReadAsync(cancellationToken).ConfigureAwait(false);
            }

            if (identityInsert)
            {
                await output.WriteLineAsync(
                    $"SET IDENTITY_INSERT {dialect.QuoteQualifiedName(table.Name)} OFF;", cancellationToken)
                    .ConfigureAwait(false);
            }

            await WriteBatchSeparatorAsync(output, dialect, cancellationToken).ConfigureAwait(false);
        }

        return rows;
    }

    private async Task<ISourceConnection> OpenSourceAsync(
        ViewerSessionState session,
        CancellationToken cancellationToken)
    {
        if (session.ConnectionMode == ViewerConnectionMode.Server)
        {
            var serverConnection = new SharpCoreDB.Client.SharpCoreDBConnection(
                _connectionService.BuildServerConnectionString(session));
            await serverConnection.OpenAsync(cancellationToken).ConfigureAwait(false);
            return new ServerSourceConnection(
                serverConnection,
                Math.Max(1000, _options.QueryTimeoutSeconds * 1000));
        }

        var localConnection = new SharpCoreDB.Data.Provider.SharpCoreDBConnection(
            _connectionService.BuildLocalConnectionString(session));
        await localConnection.OpenAsync(cancellationToken).ConfigureAwait(false);
        return new LocalSourceConnection(localConnection, Math.Max(1, _options.QueryTimeoutSeconds));
    }

    private interface ISourceConnection : IAsyncDisposable
    {
        Task<ISourceQuery> ExecuteReaderAsync(string sql, CancellationToken cancellationToken);
    }

    private interface ISourceQuery : IAsyncDisposable
    {
        DbDataReader Reader { get; }
    }

    private sealed class LocalSourceConnection(
        SharpCoreDB.Data.Provider.SharpCoreDBConnection connection,
        int timeoutSeconds) : ISourceConnection
    {
        public async Task<ISourceQuery> ExecuteReaderAsync(string sql, CancellationToken cancellationToken)
        {
            var command = new SharpCoreDB.Data.Provider.SharpCoreDBCommand(sql, connection)
            {
                CommandTimeout = timeoutSeconds
            };
            try
            {
                DbDataReader reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
                return new LocalSourceQuery(command, reader);
            }
            catch
            {
                command.Dispose();
                throw;
            }
        }

        public async ValueTask DisposeAsync() => await connection.DisposeAsync().ConfigureAwait(false);

        private sealed class LocalSourceQuery(
            SharpCoreDB.Data.Provider.SharpCoreDBCommand command,
            DbDataReader reader) : ISourceQuery
        {
            public DbDataReader Reader => reader;

            public async ValueTask DisposeAsync()
            {
                await reader.DisposeAsync().ConfigureAwait(false);
                command.Dispose();
            }
        }
    }

    private sealed class ServerSourceConnection(
        SharpCoreDB.Client.SharpCoreDBConnection connection,
        int timeoutMilliseconds) : ISourceConnection
    {
        public async Task<ISourceQuery> ExecuteReaderAsync(string sql, CancellationToken cancellationToken)
        {
            SharpCoreDB.Client.SharpCoreDBCommand command = connection.CreateCommand();
            command.CommandText = sql;
            command.CommandTimeout = timeoutMilliseconds;
            try
            {
                DbDataReader reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
                return new ServerSourceQuery(reader);
            }
            catch
            {
                // The client command holds no unmanaged state; nothing to release on failure.
                throw;
            }
        }

        public async ValueTask DisposeAsync() => await connection.DisposeAsync().ConfigureAwait(false);

        private sealed class ServerSourceQuery(DbDataReader reader) : ISourceQuery
        {
            public DbDataReader Reader => reader;

            public async ValueTask DisposeAsync() => await reader.DisposeAsync().ConfigureAwait(false);
        }
    }

    private sealed class ScriptOutput(StreamWriter writer, long maxBytes)
    {
        private long _bytes;

        public async Task WriteLineAsync(string line, CancellationToken cancellationToken)
        {
            _bytes += Encoding.UTF8.GetByteCount(line) + 1;
            if (_bytes > maxBytes)
            {
                throw new ExportLimitExceededException(
                    $"The export exceeded the {maxBytes / (1024 * 1024)} MB size limit. Take a database backup instead.");
            }

            await writer.WriteLineAsync(line.AsMemory(), cancellationToken).ConfigureAwait(false);
        }

        public Task FlushAsync(CancellationToken cancellationToken) => writer.FlushAsync(cancellationToken);
    }

    private string ResolveSpoolDirectory() => string.IsNullOrWhiteSpace(_options.ExportSpoolDirectory)
        ? Path.Combine(ScdmsPaths.RootDirectory, "export-spool")
        : Path.GetFullPath(_options.ExportSpoolDirectory);

    private static void PurgeStaleSpools(string spoolDirectory)
    {
        DateTime cutoff = DateTime.UtcNow - TimeSpan.FromHours(1);
        foreach (string path in Directory.EnumerateFiles(spoolDirectory, "sql-*.sql"))
        {
            try
            {
                if (File.GetLastWriteTimeUtc(path) < cutoff)
                {
                    File.Delete(path);
                }
            }
            catch (IOException)
            {
                // Another request may still own the spool file.
            }
            catch (UnauthorizedAccessException)
            {
                // Best-effort cleanup of abandoned spool files.
            }
        }
    }

    private static void TryDelete(string filePath)
    {
        try
        {
            File.Delete(filePath);
        }
        catch (IOException)
        {
            // Best-effort cleanup of the spool file.
        }
        catch (UnauthorizedAccessException)
        {
            // Best-effort cleanup of the spool file.
        }
    }
}