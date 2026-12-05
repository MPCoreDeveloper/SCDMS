using Microsoft.Extensions.DependencyInjection;
using SharpCoreDB;

namespace SCDMS.Tests;

/// <summary>
/// Verifies that the application's exact SharpCoreDB package line can open a local
/// directory database, write data, query it and reopen it on .NET 11.
/// </summary>
public sealed class SharpCoreDbIntegrationTests
{
    [Fact]
    public async Task LocalDirectoryDatabase_RoundTripsDataAndPersistsAcrossReopen()
    {
        string databasePath = Path.Combine(
            Path.GetTempPath(),
            "scdms-tests",
            Guid.NewGuid().ToString("N"));

        Directory.CreateDirectory(databasePath);

        try
        {
            ServiceCollection services = new();
            services.AddSharpCoreDB();
            await using ServiceProvider provider = services.BuildServiceProvider();
            DatabaseFactory factory = provider.GetRequiredService<DatabaseFactory>();

            await using (var database = await Task.Run(
                () => factory.CreateWithOptions(databasePath, "phase0-test-password", DatabaseOptions.CreateDirectoryDefault())))
            {
                await database.ExecuteSQLAsync("CREATE TABLE people (id INTEGER PRIMARY KEY AUTOINCREMENT, name TEXT NOT NULL);", TestContext.Current.CancellationToken);
                await database.ExecuteSQLAsync("INSERT INTO people (name) VALUES ('Ada Lovelace');", TestContext.Current.CancellationToken);

                var rows = database.ExecuteQuery("SELECT id, name FROM people;", []);

                Assert.Single(rows);
                Assert.Equal("Ada Lovelace", rows[0]["name"]?.ToString());
            }

            await using (var reopened = await Task.Run(
                () => factory.CreateWithOptions(databasePath, "phase0-test-password", DatabaseOptions.CreateDirectoryDefault())))
            {
                var rows = reopened.ExecuteQuery("SELECT name FROM people;", []);

                Assert.Single(rows);
                Assert.Equal("Ada Lovelace", rows[0]["name"]?.ToString());
            }
        }
        finally
        {
            try
            {
                Directory.Delete(databasePath, recursive: true);
            }
            catch (IOException)
            {
                // Cleanup is best-effort; the unique temp directory never affects other tests.
            }
        }
    }
}
