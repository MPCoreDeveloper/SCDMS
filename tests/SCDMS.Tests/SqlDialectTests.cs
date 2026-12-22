using System.Globalization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using SharpCoreDB;
using SharpCoreDB.Data.Provider;
using Scdms.Models;
using Scdms.Services;

namespace Scdms.Tests;

/// <summary>
/// SharpCoreDB 2.3.16 selects a SQL dialect profile (Native, Sqlite, Postgres, TSql) and the SQLite rowid
/// mode per connection. The studio passes both to the embedded engine on every open and to the provider
/// connection string of every query; these tests pin that mapping and the engine behaviour it turns on.
/// </summary>
public sealed class SqlDialectTests
{
    private const string Password = "dialect-test-password";

    [Fact]
    public void LocalDatabaseOptions_MapsDialectAndRowIdModeToTheEngineConfig()
    {
        ViewerSessionState session = LocalSession(
            "unused",
            SqlDialectProfile.Postgres,
            SqliteRowIdBehavior.VirtualInteger);

        DatabaseOptions options = LocalDatabaseOptions.Create(session);

        Assert.Equal(SqlDialectKind.Postgres, options.DatabaseConfig?.SqlDialect);
        Assert.Equal(SharpCoreDB.SqliteRowIdMode.VirtualInteger, options.DatabaseConfig?.SqliteRowIdMode);
        Assert.False(options.IsReadOnly);
    }

    [Fact]
    public void BuildLocalConnectionString_CarriesDialectAndRowIdMode()
    {
        ServiceCollection services = new();
        services.AddSharpCoreDB();
        using ServiceProvider provider = services.BuildServiceProvider();
        ViewerConnectionService service = CreateConnectionService(provider);
        ViewerSessionState session = LocalSession(
            @"C:\data\notes", // NOSONAR(S1075): test-only fixture
            SqlDialectProfile.Sqlite,
            SqliteRowIdBehavior.VirtualInteger);

        var parsed = new SharpCoreDBConnectionStringBuilder
        {
            ConnectionString = service.BuildLocalConnectionString(session)
        };

        Assert.Equal(SqlDialectKind.Sqlite, parsed.Dialect);
        Assert.Equal(SharpCoreDB.SqliteRowIdMode.VirtualInteger, parsed.SqliteRowIdMode);
    }

    [Fact]
    public async Task SqliteDialect_WithVirtualRowId_AnswersRowidOnKeylessTables()
    {
        string databasePath = TempDatabasePath();
        try
        {
            ServiceCollection services = new();
            services.AddSharpCoreDB();
            await using ServiceProvider provider = services.BuildServiceProvider();
            await CreateDatabaseAsync(provider, databasePath);
            ViewerConnectionService service = CreateConnectionService(provider);

            await using var connection = new SharpCoreDBConnection(service.BuildLocalConnectionString(
                LocalSession(databasePath, SqlDialectProfile.Sqlite, SqliteRowIdBehavior.VirtualInteger)));
            await connection.OpenAsync(TestContext.Current.CancellationToken);
            await ExecuteAsync(connection, "CREATE TABLE notes (body TEXT NOT NULL);");
            await ExecuteAsync(connection, "INSERT INTO notes (body) VALUES ('alpha');");

            using var select = new SharpCoreDBCommand("SELECT rowid, body FROM notes;", connection) { CommandTimeout = 30 };
            await using var reader = await select.ExecuteReaderAsync(TestContext.Current.CancellationToken);

            Assert.True(await reader.ReadAsync(TestContext.Current.CancellationToken));
            Assert.Equal(1L, Convert.ToInt64(reader.GetValue(0), CultureInfo.InvariantCulture));
            Assert.Equal("alpha", reader.GetValue(1)?.ToString());
        }
        finally
        {
            DeleteDatabase(databasePath);
        }
    }

    [Fact]
    public async Task NativeDialect_RefusesRowidOnKeylessTables()
    {
        string databasePath = TempDatabasePath();
        try
        {
            ServiceCollection services = new();
            services.AddSharpCoreDB();
            await using ServiceProvider provider = services.BuildServiceProvider();
            await CreateDatabaseAsync(provider, databasePath);
            ViewerConnectionService service = CreateConnectionService(provider);

            await using var connection = new SharpCoreDBConnection(service.BuildLocalConnectionString(
                LocalSession(databasePath, SqlDialectProfile.Native, SqliteRowIdBehavior.NativeUlid)));
            await connection.OpenAsync(TestContext.Current.CancellationToken);
            await ExecuteAsync(connection, "CREATE TABLE notes (body TEXT NOT NULL);");
            await ExecuteAsync(connection, "INSERT INTO notes (body) VALUES ('alpha');");

            Exception error = await Assert.ThrowsAnyAsync<Exception>(async () =>
                _ = await ReadScalarAsync(connection, "SELECT rowid FROM notes;"));

            Assert.Contains("rowid", DescribeError(error), StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            DeleteDatabase(databasePath);
        }
    }

    [Fact]
    public async Task TSqlDialect_AcceptsTopWhileNativeDialectRefusesIt()
    {
        string databasePath = TempDatabasePath();
        try
        {
            ServiceCollection services = new();
            services.AddSharpCoreDB();
            await using ServiceProvider provider = services.BuildServiceProvider();
            await CreateDatabaseAsync(provider, databasePath);
            ViewerConnectionService service = CreateConnectionService(provider);

            await using (var tsql = new SharpCoreDBConnection(service.BuildLocalConnectionString(
                LocalSession(databasePath, SqlDialectProfile.TSql, SqliteRowIdBehavior.NativeUlid))))
            {
                await tsql.OpenAsync(TestContext.Current.CancellationToken);
                await ExecuteAsync(tsql, "CREATE TABLE notes (body TEXT NOT NULL);");
                await ExecuteAsync(tsql, "INSERT INTO notes (body) VALUES ('alpha');");

                Assert.Equal("alpha", await ReadScalarAsync(tsql, "SELECT TOP (1) body FROM notes;"));
            }

            await using var native = new SharpCoreDBConnection(service.BuildLocalConnectionString(
                LocalSession(databasePath, SqlDialectProfile.Native, SqliteRowIdBehavior.NativeUlid)));
            await native.OpenAsync(TestContext.Current.CancellationToken);
            await Assert.ThrowsAnyAsync<Exception>(async () =>
                _ = await ReadScalarAsync(native, "SELECT TOP (1) body FROM notes;"));
        }
        finally
        {
            DeleteDatabase(databasePath);
        }
    }

    private static ViewerConnectionService CreateConnectionService(IServiceProvider provider) => new(
        provider.GetRequiredService<DatabaseFactory>(),
        Options.Create(new ScdmsOptions()),
        new ConnectionRegistry(new InMemoryConnectionSessionStore()));

    private static ViewerSessionState LocalSession(
        string databasePath,
        SqlDialectProfile dialect,
        SqliteRowIdBehavior rowIdMode) => new()
    {
        Name = "dialect-test",
        ConnectionMode = ViewerConnectionMode.Local,
        LocalDatabasePath = databasePath,
        LocalStorageMode = DatabaseStorageMode.Directory,
        LocalSqlDialect = dialect,
        LocalSqliteRowIdMode = rowIdMode,
        Password = Password
    };

    private static async Task CreateDatabaseAsync(IServiceProvider provider, string databasePath)
    {
        DatabaseFactory factory = provider.GetRequiredService<DatabaseFactory>();
        await using var database = await Task.Run(
            () => factory.CreateWithOptions(databasePath, Password, DatabaseOptions.CreateDirectoryDefault()),
            TestContext.Current.CancellationToken);
    }

    private static async Task ExecuteAsync(SharpCoreDBConnection connection, string sql)
    {
        using var command = new SharpCoreDBCommand(sql, connection) { CommandTimeout = 30 };
        await command.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
    }

    private static async Task<string?> ReadScalarAsync(SharpCoreDBConnection connection, string sql)
    {
        using var command = new SharpCoreDBCommand(sql, connection) { CommandTimeout = 30 };
        await using var reader = await command.ExecuteReaderAsync(TestContext.Current.CancellationToken);
        return await reader.ReadAsync(TestContext.Current.CancellationToken)
            ? reader.GetValue(0)?.ToString()
            : null;
    }

    private static string DescribeError(Exception exception) =>
        string.Join(" | ", Chain(exception).Select(static item => item.Message));

    private static IEnumerable<Exception> Chain(Exception exception)
    {
        for (Exception? current = exception; current is not null; current = current.InnerException)
        {
            yield return current;
        }
    }

    private static string TempDatabasePath() =>
        Path.Combine(Path.GetTempPath(), "scdms-dialect-" + Guid.NewGuid().ToString("N"));

    private static void DeleteDatabase(string databasePath)
    {
        try
        {
            if (Directory.Exists(databasePath))
            {
                Directory.Delete(databasePath, recursive: true);
            }
        }
        catch (IOException)
        {
            // Temp cleanup only.
        }
        catch (UnauthorizedAccessException)
        {
            // Temp cleanup only.
        }
    }
}
