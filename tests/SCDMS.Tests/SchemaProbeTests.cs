using Microsoft.Extensions.DependencyInjection;
using SharpCoreDB;
using SharpCoreDB.Interfaces;

namespace Scdms.Tests;

public sealed class SchemaProbeTests
{
    [Fact]
    public async Task LocalSelect_SupportsPagingQuotedSortingAndKeyMetadata()
    {
        string databasePath = Path.Combine(
            Path.GetTempPath(),
            "scdms-schema-probe",
            Guid.NewGuid().ToString("N"));
        try
        {
            ServiceCollection services = new();
            services.AddSharpCoreDB();
            await using ServiceProvider provider = services.BuildServiceProvider();
            DatabaseFactory factory = provider.GetRequiredService<DatabaseFactory>();
            await using var database = await Task.Run(
                () => factory.CreateWithOptions(
                    databasePath,
                    "schema-probe-password",
                    DatabaseOptions.CreateDirectoryDefault()));

            await database.ExecuteSQLAsync("CREATE TABLE people (id INTEGER PRIMARY KEY, name TEXT, note TEXT);", TestContext.Current.CancellationToken);
            await database.ExecuteSQLAsync("INSERT INTO people (id, name, note) VALUES (1, 'Ada', NULL);", TestContext.Current.CancellationToken);
            await database.ExecuteSQLAsync("INSERT INTO people (id, name, note) VALUES (2, 'Grace', 'navy');", TestContext.Current.CancellationToken);
            await database.ExecuteSQLAsync("INSERT INTO people (id, name, note) VALUES (3, 'Linus', 'kernel');", TestContext.Current.CancellationToken);
            await database.ExecuteSQLAsync("CREATE TABLE notes (body TEXT);", TestContext.Current.CancellationToken);

            var rows = database.ExecuteQuery(
                "SELECT \"id\", \"name\", \"note\" FROM \"people\" ORDER BY \"id\" ASC LIMIT 2",
                []);
            var descendingQuoted = database.ExecuteQuery(
                "SELECT \"id\", \"name\", \"note\" FROM \"people\" ORDER BY \"id\" DESC LIMIT 2",
                []);
            var descendingUnquoted = database.ExecuteQuery(
                "SELECT \"id\", \"name\", \"note\" FROM \"people\" ORDER BY id DESC LIMIT 2",
                []);
            var page = database.ExecuteQuery(
                "SELECT \"id\", \"name\" FROM \"people\" ORDER BY \"id\" ASC LIMIT 2 OFFSET 1",
                []);

            Assert.Equal(2, rows.Count);
            Assert.Equal("1", rows[0]["id"]?.ToString());
            Assert.Equal("Ada", rows[0]["name"]?.ToString());
            Assert.Equal("navy", rows[1]["note"]?.ToString());
            Assert.Equal(["3", "2"], descendingQuoted.Select(row => row["id"]?.ToString()));
            Assert.Equal(["3", "2"], descendingUnquoted.Select(row => row["id"]?.ToString()));
            Assert.Equal(["2", "3"], page.Select(row => row["id"]?.ToString()));

            // A bare OFFSET must be rejected instead of silently returning page 1.
            Exception offsetError = Assert.ThrowsAny<Exception>(() =>
                database.ExecuteQuery(
                    "SELECT \"id\" FROM \"people\" ORDER BY \"id\" ASC OFFSET 1",
                    []));
            Assert.Contains("OFFSET", offsetError.Message, StringComparison.OrdinalIgnoreCase);

            var pragma = database.ExecuteQuery("PRAGMA table_info('people')", []);
            Assert.Equal(3, pragma.Count);
            Assert.Equal("id", pragma[0]["name"]?.ToString());
            Assert.Equal("1", pragma[0]["pk"]?.ToString());

            var metadataProvider = Assert.IsAssignableFrom<IMetadataProvider>(database);
            var people = Assert.Single(
                metadataProvider.GetTables(),
                table => string.Equals(table.Name, "people", StringComparison.OrdinalIgnoreCase));
            Assert.Equal(["id"], people.PrimaryKeyColumns);
            Assert.Null(people.RowIdColumn);

            var idColumn = Assert.Single(
                metadataProvider.GetColumns("people"),
                column => string.Equals(column.Name, "id", StringComparison.OrdinalIgnoreCase));
            Assert.True(idColumn.IsPrimaryKey);
            Assert.False(idColumn.IsNullable);

            var notes = Assert.Single(
                metadataProvider.GetTables(),
                table => string.Equals(table.Name, "notes", StringComparison.OrdinalIgnoreCase));
            Assert.Equal("_rowid", notes.RowIdColumn);
        }
        finally
        {
            TryDeleteDirectory(databasePath);
        }
    }

    [Fact]
    public async Task LocalSelect_SupportsParameterizedFiltersAndOffsetPaging()
    {
        string databasePath = Path.Combine(
            Path.GetTempPath(),
            "scdms-schema-probe",
            Guid.NewGuid().ToString("N"));
        try
        {
            ServiceCollection services = new();
            services.AddSharpCoreDB();
            await using ServiceProvider provider = services.BuildServiceProvider();
            DatabaseFactory factory = provider.GetRequiredService<DatabaseFactory>();
            await using var database = await Task.Run(
                () => factory.CreateWithOptions(
                    databasePath,
                    "schema-probe-password",
                    DatabaseOptions.CreateDirectoryDefault()));

            CancellationToken cancellationToken = TestContext.Current.CancellationToken;
            await database.ExecuteSQLAsync(
                "CREATE TABLE people (id INTEGER PRIMARY KEY, name TEXT, note TEXT);",
                cancellationToken);
            await database.ExecuteSQLAsync(
                "INSERT INTO people (id, name, note) VALUES (1, 'Ada', NULL);",
                cancellationToken);
            await database.ExecuteSQLAsync(
                "INSERT INTO people (id, name, note) VALUES (2, 'Grace', 'navy');",
                cancellationToken);
            await database.ExecuteSQLAsync(
                "INSERT INTO people (id, name, note) VALUES (3, 'Linus', 'kernel');",
                cancellationToken);
            await database.ExecuteSQLAsync(
                "INSERT INTO people (id, name, note) VALUES (4, '100% sure', NULL);",
                cancellationToken);
            await database.ExecuteSQLAsync(
                "INSERT INTO people (id, name, note) VALUES (5, '1000', NULL);",
                cancellationToken);

            // The exact SQL the table preview builds: a bound LIKE pattern plus ESCAPE, where ~, % and _
            // in the user value are literal characters.
            var contains = database.ExecuteQuery(
                "SELECT \"id\" FROM \"people\" WHERE \"name\" LIKE @f0 ESCAPE '~' ORDER BY \"id\" ASC LIMIT 11",
                new Dictionary<string, object?> { ["@f0"] = "%a%" });
            Assert.Equal(["1", "2"], contains.Select(row => row["id"]?.ToString()));

            var escaped = database.ExecuteQuery(
                "SELECT \"id\" FROM \"people\" WHERE \"name\" LIKE @f0 ESCAPE '~' ORDER BY \"id\" ASC LIMIT 11",
                new Dictionary<string, object?> { ["@f0"] = "%100~%%" });
            Assert.Equal(["4"], escaped.Select(row => row["id"]?.ToString()));

            // A typed comparison parameter and LIMIT/OFFSET skip a page and return the next one.
            var paged = database.ExecuteQuery(
                "SELECT \"id\" FROM \"people\" WHERE \"id\" >= @f0 ORDER BY \"id\" ASC LIMIT 2 OFFSET 1",
                new Dictionary<string, object?> { ["@f0"] = 2L });
            Assert.Equal(["3", "4"], paged.Select(row => row["id"]?.ToString()));

            var nulls = database.ExecuteQuery(
                "SELECT \"id\" FROM \"people\" WHERE \"note\" IS NULL ORDER BY \"id\" ASC LIMIT 11",
                []);
            Assert.Equal(["1", "4", "5"], nulls.Select(row => row["id"]?.ToString()));
        }
        finally
        {
            TryDeleteDirectory(databasePath);
        }
    }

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
