using Microsoft.Extensions.DependencyInjection;
using SharpCoreDB;
using Scdms.Models;
using Scdms.Services;

namespace Scdms.Tests;

/// <summary>
/// Exercises the account surface against the real engine: SharpCoreDB 2.3.9 manages database users on both
/// storage layouts (GetUsers/DeleteUser/ChangeUserPassword) and rotates the master password through
/// <c>DatabaseFactory.ChangePassword</c>. The service must refuse a server connection (the gRPC contract has
/// no user-management RPC) and refuse a read-only connection, and it must never return a credential.
/// </summary>
public sealed class DatabaseAccountServiceTests
{
    private const string MasterPassword = "accounts-test-password";

    private const string Alice = "alice";

    private const string Bob = "bob";

    [Fact]
    public async Task Accounts_ListChangesOnePasswordAndDeleteAUser()
    {
        string databasePath = CreateDatabasePath();
        try
        {
            DatabaseFactory factory = await CreateDatabaseAsync(databasePath);
            var service = new DatabaseAccountService(FakeConnectionService.Local(databasePath), factory);

            DatabaseAccountsInfo accounts = await service.GetAccountsAsync(TestContext.Current.CancellationToken);
            Assert.Equal([Alice, Bob], accounts.Users);
            Assert.True(accounts.CanChangeMasterPassword);
            Assert.Null(accounts.UnavailableReason);

            Assert.True(await service.ChangeUserPasswordAsync(
                Alice, "alice-pass", "alice-next", TestContext.Current.CancellationToken));
            Assert.False(await service.ChangeUserPasswordAsync(
                Alice, "not-alice-pass", "ignored", TestContext.Current.CancellationToken));

            Assert.True(await service.DeleteUserAsync(Bob, TestContext.Current.CancellationToken));
            Assert.False(await service.DeleteUserAsync(Bob, TestContext.Current.CancellationToken));
            Assert.Equal(
                [Alice],
                (await service.GetAccountsAsync(TestContext.Current.CancellationToken)).Users);

            // The engine verifies the rotated password, so a login proves the change reached the store.
            await using var database = await Task.Run(() => factory.CreateWithOptions(
                databasePath, MasterPassword, DatabaseOptions.CreateDirectoryDefault()));
            Assert.True(database.Login(Alice, "alice-next"));
            Assert.False(database.Login(Alice, "alice-pass"));
        }
        finally
        {
            TryDeleteDirectory(databasePath);
        }
    }

    [Fact]
    public async Task MasterPassword_RotatesRefusesTheOldOneAndKeepsTheUsers()
    {
        string databasePath = CreateDatabasePath();
        try
        {
            DatabaseFactory factory = await CreateDatabaseAsync(databasePath);
            var connection = FakeConnectionService.Local(databasePath);
            var service = new DatabaseAccountService(connection, factory);

            MasterPasswordChangeOutcome refused = await service.ChangeMasterPasswordAsync(
                "not-the-master-password", "stronger-password", TestContext.Current.CancellationToken);
            Assert.False(refused.Success);
            Assert.False(refused.ReconnectRequired);
            Assert.False(string.IsNullOrWhiteSpace(refused.Error));
            Assert.Equal(0, connection.DisconnectCount);
            Assert.Empty(connection.ConnectRequests);

            MasterPasswordChangeOutcome rotated = await service.ChangeMasterPasswordAsync(
                MasterPassword, "stronger-password", TestContext.Current.CancellationToken);
            Assert.True(rotated.Success);
            Assert.True(rotated.ReconnectRequired);
            Assert.Null(rotated.Error);
            Assert.Equal(1, connection.DisconnectCount);
            Assert.Equal("stronger-password", Assert.Single(connection.ConnectRequests).Password);

            await using (var database = await Task.Run(() => factory.CreateWithOptions(
                databasePath, "stronger-password", DatabaseOptions.CreateDirectoryDefault())))
            {
                Assert.Equal([Alice, Bob], database.GetUsers());
            }

            await Assert.ThrowsAnyAsync<Exception>(async () =>
            {
                await using var stale = await Task.Run(() => factory.CreateWithOptions(
                    databasePath, MasterPassword, DatabaseOptions.CreateDirectoryDefault()));
            });
        }
        finally
        {
            TryDeleteDirectory(databasePath);
        }
    }

    [Fact]
    public async Task ServerConnection_IsRefusedBecauseTheGrpcContractHasNoUserRpc()
    {
        ServiceCollection services = new();
        services.AddSharpCoreDB();
        await using ServiceProvider provider = services.BuildServiceProvider();
        var service = new DatabaseAccountService(
            FakeConnectionService.Server(),
            provider.GetRequiredService<DatabaseFactory>());

        InvalidOperationException listError = await Assert.ThrowsAsync<InvalidOperationException>(
            () => service.GetAccountsAsync(TestContext.Current.CancellationToken));
        Assert.Contains("gRPC", listError.Message, StringComparison.OrdinalIgnoreCase);

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => service.ChangeMasterPasswordAsync("a", "b", TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task ReadOnlyConnection_ReportsTheReasonAndRefusesEveryChange()
    {
        string databasePath = CreateDatabasePath();
        try
        {
            DatabaseFactory factory = await CreateDatabaseAsync(databasePath);
            var service = new DatabaseAccountService(FakeConnectionService.Local(databasePath, readOnly: true), factory);

            DatabaseAccountsInfo accounts = await service.GetAccountsAsync(TestContext.Current.CancellationToken);
            Assert.False(accounts.CanChangeMasterPassword);
            Assert.False(string.IsNullOrWhiteSpace(accounts.UnavailableReason));

            await Assert.ThrowsAsync<InvalidOperationException>(
                () => service.DeleteUserAsync(Bob, TestContext.Current.CancellationToken));
            await Assert.ThrowsAsync<InvalidOperationException>(
                () => service.ChangeUserPasswordAsync(Bob, "bob-pass", "next", TestContext.Current.CancellationToken));
            await Assert.ThrowsAsync<InvalidOperationException>(
                () => service.ChangeMasterPasswordAsync(MasterPassword, "next", TestContext.Current.CancellationToken));
        }
        finally
        {
            TryDeleteDirectory(databasePath);
        }
    }

    private static async Task<DatabaseFactory> CreateDatabaseAsync(string databasePath)
    {
        ServiceCollection services = new();
        services.AddSharpCoreDB();
        ServiceProvider provider = services.BuildServiceProvider();
        var factory = provider.GetRequiredService<DatabaseFactory>();

        await using var database = await Task.Run(() => factory.CreateWithOptions(
            databasePath, MasterPassword, DatabaseOptions.CreateDirectoryDefault()));
        database.CreateUser(Alice, "alice-pass");
        database.CreateUser(Bob, "bob-pass");
        return factory;
    }

    private static string CreateDatabasePath()
    {
        string path = Path.Combine(Path.GetTempPath(), "scdms-accounts", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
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

    private sealed class FakeConnectionService(ViewerSessionState? session) : IViewerConnectionService
    {
        public static FakeConnectionService Local(string databasePath, bool readOnly = false) =>
            new(new ViewerSessionState
            {
                Name = "accounts-test",
                ConnectionMode = ViewerConnectionMode.Local,
                LocalDatabasePath = databasePath,
                LocalStorageMode = DatabaseStorageMode.Directory,
                LocalReadOnly = readOnly,
                Password = MasterPassword
            });

        public static FakeConnectionService Server() =>
            new(new ViewerSessionState
            {
                Name = "accounts-server",
                ConnectionMode = ViewerConnectionMode.Server,
                ServerHost = "localhost",
                ServerDatabase = "master",
                ServerUsername = "admin",
                Password = MasterPassword
            });

        public int DisconnectCount { get; private set; }

        public List<ConnectionRequest> ConnectRequests { get; } = [];

        public Guid? ActiveConnectionId => null;

        public ViewerSessionState? GetCurrentSession() => session;

        public Task<ViewerSessionState> ConnectAsync(ConnectionRequest request, CancellationToken cancellationToken = default)
        {
            ConnectRequests.Add(request);
            return Task.FromResult((session ?? throw new InvalidOperationException("No session.")) with
            {
                Password = request.Password ?? string.Empty
            });
        }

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

        public Task DisconnectAsync(CancellationToken cancellationToken = default)
        {
            DisconnectCount++;
            return Task.CompletedTask;
        }

        public string BuildLocalConnectionString(ViewerSessionState session) => string.Empty;

        public string BuildServerConnectionString(ViewerSessionState session) => string.Empty;
    }
}
