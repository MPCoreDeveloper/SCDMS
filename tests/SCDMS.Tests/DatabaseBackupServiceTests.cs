using Microsoft.Extensions.DependencyInjection;
using SharpCoreDB;
using Scdms.Models;
using Scdms.Services;

namespace Scdms.Tests;

/// <summary>
/// Exercises the backup route against the real engine: SharpCoreDB 2.3.11 added
/// <c>DatabaseFactory.CreateBackup</c> (issue #660), so a backup must be a database that opens with the
/// password SCDMS set, and the source must stay untouched.
/// </summary>
public sealed class DatabaseBackupServiceTests
{
    private const string SourcePassword = "backup-source-password";

    [Fact]
    public async Task LocalBackup_ProducesAnOpenableDatabase()
    {
        string sourcePath = CreateDirectoryPath("bkp-src");
        string targetFolder = CreateDirectoryPath("bkp-dst");
        string targetPath = Path.Combine(targetFolder, "copy.scdb");
        try
        {
            DatabaseFactory factory = await CreateSourceAsync(sourcePath, DatabaseStorageMode.Directory);
            var service = new DatabaseBackupService(
                FakeConnectionService.Local(sourcePath, DatabaseStorageMode.Directory),
                factory);

            DatabaseBackupOutcome outcome = await service.CreateAsync(
                new DatabaseBackupRequest { TargetPath = targetPath },
                TestContext.Current.CancellationToken);

            Assert.True(outcome.Success, outcome.Error);
            Assert.True(outcome.TablesCopied >= 1);
            Assert.True(outcome.RowsCopied >= 2);
            Assert.NotNull(outcome.Backup);
            Assert.Equal(DatabaseBackupMode.LogicalCopy.ToString(), outcome.Backup.Kind);
            Assert.Equal("local", outcome.Backup.Source);
            Assert.True(File.Exists(targetPath));

            // The backup opens with the connection's own password and carries the rows.
            await using var backup = await Task.Run(() => factory.CreateWithOptions(
                targetPath, SourcePassword, DatabaseOptions.CreateSingleFileDefault()));
            Assert.Equal(2, backup.ExecuteQuery("SELECT id FROM gadgets ORDER BY id", []).Count);
        }
        finally
        {
            TryDelete(sourcePath);
            TryDelete(targetFolder);
        }
    }

    [Fact]
    public async Task LocalBackup_UsesTheTargetPasswordWhenOneIsGiven()
    {
        string sourcePath = CreateDirectoryPath("bkp-src2");
        string targetFolder = CreateDirectoryPath("bkp-dst2");
        string targetPath = Path.Combine(targetFolder, "copy2.scdb");
        const string targetPassword = "backup-target-password";
        try
        {
            DatabaseFactory factory = await CreateSourceAsync(sourcePath, DatabaseStorageMode.Directory);
            var service = new DatabaseBackupService(
                FakeConnectionService.Local(sourcePath, DatabaseStorageMode.Directory),
                factory);

            DatabaseBackupOutcome outcome = await service.CreateAsync(
                new DatabaseBackupRequest { TargetPath = targetPath, TargetPassword = targetPassword },
                TestContext.Current.CancellationToken);

            Assert.True(outcome.Success, outcome.Error);
            await using var backup = await Task.Run(() => factory.CreateWithOptions(
                targetPath, targetPassword, DatabaseOptions.CreateSingleFileDefault()));
            Assert.Equal(2, backup.ExecuteQuery("SELECT id FROM gadgets", []).Count);
        }
        finally
        {
            TryDelete(sourcePath);
            TryDelete(targetFolder);
        }
    }

    [Fact]
    public async Task LocalBackup_RefusesAnExistingTarget()
    {
        string sourcePath = CreateDirectoryPath("bkp-src3");
        string targetPath = CreateDirectoryPath("bkp-existing");
        try
        {
            DatabaseFactory factory = await CreateSourceAsync(sourcePath, DatabaseStorageMode.Directory);
            var service = new DatabaseBackupService(
                FakeConnectionService.Local(sourcePath, DatabaseStorageMode.Directory),
                factory);

            DatabaseBackupOutcome outcome = await service.CreateAsync(
                new DatabaseBackupRequest { TargetPath = targetPath },
                TestContext.Current.CancellationToken);

            Assert.False(outcome.Success);
            Assert.Contains("already exists", outcome.Error, StringComparison.OrdinalIgnoreCase);
            Assert.Null(outcome.Backup);
        }
        finally
        {
            TryDelete(sourcePath);
            TryDelete(targetPath);
        }
    }

    [Fact]
    public async Task LocalBackup_IsRefusedForAReadOnlySession()
    {
        string sourcePath = CreateDirectoryPath("bkp-src4");
        try
        {
            DatabaseFactory factory = await CreateSourceAsync(sourcePath, DatabaseStorageMode.Directory);
            var service = new DatabaseBackupService(
                FakeConnectionService.Local(sourcePath, DatabaseStorageMode.Directory, readOnly: true),
                factory);

            await Assert.ThrowsAsync<InvalidOperationException>(
                () => service.CreateAsync(
                    new DatabaseBackupRequest { TargetPath = Path.Combine(sourcePath, "x.scdb") },
                    TestContext.Current.CancellationToken));
        }
        finally
        {
            TryDelete(sourcePath);
        }
    }

    [Fact]
    public async Task LocalList_ReportsTheFolderAndDoesNotOfferRestore()
    {
        string sourcePath = CreateDirectoryPath("bkp-src5");
        try
        {
            DatabaseFactory factory = await CreateSourceAsync(sourcePath, DatabaseStorageMode.Directory);
            var service = new DatabaseBackupService(
                FakeConnectionService.Local(sourcePath, DatabaseStorageMode.Directory),
                factory);

            DatabaseBackupList list = await service.ListAsync(TestContext.Current.CancellationToken);

            Assert.Equal("local", list.Source);
            Assert.Equal(Path.GetFileName(sourcePath), list.Database);
            Assert.False(string.IsNullOrWhiteSpace(list.Directory));
            Assert.True(list.CanCreate);
            // A local backup is a database: restoring in place would be a different (and destructive)
            // operation, so SCDMS points at the backup instead.
            Assert.False(list.CanRestore);
            Assert.Null(list.UnavailableReason);
        }
        finally
        {
            TryDelete(sourcePath);
        }
    }

    [Fact]
    public async Task Restore_IsRefusedForALocalConnection()
    {
        string sourcePath = CreateDirectoryPath("bkp-src6");
        try
        {
            DatabaseFactory factory = await CreateSourceAsync(sourcePath, DatabaseStorageMode.Directory);
            var service = new DatabaseBackupService(
                FakeConnectionService.Local(sourcePath, DatabaseStorageMode.Directory),
                factory);

            await Assert.ThrowsAsync<InvalidOperationException>(
                () => service.RestoreAsync(
                    new DatabaseRestoreRequest { BackupId = "any", ConfirmDestructive = true },
                    TestContext.Current.CancellationToken));
        }
        finally
        {
            TryDelete(sourcePath);
        }
    }

    [Fact]
    public async Task Restore_RequiresConfirmationOnAServerConnection()
    {
        string sourcePath = CreateDirectoryPath("bkp-src7");
        try
        {
            DatabaseFactory factory = await CreateSourceAsync(sourcePath, DatabaseStorageMode.Directory);
            var service = new DatabaseBackupService(FakeConnectionService.Server(), factory);

            await Assert.ThrowsAsync<InvalidOperationException>(
                () => service.RestoreAsync(
                    new DatabaseRestoreRequest { BackupId = "any", ConfirmDestructive = false },
                    TestContext.Current.CancellationToken));
        }
        finally
        {
            TryDelete(sourcePath);
        }
    }

    private static async Task<DatabaseFactory> CreateSourceAsync(string path, DatabaseStorageMode mode)
    {
        ServiceCollection services = new();
        services.AddSharpCoreDB();
        ServiceProvider provider = services.BuildServiceProvider();
        var factory = provider.GetRequiredService<DatabaseFactory>();
        DatabaseOptions options = mode == DatabaseStorageMode.SingleFile
            ? DatabaseOptions.CreateSingleFileDefault()
            : DatabaseOptions.CreateDirectoryDefault();

        await using var database = await Task.Run(() => factory.CreateWithOptions(path, SourcePassword, options));
        await database.ExecuteSQLAsync(
            "CREATE TABLE gadgets (id INTEGER PRIMARY KEY, name TEXT);",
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
            "scdms-backup",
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
        public static FakeConnectionService Local(
            string databasePath,
            DatabaseStorageMode storageMode,
            bool readOnly = false) =>
            new(new ViewerSessionState
            {
                Name = "backup-test",
                ConnectionMode = ViewerConnectionMode.Local,
                LocalDatabasePath = databasePath,
                LocalStorageMode = storageMode,
                LocalReadOnly = readOnly,
                Password = SourcePassword
            });

        public static FakeConnectionService Server() =>
            new(new ViewerSessionState
            {
                Name = "backup-server",
                ConnectionMode = ViewerConnectionMode.Server,
                ServerHost = "localhost",
                ServerPort = 59999,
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

        public string BuildServerConnectionString(ViewerSessionState session) =>
            $"Server={session.ServerHost};Port={session.ServerPort};Database={session.ServerDatabase};"
            + $"SSL=false;Username={session.ServerUsername};Password={session.Password}";
    }
}
