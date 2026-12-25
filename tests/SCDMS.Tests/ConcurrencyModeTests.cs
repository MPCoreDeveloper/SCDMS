using System.Globalization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using SharpCoreDB;
using SharpCoreDB.Data.Provider;
using SharpCoreDB.Interfaces;
using Scdms.Models;
using Scdms.Services;

namespace Scdms.Tests;

/// <summary>
/// SharpCoreDB 2.3.18 makes writer concurrency opt-in (<c>ConcurrencyMode.MultiWriter</c>, requirement R-CW); 2.3.19
/// carries the mode through the ADO.NET provider and records the multi-writer layout, and 2.3.20 runs transactions
/// on the MVCC store and guards the layouts both ways. The studio passes a connection's mode into the engine
/// options and the provider connection string, exposes it in the connection descriptor and capability contract,
/// and refuses MultiWriter on the single-file layout.
/// </summary>
public sealed class ConcurrencyModeTests
{
    private const string Password = "concurrency-test-password";

    [Fact]
    public void LocalDatabaseOptions_MapsConcurrencyModeToTheEngineConfig()
    {
        ViewerSessionState single = LocalSession("unused", LocalConcurrencyMode.SingleWriter);
        ViewerSessionState multi = LocalSession("unused", LocalConcurrencyMode.MultiWriter);

        Assert.Equal(ConcurrencyMode.SingleWriter, LocalDatabaseOptions.Create(single).DatabaseConfig?.ConcurrencyMode);
        Assert.Equal(ConcurrencyMode.MultiWriter, LocalDatabaseOptions.Create(multi).DatabaseConfig?.ConcurrencyMode);
        Assert.Equal(
            ConcurrencyMode.MultiWriter,
            LocalDatabaseOptions.ToEngineConcurrencyMode(LocalConcurrencyMode.MultiWriter));
    }

    [Fact]
    public void BuildCapability_ReportsTheSelectedConcurrencyMode()
    {
        CapabilityContract contract = new CapabilityContractBuilder().Build(
            LocalSession("unused", LocalConcurrencyMode.MultiWriter));

        Assert.Equal("MultiWriter", contract.Connection?.ConcurrencyMode);
        FeatureCapability feature = Assert.Single(contract.Features, item => item.Id == "sql.multi-writer");
        Assert.Equal(CapabilityState.Available, feature.Engine);
        Assert.Equal(CapabilityState.Available, feature.Studio);
        Assert.True(feature.IsOffered);
        Assert.Contains("ConcurrencyMode", feature.Reason ?? string.Empty, StringComparison.Ordinal);
        Assert.Contains("provider carries the mode", feature.Reason ?? string.Empty, StringComparison.Ordinal);
        Assert.Contains("MVCC row store", feature.Reason ?? string.Empty, StringComparison.Ordinal);
        Assert.Contains("mvcc.layout", feature.Reason ?? string.Empty, StringComparison.Ordinal);
        Assert.Contains("single-writer open", feature.Reason ?? string.Empty, StringComparison.Ordinal);
        Assert.Contains("connection string", feature.Reason ?? string.Empty, StringComparison.Ordinal);
    }

    [Fact]
    public void ConcurrencyModeRefusal_CoversSingleFileAndDirectoryLayout()
    {
        Assert.Null(LocalDatabaseOptions.ConcurrencyModeRefusal(
            LocalConcurrencyMode.SingleWriter,
            DatabaseStorageMode.SingleFile));
        Assert.Null(LocalDatabaseOptions.ConcurrencyModeRefusal(
            LocalConcurrencyMode.SingleWriter,
            DatabaseStorageMode.Directory));

        string singleFileRefusal = LocalDatabaseOptions.ConcurrencyModeRefusal(
            LocalConcurrencyMode.MultiWriter,
            DatabaseStorageMode.SingleFile) ?? string.Empty;
        Assert.Contains("directory layout only", singleFileRefusal, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("single-writer engine", singleFileRefusal, StringComparison.OrdinalIgnoreCase);

        Assert.Null(LocalDatabaseOptions.ConcurrencyModeRefusal(
            LocalConcurrencyMode.MultiWriter,
            DatabaseStorageMode.Directory));
    }

    [Fact]
    public void BuildLocalConnectionString_CarriesMultiWriterMode()
    {
        ServiceCollection services = new();
        services.AddSharpCoreDB();
        using ServiceProvider provider = services.BuildServiceProvider();
        ViewerConnectionService service = CreateConnectionService(provider);

        Assert.Contains(
            "concurrencymode=multiwriter",
            service.BuildLocalConnectionString(LocalSession(
                @"C:\data\notes", // NOSONAR(S1075): test-only fixture
                LocalConcurrencyMode.MultiWriter)),
            StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(
            "concurrencymode=multiwriter",
            service.BuildLocalConnectionString(LocalSession(
                @"C:\data\notes", // NOSONAR(S1075): test-only fixture
                LocalConcurrencyMode.SingleWriter)),
            StringComparison.OrdinalIgnoreCase);

        var parsedMultiWriter = new SharpCoreDBConnectionStringBuilder
        {
            ConnectionString = service.BuildLocalConnectionString(LocalSession(
                @"C:\data\notes", // NOSONAR(S1075): test-only fixture
                LocalConcurrencyMode.MultiWriter))
        };
        Assert.Equal(ConcurrencyMode.MultiWriter, parsedMultiWriter.ConcurrencyMode);

        var parsedSingleWriter = new SharpCoreDBConnectionStringBuilder
        {
            ConnectionString = service.BuildLocalConnectionString(LocalSession(
                @"C:\data\notes", // NOSONAR(S1075): test-only fixture
                LocalConcurrencyMode.SingleWriter))
        };
        Assert.Equal(ConcurrencyMode.SingleWriter, parsedSingleWriter.ConcurrencyMode);
    }

    [Fact]
    public async Task MultiWriterDirectory_EngineOpensOnTheMvccStoreAndKeepsRows()
    {
        string databasePath = TempDatabasePath();
        try
        {
            ServiceCollection services = new();
            services.AddSharpCoreDB();
            await using ServiceProvider provider = services.BuildServiceProvider();
            DatabaseFactory factory = provider.GetRequiredService<DatabaseFactory>();
            ViewerSessionState session = LocalSession(databasePath, LocalConcurrencyMode.MultiWriter);

            await using (IDatabase database = await Task.Run(
                () => factory.CreateWithOptions(
                    databasePath,
                    Password,
                    LocalDatabaseOptions.Create(session)),
                TestContext.Current.CancellationToken))
            {
                Assert.Equal(
                    ConcurrencyMode.MultiWriter,
                    Assert.IsAssignableFrom<IMultiWriterDatabase>(database).ConcurrencyMode);
                await database.ExecuteSQLAsync(
                    "CREATE TABLE notes (id INTEGER PRIMARY KEY, body TEXT);",
                    TestContext.Current.CancellationToken);
                await database.ExecuteSQLAsync(
                    "INSERT INTO notes (id, body) VALUES (1, 'alpha');",
                    TestContext.Current.CancellationToken);
            }

            Assert.True(File.Exists(Path.Combine(databasePath, "mvcc.log")));

            await using (IDatabase reopened = await Task.Run(
                () => factory.CreateWithOptions(
                    databasePath,
                    Password,
                    LocalDatabaseOptions.Create(session)),
                TestContext.Current.CancellationToken))
            {
                Assert.Equal(
                    ConcurrencyMode.MultiWriter,
                    Assert.IsAssignableFrom<IMultiWriterDatabase>(reopened).ConcurrencyMode);
                Assert.Contains(
                    ((IMetadataProvider)reopened).GetTables(),
                    table => string.Equals(table.Name, "notes", StringComparison.Ordinal));
            }
        }
        finally
        {
            DeleteDatabase(databasePath);
        }
    }

    [Fact]
    public void MultiWriterSingleFile_OptionsCarryTheModeButTheStudioRefusesIt()
    {
        ViewerSessionState session = LocalSession("unused.scdb", LocalConcurrencyMode.MultiWriter) with
        {
            LocalStorageMode = DatabaseStorageMode.SingleFile
        };

        // The engine open still receives the mode, so the refusal must happen in the studio before a single-file
        // connection is opened; SharpCoreDB 2.3.19's factory refuses the mode for a .scdb path as well.
        Assert.Equal(ConcurrencyMode.MultiWriter, LocalDatabaseOptions.Create(session).DatabaseConfig?.ConcurrencyMode);
        Assert.Contains(
            "directory layout only",
            LocalDatabaseOptions.ConcurrencyModeRefusal(
                session.LocalConcurrencyMode,
                session.LocalStorageMode) ?? string.Empty,
            StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task ConnectAsync_RefusesMultiWriterOnTheSingleFileLayout()
    {
        ServiceCollection services = new();
        services.AddSharpCoreDB();
        await using ServiceProvider provider = services.BuildServiceProvider();
        ViewerConnectionService service = CreateConnectionService(provider);
        var request = new ConnectionRequest
        {
            Name = "multi-single-file",
            ConnectionMode = ViewerConnectionMode.Local,
            LocalDatabasePath = TempDatabasePath() + ".scdb",
            LocalStorageMode = DatabaseStorageMode.SingleFile,
            LocalConcurrencyMode = LocalConcurrencyMode.MultiWriter,
            Password = Password
        };

        InvalidOperationException error = await Assert.ThrowsAsync<InvalidOperationException>(
            () => service.ConnectAsync(request, TestContext.Current.CancellationToken));
        Assert.Contains("directory layout only", error.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task ConnectAsync_OpensANewMultiWriterDirectory_AndTheProviderCarriesTheMode()
    {
        string databasePath = TempDatabasePath();
        try
        {
            ServiceCollection services = new();
            services.AddSharpCoreDB();
            await using ServiceProvider provider = services.BuildServiceProvider();
            ViewerConnectionService service = CreateConnectionService(provider);
            var request = new ConnectionRequest
            {
                Name = "multi",
                ConnectionMode = ViewerConnectionMode.Local,
                LocalDatabasePath = databasePath,
                LocalStorageMode = DatabaseStorageMode.Directory,
                LocalConcurrencyMode = LocalConcurrencyMode.MultiWriter,
                Password = Password
            };
            CancellationToken cancellationToken = TestContext.Current.CancellationToken;

            ViewerSessionState session = await service.ConnectAsync(request, cancellationToken);

            Assert.Equal(LocalConcurrencyMode.MultiWriter, session.LocalConcurrencyMode);
            Assert.True(Directory.Exists(databasePath));
            Assert.True(File.Exists(Path.Combine(databasePath, "mvcc.layout")));

            await using (var connection = new SharpCoreDBConnection(service.BuildLocalConnectionString(session)))
            {
                await connection.OpenAsync(cancellationToken);
                Assert.Equal(ConcurrencyMode.MultiWriter, connection.ConcurrencyMode);
                using var create = new SharpCoreDBCommand(
                    "CREATE TABLE notes (id INTEGER PRIMARY KEY, body TEXT);",
                    connection);
                await create.ExecuteNonQueryAsync(cancellationToken);
                using var insert = new SharpCoreDBCommand(
                    "INSERT INTO notes (id, body) VALUES (1, 'alpha');",
                    connection);
                await insert.ExecuteNonQueryAsync(cancellationToken);
                await connection.CloseAsync();
            }

            Assert.True(File.Exists(Path.Combine(databasePath, "mvcc.log")));

            await using (var reopened = new SharpCoreDBConnection(service.BuildLocalConnectionString(session)))
            {
                await reopened.OpenAsync(cancellationToken);
                using var select = new SharpCoreDBCommand("SELECT body FROM notes;", reopened);
                await using var reader = await select.ExecuteReaderAsync(cancellationToken);
                Assert.True(await reader.ReadAsync(cancellationToken));
                Assert.Equal("alpha", Convert.ToString(reader.GetValue(0), CultureInfo.InvariantCulture));
            }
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

    [Fact]
    public async Task MultiWriterOpen_OfASingleWriterDirectory_IsRefused_AndLeavesItIntact()
    {
        string databasePath = TempDatabasePath();
        try
        {
            ServiceCollection services = new();
            services.AddSharpCoreDB();
            await using ServiceProvider provider = services.BuildServiceProvider();
            DatabaseFactory factory = provider.GetRequiredService<DatabaseFactory>();
            ViewerSessionState singleSession = LocalSession(databasePath, LocalConcurrencyMode.SingleWriter);
            ViewerSessionState multiSession = LocalSession(databasePath, LocalConcurrencyMode.MultiWriter);

            await using (IDatabase single = await Task.Run(
                () => factory.CreateWithOptions(databasePath, Password, LocalDatabaseOptions.Create(singleSession)),
                TestContext.Current.CancellationToken))
            {
                await single.ExecuteSQLAsync(
                    "CREATE TABLE accounts (id INTEGER PRIMARY KEY, balance INTEGER);",
                    TestContext.Current.CancellationToken);
                await single.ExecuteSQLAsync(
                    "INSERT INTO accounts (id, balance) VALUES (1, 100);",
                    TestContext.Current.CancellationToken);
            }

            InvalidOperationException refused = await Assert.ThrowsAsync<InvalidOperationException>(
                () => Task.Run(
                    () => factory.CreateWithOptions(databasePath, Password, LocalDatabaseOptions.Create(multiSession)),
                    TestContext.Current.CancellationToken));
            Assert.Contains("MultiWriter", refused.Message, StringComparison.Ordinal);
            Assert.False(File.Exists(Path.Combine(databasePath, "mvcc.layout")));

            await using IDatabase reopened = await Task.Run(
                () => factory.CreateWithOptions(databasePath, Password, LocalDatabaseOptions.Create(singleSession)),
                TestContext.Current.CancellationToken);
            var rows = reopened.ExecuteQuery("SELECT balance FROM accounts WHERE id = 1", []);
            Assert.Equal(100L, Convert.ToInt64(Assert.Single(rows)["balance"], CultureInfo.InvariantCulture));
        }
        finally
        {
            DeleteDatabase(databasePath);
        }
    }

    private static ViewerSessionState LocalSession(string databasePath, LocalConcurrencyMode concurrencyMode) => new()
    {
        Name = "concurrency-test",
        ConnectionMode = ViewerConnectionMode.Local,
        LocalDatabasePath = databasePath,
        LocalStorageMode = DatabaseStorageMode.Directory,
        LocalConcurrencyMode = concurrencyMode,
        Password = Password
    };

    private static string TempDatabasePath() =>
        Path.Combine(Path.GetTempPath(), "scdms-concurrency-" + Guid.NewGuid().ToString("N"));

    private static void DeleteDatabase(string databasePath)
    {
        try
        {
            if (Directory.Exists(databasePath))
            {
                Directory.Delete(databasePath, recursive: true);
            }

            if (File.Exists(databasePath))
            {
                File.Delete(databasePath);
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

