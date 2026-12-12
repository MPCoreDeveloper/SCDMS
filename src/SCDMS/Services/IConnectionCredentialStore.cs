using Scdms.Models;

namespace Scdms.Services;

/// <summary>
/// Owns the passwords of the databases SCDMS manages (ADR-0006). Secrets never leave this store in
/// plaintext except through <see cref="GetPendingRevealsAsync"/>, which exists for the one-time
/// "here is the password we generated" banner.
/// </summary>
public interface IConnectionCredentialStore
{
    /// <summary>Gets the stored password for a connection identity.</summary>
    /// <param name="targetKey">Credential-free connection identity.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The password, or null when there is no (readable) entry.</returns>
    ValueTask<string?> GetPasswordAsync(string targetKey, CancellationToken cancellationToken = default);

    /// <summary>Lists credential-free metadata for every stored entry.</summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Stored credentials, ordered by display name.</returns>
    ValueTask<IReadOnlyList<StoredCredential>> ListAsync(CancellationToken cancellationToken = default);

    /// <summary>Stores or replaces the password of a connection identity.</summary>
    /// <param name="targetKey">Credential-free connection identity.</param>
    /// <param name="name">Display name.</param>
    /// <param name="password">Password to protect and store.</param>
    /// <param name="source">How the credential entered the vault.</param>
    /// <param name="revealed">False when the UI still has to show the password once.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>A task that completes when the vault file is written.</returns>
    ValueTask StoreAsync(
        string targetKey,
        string name,
        string password,
        CredentialSource source,
        bool revealed,
        CancellationToken cancellationToken = default);

    /// <summary>Removes the stored password. The database itself is never touched.</summary>
    /// <param name="targetKey">Credential-free connection identity.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>A task that completes when the vault file is written.</returns>
    ValueTask ForgetAsync(string targetKey, CancellationToken cancellationToken = default);

    /// <summary>Gets the generated passwords the user has not confirmed yet.</summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Pending reveal entries with their plaintext password.</returns>
    ValueTask<IReadOnlyList<PendingCredentialReveal>> GetPendingRevealsAsync(CancellationToken cancellationToken = default);

    /// <summary>Marks a generated password as seen by the user.</summary>
    /// <param name="targetKey">Credential-free connection identity.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>A task that completes when the vault file is written.</returns>
    ValueTask MarkRevealedAsync(string targetKey, CancellationToken cancellationToken = default);
}
