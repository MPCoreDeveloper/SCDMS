using Scdms.Models;

namespace Scdms.Services;

/// <summary>
/// Database user accounts and the master password of the active <b>local</b> connection. These are engine
/// operations rather than SQL: SharpCoreDB 2.3.9 put user management (<c>GetUsers</c>/<c>UserExists</c>/
/// <c>DeleteUser</c>/<c>ChangeUserPassword</c>) on both storage layouts and added
/// <c>DatabaseFactory.ChangePassword</c>. The gRPC contract exposes neither, so a server connection reports
/// the capability as unavailable instead of pretending.
/// </summary>
public interface IDatabaseAccountService
{
    /// <summary>
    /// Lists the database users of the active local connection.
    /// </summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The accounts and the master-password capability of this connection.</returns>
    /// <exception cref="InvalidOperationException">The active session is not a local connection.</exception>
    Task<DatabaseAccountsInfo> GetAccountsAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Deletes one database user.
    /// </summary>
    /// <param name="userName">User to remove.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns><see langword="true"/> when the user existed and was removed.</returns>
    Task<bool> DeleteUserAsync(string userName, CancellationToken cancellationToken = default);

    /// <summary>
    /// Changes a user's password, given the current one. The engine verifies the current password and
    /// rotates the user's salt, so a captured salt+hash pair cannot be reused.
    /// </summary>
    /// <param name="userName">User whose password changes.</param>
    /// <param name="currentPassword">The password the user has now.</param>
    /// <param name="newPassword">The password to store.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns><see langword="true"/> when the user exists and the current password matched.</returns>
    Task<bool> ChangeUserPasswordAsync(
        string userName,
        string currentPassword,
        string newPassword,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Rotates the database's master password through <c>DatabaseFactory.ChangePassword</c>. A wrong current
    /// password leaves the database untouched.
    /// </summary>
    /// <param name="currentPassword">The database's current master password.</param>
    /// <param name="newPassword">The new master password.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The rotation result.</returns>
    Task<MasterPasswordChangeOutcome> ChangeMasterPasswordAsync(
        string currentPassword,
        string newPassword,
        CancellationToken cancellationToken = default);
}
