using Microsoft.Extensions.DependencyInjection;
using SharpCoreDB;
using SharpCoreDB.Interfaces;
using SharpCoreDB.Storage;
using Scdms.Models;

namespace Scdms.Services;

/// <summary>
/// Implements <see cref="IDatabaseAccountService"/> against the embedded engine. Every call opens its own
/// handle with the session's credentials. A master-password rotation on a <b>directory</b> database is the
/// exception: the engine rewrites it into a sibling directory and swaps it in, which only works when the
/// process has not opened that database yet — a known engine limitation (SharpCoreDB
/// <c>CreateWithOptions</c> keeps the directory locked after dispose). The session is therefore closed and
/// reopened around the rotation, and the UI reports the engine error verbatim when the swap is refused.
/// <b>Single-file</b> databases re-wrap their data key and do not need the swap.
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

        // The studio session holds the database open; the directory rewrite needs that handle gone.
        await _connectionService.DisconnectAsync(cancellationToken).ConfigureAwait(false);

        EncryptionRotationResult result;
        try
        {
            result = await Task.Run(
                () => _databaseFactory.ChangePassword(
                    session.LocalDatabasePath,
                    currentPassword,
                    newPassword,
                    config: null,
                    options),
                cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            await ReconnectAsync(session, currentPassword, cancellationToken).ConfigureAwait(false);
            throw;
        }

        await ReconnectAsync(session, result.Success ? newPassword : currentPassword, cancellationToken)
            .ConfigureAwait(false);

        return new MasterPasswordChangeOutcome
        {
            Success = result.Success,
            Error = result.ErrorMessage,
            ReconnectRequired = result.Success,
            UnitsRewritten = result.BlocksReEncrypted
        };
    }

    /// <summary>
    /// Reopens the studio session after a rotation, with the password that is valid now.
    /// </summary>
    /// <param name="session">Session state captured before the rotation.</param>
    /// <param name="password">Password to reconnect with.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>A task that completes when the reconnect was attempted.</returns>
    private async Task ReconnectAsync(ViewerSessionState session, string password, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(password))
        {
            return;
        }

        try
        {
            await _connectionService.ConnectAsync(
                new ConnectionRequest
                {
                    Name = session.Name,
                    ConnectionMode = session.ConnectionMode,
                    LocalDatabasePath = session.LocalDatabasePath,
                    LocalStorageMode = session.LocalStorageMode,
                    LocalReadOnly = session.LocalReadOnly,
                    Password = password
                },
                cancellationToken).ConfigureAwait(false);
        }
        catch (Exception) when (cancellationToken.IsCancellationRequested is false)
        {
            // The rotation outcome is already decided; a failed reconnect only means the user connects again.
        }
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
