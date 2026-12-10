using Microsoft.Extensions.DependencyInjection;
using SharpCoreDB;
using Scdms.Models;
using Scdms.Services;

namespace Scdms.Tests;

/// <summary>
/// Exercises the storage-format conversion against the real engine: SharpCoreDB 2.3.9 replaced the old block
/// copy (which produced an empty database) with a logical copy, so the target must come back with the rows
/// and the schema, and the source must stay untouched.
/// </summary>
public sealed class DatabaseStorageConversionServiceTests
{
    private const string SourcePassword = "conversion-source-password";

    private const string TargetPassword = "conversion-target-password";

    [Fact]
    public async Task ConvertsDirectoryToSingleFileAndKeepsTheRows()
    {
        string sourcePath = CreateDirectoryPath("src");
        string targetFolder = CreateDirectoryPath("dst");
        string targetPath = Path.Combine(targetFolder, "copy.scdb");
        try
        {
            DatabaseFactory factory = await CreateSourceAsync(sourcePath);
            var service = new DatabaseStorageConversionService(FakeConnectionService.Local(sourcePath));

            DatabaseConversionOutcome outcome = await service.ConvertAsync(
                targetPath, TargetPassword, TestContext.Current.CancellationToken);

            Assert.True(outcome.Success, outcome.Error);
            Assert.Null(outcome.Error);
            Assert.Equal(sourcePath, outcome.Source);
            Assert.True(outcome.ReconnectRequired);
            Assert.True(outcome.TablesCopied >= 1);
            Assert.True(outcome.RowsCopied >= 2);
            Assert.True(File.Exists(targetPath));

            // The copy is a real database: open it with its own password and read the rows back.
            await using var target = await Task.Run(() => factory.CreateWithOptions(
                targetPath, TargetPassword, DatabaseOptions.CreateSingleFileDefault()));
            Assert.Equal(2, target.ExecuteQuery("SELECT id FROM gadgets ORDER BY id", []).Count);

            // The source is never modified by a conversion.
            await using var source = await Task.Run(() => factory.CreateWithOptions(
                sourcePath, SourcePassword, DatabaseOptions.CreateDirectoryDefault()));
            Assert.Equal(2, source.ExecuteQuery("SELECT id FROM gadgets", []).Count);
        }
        finally
        {
            TryDelete(sourcePath);
            TryDelete(targetFolder);
        }
    }

    [Fact]
    public async Task RefusesAnExistingTarget()
    {
        string sourcePath = CreateDirectoryPath("src2");
        string targetPath = CreateDirectoryPath("existing");
        try
        {
            await CreateSourceAsync(sourcePath);
            var service = new DatabaseStorageConversionService(FakeConnectionService.Local(sourcePath));

            DatabaseConversionOutcome outcome = await service.ConvertAsync(
                targetPath, TargetPassword, TestContext.Current.CancellationToken);

            Assert.False(outcome.Success);
            Assert.Contains("already exists", outcome.Error, StringComparison.OrdinalIgnoreCase);
            Assert.False(outcome.ReconnectRequired);
        }
        finally
        {
            TryDelete(sourcePath);
            TryDelete(targetPath);
        }
    }

    [Fact]
    public async Task ServerAndReadOnlyConnectionsAreRefused()
    {
        string sourcePath = CreateDirectoryPath("src3");
        try
        {
            await CreateSourceAsync(sourcePath);

            var server = new DatabaseStorageConversionService(FakeConnectionService.Server());
            await Assert.ThrowsAsync<InvalidOperationException>(
                () => server.ConvertAsync(
                    Path.Combine(sourcePath, "x.scdb"),
                    "target-password",
                    TestContext.Current.CancellationToken));

            var readOnly = new DatabaseStorageConversionService(FakeConnectionService.Local(sourcePath, readOnly: true));
            await Assert.ThrowsAsync<InvalidOperationException>(
                () => readOnly.ConvertAsync(
                    Path.Combine(sourcePath, "x.scdb"),
                    "target-password",
                    TestContext.Current.CancellationToken));
        }
        finally
        {
            TryDelete(sourcePath);
        }
    }

    private static async Task<DatabaseFactory> CreateSourceAsync(string sourcePath)
    {
        ServiceCollection services = new();
        services.AddSharpCoreDB();
        ServiceProvider provider = services.BuildServiceProvider();
        var factory = provider.GetRequiredService<DatabaseFactory>();

        await using var database = await Task.Run(() => factory.CreateWithOptions(
            sourcePath, SourcePassword, DatabaseOptions.CreateDirectoryDefault()));
        await database.ExecuteSQLAsync(
            "CREATE TABLE gadgets (id INTEGER PRIMARY KEY, name TEXT CHECK (length(name) > 1));",
            TestContext.Current.CancellationToken);
        await database.ExecuteSQLAsync(
            "INSERT INTO gadgets (id, name) VALUES (1, 'alpha');",
            TestContext.Current.CancellationToken);
        await database.ExecuteSQLAsync(
            "INSERT INTO gadgets (id, name) VALUES (2, 'beta');",
            TestContext.Current.CancellationToken);
        return factory;
    }

    private static string CreateDirectoryPath(string suffix)
    {
        string path = Path.Combine(
            Path.GetTempPath(),
            "scdms-convert",
            suffix + "-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
            else if (File.Exists(path))
            {
                File.Delete(path);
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

    private sealed class FakeConnectionService(ViewerSessionState session) : IViewerConnectionService
    {
        public static FakeConnectionService Local(string databasePath, bool readOnly = false) =>
            new(new ViewerSessionState
            {
                Name = "conversion-test",
                ConnectionMode = ViewerConnectionMode.Local,
                LocalDatabasePath = databasePath,
                LocalStorageMode = DatabaseStorageMode.Directory,
                LocalReadOnly = readOnly,
                Password = SourcePassword
            });

        public static FakeConnectionService Server() =>
            new(new ViewerSessionState
            {
                Name = "conversion-server",
                ConnectionMode = ViewerConnectionMode.Server,
                ServerHost = "localhost",
                ServerDatabase = "master",
                ServerUsername = "admin",
                Password = SourcePassword
            });

        public Guid? ActiveConnectionId => null;

        public ViewerSessionState? GetCurrentSession() => session;

        public Task<ViewerSessionState> ConnectAsync(ConnectionRequest request, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<RegisteredConnection> ConnectRegisteredAsync(
            ConnectionRequest request,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public IReadOnlyList<RegisteredConnection> GetConnections() => [];

        public Task<bool> ActivateConnectionAsync(Guid id, CancellationToken cancellationToken = default) =>
            Task.FromResult(false);

        public Task<bool> RemoveConnectionAsync(Guid id, CancellationToken cancellationToken = default) =>
            Task.FromResult(false);

        public Task<bool> SetSafeModeAsync(Guid id, bool enabled, CancellationToken cancellationToken = default) =>
            Task.FromResult(false);

        public Task DisconnectAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

        public string BuildLocalConnectionString(ViewerSessionState session) => string.Empty;

        public string BuildServerConnectionString(ViewerSessionState session) => string.Empty;
    }
}
