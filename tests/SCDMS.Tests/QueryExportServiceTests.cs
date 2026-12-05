using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Scdms.Models;
using Scdms.Services;
using SharpCoreDB;
using SharpCoreDB.Data.Provider;

namespace Scdms.Tests;

public sealed class QueryExportServiceTests
{
    private const string Password = "export-test-password";

    [Fact]
    public async Task CsvExport_SpoolsEscapedRowsAndDeletesTheSpoolFile()
    {
        string databasePath = CreateDatabasePath();
        string spoolDirectory = CreateSpoolPath();
        try
        {
            string connectionString = await CreateSeededDatabaseAsync(databasePath);
            QueryExportService service = CreateService(spoolDirectory);

            SpooledExport export = await service.CreateAsync(
                CreateSource(connectionString),
                ExportFormat.Csv,
                TestContext.Current.CancellationToken);

            Assert.Equal(2, export.Rows);
            Assert.True(export.Bytes > 0);
            Assert.True(File.Exists(export.FilePath));
            string csv = (await File.ReadAllTextAsync(export.FilePath, TestContext.Current.CancellationToken)).TrimStart('\uFEFF');
            string[] lines = csv.Split(["\r\n"], StringSplitOptions.RemoveEmptyEntries);
            Assert.Equal("id,name,note", lines[0]);
            Assert.Contains("\"Ada, \"\"Countess\"\"\"", lines[1], StringComparison.Ordinal);
            Assert.Equal("2,Grace,", lines[2]);

            service.Delete(export);
            Assert.False(File.Exists(export.FilePath));
        }
        finally
        {
            TryDeleteDirectory(databasePath);
            TryDeleteDirectory(spoolDirectory);
        }
    }

    [Fact]
    public async Task JsonExport_WritesTypedObjectsAndHonoursParameters()
    {
        string databasePath = CreateDatabasePath();
        string spoolDirectory = CreateSpoolPath();
        try
        {
            string connectionString = await CreateSeededDatabaseAsync(databasePath);
            QueryExportService service = CreateService(spoolDirectory);
            ExportSource source = CreateSource(
                connectionString,
                "SELECT id, name, note FROM export_people WHERE id >= @minimum ORDER BY id;",
                new Dictionary<string, object?> { ["minimum"] = 2L });

            SpooledExport export = await service.CreateAsync(
                source,
                ExportFormat.Json,
                TestContext.Current.CancellationToken);

            using JsonDocument document = JsonDocument.Parse(
                await File.ReadAllTextAsync(export.FilePath, TestContext.Current.CancellationToken));
            Assert.Equal(1, export.Rows);
            JsonElement row = Assert.Single(document.RootElement.EnumerateArray());
            Assert.Equal(2, row.GetProperty("id").GetInt32());
            Assert.Equal("Grace", row.GetProperty("name").GetString());
            Assert.Equal(JsonValueKind.Null, row.GetProperty("note").ValueKind);

            service.Delete(export);
        }
        finally
        {
            TryDeleteDirectory(databasePath);
            TryDeleteDirectory(spoolDirectory);
        }
    }

    [Fact]
    public async Task Export_ThrowsAtRowLimitAndRemovesPartialSpoolFile()
    {
        string databasePath = CreateDatabasePath();
        string spoolDirectory = CreateSpoolPath();
        try
        {
            string connectionString = await CreateSeededDatabaseAsync(databasePath);
            QueryExportService exactLimit = CreateService(spoolDirectory, maxRows: 2);
            SpooledExport exact = await exactLimit.CreateAsync(
                CreateSource(connectionString),
                ExportFormat.Csv,
                TestContext.Current.CancellationToken);
            Assert.Equal(2, exact.Rows);
            exactLimit.Delete(exact);

            QueryExportService service = CreateService(spoolDirectory, maxRows: 1);

            await Assert.ThrowsAsync<ExportLimitExceededException>(() =>
                service.CreateAsync(
                    CreateSource(connectionString),
                    ExportFormat.Csv,
                    TestContext.Current.CancellationToken));

            Assert.Empty(Directory.GetFiles(spoolDirectory));
        }
        finally
        {
            TryDeleteDirectory(databasePath);
            TryDeleteDirectory(spoolDirectory);
        }
    }

    [Fact]
    public void CsvFormatter_FormatsEverySupportedValueFamily()
    {
        using JsonDocument document = JsonDocument.Parse("{\"a\":1}");
        Assert.Equal(string.Empty, ExportValueFormatter.ToCsv(DBNull.Value));
        Assert.Equal("AQID", ExportValueFormatter.ToCsv(new byte[] { 1, 2, 3 }));
        Assert.Equal("2026-12-03T10:11:12.0000000Z", ExportValueFormatter.ToCsv(new DateTime(2026, 12, 3, 10, 11, 12, DateTimeKind.Utc)));
        Assert.Equal("2026-12-03T10:11:12.0000000+00:00", ExportValueFormatter.ToCsv(new DateTimeOffset(2026, 12, 3, 10, 11, 12, TimeSpan.Zero)));
        Assert.Equal("2026-12-03", ExportValueFormatter.ToCsv(new DateOnly(2026, 12, 3)));
        Assert.Equal("10:11:12.0000000", ExportValueFormatter.ToCsv(new TimeOnly(10, 11, 12)));
        Assert.Equal("\"{\"\"a\"\":1}\"", ExportValueFormatter.ToCsv(document.RootElement));
        Assert.Equal("12.5", ExportValueFormatter.ToCsv(12.5m));
        Assert.Equal("Monday", ExportValueFormatter.ToCsv(DayOfWeek.Monday));
        Assert.NotEmpty(ExportValueFormatter.ToCsv(new object()));
    }

    [Fact]
    public void JsonFormatter_FormatsEverySupportedValueFamily()
    {
        using JsonDocument document = JsonDocument.Parse("{\"a\":1}");
        using MemoryStream stream = new();
        using (Utf8JsonWriter writer = new(stream))
        {
            writer.WriteStartObject();
            ExportValueFormatter.WriteJsonProperty(writer, "dbnull", DBNull.Value);
            ExportValueFormatter.WriteJsonProperty(writer, "string", "text");
            ExportValueFormatter.WriteJsonProperty(writer, "bytes", new byte[] { 1, 2, 3 });
            ExportValueFormatter.WriteJsonProperty(writer, "sbyte", (sbyte)-1);
            ExportValueFormatter.WriteJsonProperty(writer, "byte", (byte)1);
            ExportValueFormatter.WriteJsonProperty(writer, "short", (short)-2);
            ExportValueFormatter.WriteJsonProperty(writer, "ushort", (ushort)2);
            ExportValueFormatter.WriteJsonProperty(writer, "uint", 3u);
            ExportValueFormatter.WriteJsonProperty(writer, "long", -4L);
            ExportValueFormatter.WriteJsonProperty(writer, "ulong", 4UL);
            ExportValueFormatter.WriteJsonProperty(writer, "decimal", 12.5m);
            ExportValueFormatter.WriteJsonProperty(writer, "float", 1.25f);
            ExportValueFormatter.WriteJsonProperty(writer, "double", 2.5d);
            ExportValueFormatter.WriteJsonProperty(writer, "infinity", double.PositiveInfinity);
            ExportValueFormatter.WriteJsonProperty(writer, "date", new DateTime(2026, 12, 3, 10, 11, 12, DateTimeKind.Utc));
            ExportValueFormatter.WriteJsonProperty(writer, "dateOffset", new DateTimeOffset(2026, 12, 3, 10, 11, 12, TimeSpan.Zero));
            ExportValueFormatter.WriteJsonProperty(writer, "dateOnly", new DateOnly(2026, 12, 3));
            ExportValueFormatter.WriteJsonProperty(writer, "timeOnly", new TimeOnly(10, 11, 12));
            ExportValueFormatter.WriteJsonProperty(writer, "json", document.RootElement);
            ExportValueFormatter.WriteJsonProperty(writer, "enum", DayOfWeek.Monday);
            ExportValueFormatter.WriteJsonProperty(writer, "object", new object());
            writer.WriteEndObject();
        }

        using JsonDocument result = JsonDocument.Parse(stream.ToArray());
        JsonElement root = result.RootElement;
        Assert.Equal(JsonValueKind.Null, root.GetProperty("dbnull").ValueKind);
        Assert.Equal("text", root.GetProperty("string").GetString());
        Assert.Equal("AQID", root.GetProperty("bytes").GetString());
        Assert.Equal(-1, root.GetProperty("sbyte").GetSByte());
        Assert.Equal(1, root.GetProperty("byte").GetByte());
        Assert.Equal(-2, root.GetProperty("short").GetInt16());
        Assert.Equal(2, root.GetProperty("ushort").GetUInt16());
        Assert.Equal(3u, root.GetProperty("uint").GetUInt32());
        Assert.Equal(-4L, root.GetProperty("long").GetInt64());
        Assert.Equal(4UL, root.GetProperty("ulong").GetUInt64());
        Assert.Equal(12.5m, root.GetProperty("decimal").GetDecimal());
        Assert.Equal(1.25f, root.GetProperty("float").GetSingle());
        Assert.Equal(2.5d, root.GetProperty("double").GetDouble());
        Assert.Equal("Infinity", root.GetProperty("infinity").GetString());
        Assert.Equal("2026-12-03T10:11:12.0000000Z", root.GetProperty("date").GetString());
        Assert.Equal("2026-12-03T10:11:12.0000000+00:00", root.GetProperty("dateOffset").GetString());
        Assert.Equal("2026-12-03", root.GetProperty("dateOnly").GetString());
        Assert.Equal("10:11:12.0000000", root.GetProperty("timeOnly").GetString());
        Assert.Equal(1, root.GetProperty("json").GetProperty("a").GetInt32());
        Assert.Equal("Monday", root.GetProperty("enum").GetString());
        Assert.NotEmpty(root.GetProperty("object").GetString() ?? string.Empty);
    }

    [Fact]
    public void CsvFormatter_EscapesCommasQuotesAndNull()
    {
        Assert.Equal(string.Empty, ExportValueFormatter.ToCsv(null));
        Assert.Equal("\"a,b\"", ExportValueFormatter.ToCsv("a,b"));
        Assert.Equal("\"He said \"\"hi\"\"\"", ExportValueFormatter.ToCsv("He said \"hi\""));
        Assert.Equal("true", ExportValueFormatter.ToCsv(true));
        Assert.Equal(
            "2026-12-03T10:11:12.0000000+00:00",
            ExportValueFormatter.ToCsv(new DateTimeOffset(2026, 12, 3, 10, 11, 12, TimeSpan.Zero)));
    }

    [Fact]
    public void JsonFormatter_WritesNativeScalarsAndStringsNonFiniteNumbers()
    {
        using MemoryStream stream = new();
        using (Utf8JsonWriter writer = new(stream))
        {
            writer.WriteStartObject();
            ExportValueFormatter.WriteJsonProperty(writer, "null", null);
            ExportValueFormatter.WriteJsonProperty(writer, "bool", true);
            ExportValueFormatter.WriteJsonProperty(writer, "number", 42);
            ExportValueFormatter.WriteJsonProperty(writer, "guid", Guid.Parse("11111111-1111-1111-1111-111111111111"));
            ExportValueFormatter.WriteJsonProperty(writer, "nan", double.NaN);
            writer.WriteEndObject();
        }

        using JsonDocument document = JsonDocument.Parse(stream.ToArray());
        JsonElement root = document.RootElement;
        Assert.Equal(JsonValueKind.Null, root.GetProperty("null").ValueKind);
        Assert.True(root.GetProperty("bool").GetBoolean());
        Assert.Equal(42, root.GetProperty("number").GetInt32());
        Assert.Equal("11111111-1111-1111-1111-111111111111", root.GetProperty("guid").GetString());
        Assert.Equal("NaN", root.GetProperty("nan").GetString());
    }

    private static QueryExportService CreateService(string spoolDirectory, int maxRows = 100) =>
        new(Options.Create(new ScdmsOptions
        {
            ExportSpoolDirectory = spoolDirectory,
            MaxExportRows = maxRows,
            MaxExportBytes = 1024 * 1024
        }));

    private static ExportSource CreateSource(
        string connectionString,
        string sql = "SELECT id, name, note FROM export_people ORDER BY id;",
        IReadOnlyDictionary<string, object?>? parameters = null) => new()
    {
        Sql = sql,
        Parameters = parameters ?? new Dictionary<string, object?>(),
        ConnectionMode = ViewerConnectionMode.Local,
        ConnectionString = connectionString,
        TimeoutSeconds = 10
    };

    private static async Task<string> CreateSeededDatabaseAsync(string databasePath)
    {
        ServiceCollection services = new();
        services.AddSharpCoreDB();
        await using ServiceProvider provider = services.BuildServiceProvider();
        DatabaseFactory factory = provider.GetRequiredService<DatabaseFactory>();
        await using (var database = await Task.Run(
            () => factory.CreateWithOptions(databasePath, Password, DatabaseOptions.CreateDirectoryDefault())))
        {
            System.Diagnostics.Debug.WriteLine($"Seeded export database at {databasePath}.");
        }

        SharpCoreDBConnectionStringBuilder builder = new()
        {
            Path = databasePath,
            Password = Password,
            ReadOnly = false,
            Cache = "Private"
        };
        await using SharpCoreDBConnection connection = new(builder.ConnectionString);
        await connection.OpenAsync(TestContext.Current.CancellationToken);

        using (SharpCoreDBCommand create = new(
            "CREATE TABLE export_people (id INTEGER PRIMARY KEY, name TEXT, note TEXT);",
            connection))
        {
            await create.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
        }

        foreach ((long id, string name, string? note) in new[]
                 {
                     (1L, "Ada, \"Countess\"", (string?)null),
                     (2L, "Grace", (string?)null)
                 })
        {
            using SharpCoreDBCommand insert = new(
                "INSERT INTO export_people (id, name, note) VALUES (@id, @name, @note);",
                connection);
            insert.Parameters.Add("@id", id);
            insert.Parameters.Add("@name", name);
            insert.Parameters.Add("@note", note);
            await insert.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
        }

        return builder.ConnectionString;
    }

    private static string CreateDatabasePath() =>
        Path.Combine(Path.GetTempPath(), "scdms-export-tests", Guid.NewGuid().ToString("N"));
    private static string CreateSpoolPath() =>
        Path.Combine(Path.GetTempPath(), "scdms-export-spool", Guid.NewGuid().ToString("N"));

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
        }
        catch (IOException exception)
        {
            System.Diagnostics.Debug.WriteLine($"Cleanup failed: {exception.Message}");
        }
        catch (UnauthorizedAccessException exception)
        {
            System.Diagnostics.Debug.WriteLine($"Cleanup denied: {exception.Message}");
        }
    }
}
