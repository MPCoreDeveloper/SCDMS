using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using SharpCoreDB;
using SharpCoreDB.Data.Provider;
using SharpCoreDB.Interfaces;
using Scdms.Models;
using Scdms.Services;

namespace Scdms.Tests;

/// <summary>
/// SharpCoreDB 2.3.18 makes writer concurrency opt-in (<c>ConcurrencyMode.MultiWriter</c>, requirement R-CW).
/// The studio passes a connection's mode into the engine options and the provider connection string, exposes it
/// in the connection descriptor and capability contract, and refuses MultiWriter where it cannot be honoured
/// (single-file layout, or a provider build whose connection string cannot carry the mode).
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
        Assert.Equal(
            LocalDatabaseOptions.ProviderSupportsConcurrencyMode
                ? CapabilityState.Available
                : CapabilityState.Unavailable,
            feature.Studio);
        Assert.Contains("ConcurrencyMode", feature.Reason ?? string.Empty, StringComparison.Ordinal);
    }

    [Fact]
    public void ConcurrencyModeRefusal_CoversSingleFileAndProviderSupport()
    {
        Assert.Null(LocalDatabaseOptions.ConcurrencyModeRefusal(
            LocalConcurrencyMode.SingleWriter,
            DatabaseStorageMode.SingleFile));
        Assert.Contains(
            "directory layout only",
            LocalDatabaseOptions.ConcurrencyModeRefusal(
                LocalConcurrencyMode.MultiWriter,
                DatabaseStorageMode.SingleFile) ?? string.Empty,
            StringComparison.OrdinalIgnoreCase);

        string? directoryRefusal = LocalDatabaseOptions.ConcurrencyModeRefusal(
            LocalConcurrencyMode.MultiWriter,
            DatabaseStorageMode.Directory);
        if (LocalDatabaseOptions.ProviderSupportsConcurrencyMode)
        {
            Assert.Null(directoryRefusal);
        }
        else
        {
            Assert.Contains("ConcurrencyMode", directoryRefusal ?? string.Empty, StringComparison.Ordinal);
        }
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

        // The engine open still receives the mode (SingleFileDatabase ignores it in 2.3.18), so the refusal must
        // happen in the studio before a single-file connection is opened.
        Assert.Equal(ConcurrencyMode.MultiWriter, LocalDatabaseOptions.Create(session).DatabaseConfig?.ConcurrencyMode);
        Assert.Contains(
            "directory layout only",
            LocalDatabaseOptions.ConcurrencyModeRefusal(
                session.LocalConcurrencyMode,
                session.LocalStorageMode) ?? string.Empty,
            StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task ConnectAsync_RefusesMultiWriterWhenTheProviderCannotCarryIt()
    {
        if (LocalDatabaseOptions.ProviderSupportsConcurrencyMode)
        {
            return;
        }

        ServiceCollection services = new();
        services.AddSharpCoreDB();
        await using ServiceProvider provider = services.BuildServiceProvider();
        ViewerConnectionService service = CreateConnectionService(provider);
        var request = new ConnectionRequest
        {
            Name = "multi",
            ConnectionMode = ViewerConnectionMode.Local,
            LocalDatabasePath = TempDatabasePath(),
            LocalStorageMode = DatabaseStorageMode.Directory,
            LocalConcurrencyMode = LocalConcurrencyMode.MultiWriter,
            Password = Password
        };

        InvalidOperationException error = await Assert.ThrowsAsync<InvalidOperationException>(
            () => service.ConnectAsync(request, TestContext.Current.CancellationToken));
        Assert.Contains("ConcurrencyMode", error.Message, StringComparison.Ordinal);
    }

    private static ViewerConnectionService CreateConnectionService(IServiceProvider provider) => new(
        provider.GetRequiredService<DatabaseFactory>(),
        Options.Create(new ScdmsOptions()),
        new ConnectionRegistry(new InMemoryConnectionSessionStore()));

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

