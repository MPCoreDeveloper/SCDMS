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
