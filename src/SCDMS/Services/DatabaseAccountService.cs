using SharpCoreDB;
using SharpCoreDB.Interfaces;
using SharpCoreDB.Storage;
using Scdms.Models;

namespace Scdms.Services;

/// <summary>
/// Implements <see cref="IDatabaseAccountService"/> against the embedded engine. Every call opens its own
/// handle with the session's credentials, so a master-password rotation never fights an open database: the
/// engine rewrites a directory database into a sibling directory and swaps it in, and a single-file database
/// only re-wraps its data key.
/// </summary>
public sealed class DatabaseAccountService(
    IViewerConnectionService connectionService,
    DatabaseFactory databaseFactory) : IDatabaseAccountService
{
    private const string LocalOnlyReason =
        "User accounts and the master password can only be managed on a local connection; the SharpCoreDB gRPC "
        + "contract exposes no user-management RPC.";

    private const string ReadOnlyReason =
        "This local connection is read-only, so user accounts and the master password cannot be changed.";

    private readonly IViewerConnectionService _connectionService = connectionService;
    private readonly DatabaseFactory _databaseFactory = databaseFactory;

    /// <inheritdoc />
    public async Task<DatabaseAccountsInfo> GetAccountsAsync(CancellationToken cancellationToken = default)
    {
        ViewerSessionState session = RequireLocalSession();

        await using IDatabase database = await OpenAsync(session, readOnly: true, cancellationToken).ConfigureAwait(false);
        return new DatabaseAccountsInfo
        {
            Database = session.DisplayTarget,
            StorageMode = session.LocalStorageMode.ToString(),
            Users = [.. database.GetUsers().OrderBy(static name => name, StringComparer.OrdinalIgnoreCase)],
            CanChangeMasterPassword = !session.LocalReadOnly,
            UnavailableReason = session.LocalReadOnly ? ReadOnlyReason : null
        };
    }

    /// <inheritdoc />
    public async Task<bool> DeleteUserAsync(string userName, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userName);
        ViewerSessionState session = RequireWritableLocalSession();

        await using IDatabase database = await OpenAsync(session, readOnly: false, cancellationToken).ConfigureAwait(false);
        return database.DeleteUser(userName);
    }

    /// <inheritdoc />
    public async Task<bool> ChangeUserPasswordAsync(
        string userName,
        string currentPassword,
        string newPassword,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userName);
        ArgumentException.ThrowIfNullOrWhiteSpace(currentPassword);
        ArgumentException.ThrowIfNullOrWhiteSpace(newPassword);
        ViewerSessionState session = RequireWritableLocalSession();

        await using IDatabase database = await OpenAsync(session, readOnly: false, cancellationToken).ConfigureAwait(false);
        return database.ChangeUserPassword(userName, currentPassword, newPassword);
    }

    /// <inheritdoc />
    public async Task<MasterPasswordChangeOutcome> ChangeMasterPasswordAsync(
        string currentPassword,
        string newPassword,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(currentPassword);
        ArgumentException.ThrowIfNullOrWhiteSpace(newPassword);
        ViewerSessionState session = RequireWritableLocalSession();
        ArgumentException.ThrowIfNullOrWhiteSpace(session.LocalDatabasePath);

        var options = session.LocalStorageMode switch
        {
            DatabaseStorageMode.SingleFile => DatabaseOptions.CreateSingleFileDefault(),
            _ => DatabaseOptions.CreateDirectoryDefault()
        };

        // No handle is held here on purpose: the engine rewrites and swaps a directory database.
        EncryptionRotationResult result = await Task.Run(
            () => _databaseFactory.ChangePassword(
                session.LocalDatabasePath,
                currentPassword,
                newPassword,
                config: null,
                options),
            cancellationToken).ConfigureAwait(false);

        return new MasterPasswordChangeOutcome
        {
            Success = result.Success,
            Error = result.ErrorMessage,
            ReconnectRequired = result.Success,
            UnitsRewritten = result.BlocksReEncrypted
        };
    }

    private ViewerSessionState RequireLocalSession() =>
        _connectionService.GetCurrentSession() is { ConnectionMode: ViewerConnectionMode.Local } session
            ? session
            : throw new InvalidOperationException(LocalOnlyReason);

    private ViewerSessionState RequireWritableLocalSession()
    {
        ViewerSessionState session = RequireLocalSession();
        return session.LocalReadOnly ? throw new InvalidOperationException(ReadOnlyReason) : session;
    }

    private ValueTask<IDatabase> OpenAsync(
        ViewerSessionState session,
        bool readOnly,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentException.ThrowIfNullOrWhiteSpace(session.LocalDatabasePath);

        var options = session.LocalStorageMode switch
        {
            DatabaseStorageMode.SingleFile => DatabaseOptions.CreateSingleFileDefault(),
            _ => DatabaseOptions.CreateDirectoryDefault()
        };

        options.IsReadOnly = readOnly;
        return new ValueTask<IDatabase>(Task.Run(
            () => _databaseFactory.CreateWithOptions(session.LocalDatabasePath, session.Password, options),
            cancellationToken));
    }
}
