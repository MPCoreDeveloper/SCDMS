using System.Data.Common;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Options;
using Scdms.Models;
using SharpCoreDB.Client;
using SharpCoreDB.Data.Provider;

namespace Scdms.Services;

/// <summary>
/// Re-executes one successful statement, spools CSV/JSON to disk and returns the path for streaming.
/// </summary>
public sealed class QueryExportService(IOptions<ScdmsOptions> options) : IQueryExportService
{
    private static readonly JsonWriterOptions JsonOptions = new()
    {
        Indented = false
    };

    private readonly ScdmsOptions _options = options.Value;

    public async Task<SpooledExport> CreateAsync(
        ExportSource source,
        ExportFormat format,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (string.IsNullOrWhiteSpace(source.Sql))
        {
            throw new ArgumentException("No statement is available for export.", nameof(source));
        }

        string extension = format == ExportFormat.Csv ? "csv" : "json";
        string spoolDirectory = string.IsNullOrWhiteSpace(_options.ExportSpoolDirectory)
            ? Path.Combine(ScdmsPaths.RootDirectory, "export-spool")
            : Path.GetFullPath(_options.ExportSpoolDirectory);
        Directory.CreateDirectory(spoolDirectory);
        PurgeStaleSpools(spoolDirectory);
        string filePath = Path.Combine(spoolDirectory, $"export-{Guid.NewGuid():N}.{extension}");
        string contentType = format == ExportFormat.Csv
            ? "text/csv; charset=utf-8"
            : "application/json; charset=utf-8";
        string fileName = $"scdms-export-{DateTime.UtcNow:yyyyMMdd-HHmmss}.{extension}";

        try
        {
            await using FileStream output = new(
                filePath,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None,
                bufferSize: 64 * 1024,
                FileOptions.Asynchronous | FileOptions.SequentialScan);
            int rows = source.ConnectionMode == ViewerConnectionMode.Server
                ? await WriteServerExportAsync(source, format, output, cancellationToken).ConfigureAwait(false)
                : await WriteLocalExportAsync(source, format, output, cancellationToken).ConfigureAwait(false);
            await output.FlushAsync(cancellationToken).ConfigureAwait(false);
            return new SpooledExport
            {
                FilePath = filePath,
                ContentType = contentType,
                FileName = fileName,
                Bytes = output.Length,
                Rows = rows
            };
        }
        catch
        {
            TryDelete(filePath);
            throw;
        }
    }

    public void Delete(SpooledExport export)
    {
        if (export is not null)
        {
            TryDelete(export.FilePath);
        }
    }

    private async Task<int> WriteLocalExportAsync(
        ExportSource source,
        ExportFormat format,
        Stream output,
        CancellationToken cancellationToken)
    {
        await using SharpCoreDB.Data.Provider.SharpCoreDBConnection connection = new(source.ConnectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        using SharpCoreDB.Data.Provider.SharpCoreDBCommand command = new(source.Sql, connection)
        {
            CommandTimeout = Math.Max(1, source.TimeoutSeconds)
        };
        AddLocalParameters(command, source.Parameters);

        await using DbDataReader reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await WriteReaderAsync(reader, format, output, cancellationToken).ConfigureAwait(false);
    }

    private async Task<int> WriteServerExportAsync(
        ExportSource source,
        ExportFormat format,
        Stream output,
        CancellationToken cancellationToken)
    {
        await using SharpCoreDB.Client.SharpCoreDBConnection connection = new(source.ConnectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        SharpCoreDB.Client.SharpCoreDBCommand command = connection.CreateCommand();
        command.CommandText = source.Sql;
        command.CommandTimeout = Math.Max(1000, source.TimeoutSeconds * 1000);
        AddServerParameters(command, source.Parameters);

        await using DbDataReader reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await WriteReaderAsync(reader, format, output, cancellationToken).ConfigureAwait(false);
    }

    private async Task<int> WriteReaderAsync(
        DbDataReader reader,
        ExportFormat format,
        Stream output,
        CancellationToken cancellationToken)
    {
        int maxRows = Math.Max(1, _options.MaxExportRows);
        long maxBytes = Math.Max(1024, _options.MaxExportBytes);
        int rows = 0;

        if (format == ExportFormat.Csv)
        {
            await using StreamWriter writer = new(
                output,
                new UTF8Encoding(encoderShouldEmitUTF8Identifier: true),
                bufferSize: 64 * 1024,
                leaveOpen: true);
            writer.NewLine = "\r\n";

            // Prime the reader: the gRPC client fills its column metadata with the first response frame.
            bool hasRow = await reader.ReadAsync(cancellationToken).ConfigureAwait(false);
            string[] headers = Enumerable.Range(0, reader.FieldCount)
                .Select(reader.GetName)
                .Select(ExportValueFormatter.ToCsv)
                .ToArray();
            await writer.WriteLineAsync(string.Join(',', headers).AsMemory(), cancellationToken).ConfigureAwait(false);

            while (hasRow)
            {
                EnsureCanWriteRow(rows, maxRows);
                string[] values = new string[reader.FieldCount];
                for (int index = 0; index < reader.FieldCount; index++)
                {
                    values[index] = ExportValueFormatter.ToCsv(ReadValue(reader, index));
                }

                await writer.WriteLineAsync(string.Join(',', values).AsMemory(), cancellationToken).ConfigureAwait(false);
                rows++;
                hasRow = await reader.ReadAsync(cancellationToken).ConfigureAwait(false);
            }

            await writer.FlushAsync(cancellationToken).ConfigureAwait(false);
        }
        else
        {
            using Utf8JsonWriter writer = new(output, JsonOptions);
            writer.WriteStartArray();

            // Prime the reader: the gRPC client fills its column metadata with the first response frame.
            bool hasRow = await reader.ReadAsync(cancellationToken).ConfigureAwait(false);
            string[] columns = Enumerable.Range(0, reader.FieldCount).Select(reader.GetName).ToArray();

            while (hasRow)
            {
                EnsureCanWriteRow(rows, maxRows);
                writer.WriteStartObject();
                for (int index = 0; index < reader.FieldCount; index++)
                {
                    ExportValueFormatter.WriteJsonProperty(writer, columns[index], ReadValue(reader, index));
                }

                writer.WriteEndObject();
                rows++;
                if (rows % 256 == 0)
                {
                    await writer.FlushAsync(cancellationToken).ConfigureAwait(false);
                    EnsureByteLimit(output, maxBytes);
                }

                hasRow = await reader.ReadAsync(cancellationToken).ConfigureAwait(false);
            }

            writer.WriteEndArray();
            await writer.FlushAsync(cancellationToken).ConfigureAwait(false);
        }

        EnsureByteLimit(output, maxBytes);
        return rows;
    }

    private static void EnsureCanWriteRow(int rows, int maxRows)
    {
        if (rows >= maxRows)
        {
            throw new ExportLimitExceededException(
                $"The export exceeded the {maxRows:N0} row limit. Narrow the query and try again.");
        }
    }

    private static void EnsureByteLimit(Stream output, long maxBytes)
    {
        if (output.Position > maxBytes)
        {
            throw new ExportLimitExceededException(
                $"The export exceeded the {maxBytes / (1024 * 1024)} MB size limit. Narrow the query and try again.");
        }
    }

    private static object? ReadValue(DbDataReader reader, int index)
    {
        object value = reader.GetValue(index);
        return value is DBNull ? null : value;
    }

    private static void AddLocalParameters(
        SharpCoreDB.Data.Provider.SharpCoreDBCommand command,
        IReadOnlyDictionary<string, object?> parameters)
    {
        foreach ((string name, object? value) in parameters)
        {
            string normalizedName = name.StartsWith('@') ? name : $"@{name}";
            command.Parameters.Add(normalizedName, value);
        }
    }

    private static void AddServerParameters(
        SharpCoreDB.Client.SharpCoreDBCommand command,
        IReadOnlyDictionary<string, object?> parameters)
    {
        foreach ((string name, object? value) in parameters)
        {
            string normalizedName = name.StartsWith('@') ? name : $"@{name}";
            command.AddParameter(normalizedName, value);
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

    private static void PurgeStaleSpools(string spoolDirectory)
    {
        DateTime cutoff = DateTime.UtcNow - TimeSpan.FromHours(1);
        foreach (string path in Directory.EnumerateFiles(spoolDirectory, "export-*.*"))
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
}