namespace Scdms.Models;

/// <summary>
/// Describes how a credential entered the SCDMS credential vault (ADR-0006).
/// </summary>
public enum CredentialSource
{
    /// <summary>SCDMS generated the password when it created the database.</summary>
    Generated = 0,

    /// <summary>The user typed the password and asked SCDMS to remember it.</summary>
    User = 1,

    /// <summary>Imported from the legacy well-known default password; rotating it is recommended.</summary>
    MigratedLegacyDefault = 2,

    /// <summary>Written after a successful master-password rotation.</summary>
    Rotated = 3
}

/// <summary>
/// Credential-free view of one vault entry, safe to hand to the UI.
/// </summary>
public sealed record class StoredCredential
{
    /// <summary>Credential-free connection identity (see <c>ConnectionTargetKey</c>).</summary>
    public required string TargetKey { get; init; }

    /// <summary>Display name the credential was stored under.</summary>
    public required string Name { get; init; }

    /// <summary>How the credential entered the vault.</summary>
    public CredentialSource Source { get; init; }

    /// <summary>True once the user confirmed the generated password was noted.</summary>
    public bool Revealed { get; init; }

    /// <summary>Creation timestamp.</summary>
    public DateTimeOffset CreatedAtUtc { get; init; }

    /// <summary>Last rotation timestamp, when the password was rotated through SCDMS.</summary>
    public DateTimeOffset? RotatedAtUtc { get; init; }
}

/// <summary>
/// Serialized vault entry. <see cref="ProtectedSecret"/> is the Data Protection ciphertext, never the
/// password itself.
/// </summary>
public sealed record class VaultCredential
{
    /// <summary>Credential-free connection identity.</summary>
    public required string TargetKey { get; init; }

    /// <summary>Display name at the time of storing.</summary>
    public required string Name { get; init; }

    /// <summary>Data Protection ciphertext of the password.</summary>
    public required string ProtectedSecret { get; init; }

    /// <summary>How the credential entered the vault.</summary>
    public CredentialSource Source { get; init; }

    /// <summary>Creation timestamp.</summary>
    public DateTimeOffset CreatedAtUtc { get; init; } = DateTimeOffset.UtcNow;

    /// <summary>Last rotation timestamp.</summary>
    public DateTimeOffset? RotatedAtUtc { get; init; }

    /// <summary>When the user confirmed a generated password was noted; null means still pending.</summary>
    public DateTimeOffset? RevealedAtUtc { get; init; }
}

/// <summary>
/// Root document of <c>vault.json</c> under the SCDMS data root.
/// </summary>
public sealed record class CredentialVaultDocument
{
    /// <summary>Schema version of the document.</summary>
    public const int CurrentVersion = 1;

    /// <summary>Document version.</summary>
    public int Version { get; init; } = CurrentVersion;

    /// <summary>Stored credentials.</summary>
    public IReadOnlyList<VaultCredential> Entries { get; init; } = [];
}

/// <summary>
/// Credential the bootstrap resolved for one SCDMS-managed database.
/// </summary>
public sealed record class DatabaseCredential
{
    /// <summary>Credential-free connection identity.</summary>
    public required string TargetKey { get; init; }

    /// <summary>The password, or null when the vault has no entry and the database already existed.</summary>
    public string? Password { get; init; }

    /// <summary>True when the stored password is the legacy well-known default.</summary>
    public bool UsesLegacyDefaultPassword { get; init; }

    /// <summary>True when a password is available.</summary>
    public bool IsKnown => !string.IsNullOrEmpty(Password);

    /// <summary>Reports a database whose password the vault does not know; never guess one.</summary>
    /// <param name="targetKey">Credential-free connection identity.</param>
    /// <returns>An unknown credential.</returns>
    public static DatabaseCredential Unknown(string targetKey) => new() { TargetKey = targetKey };
}

/// <summary>
/// Generated credential the UI still has to show to the user exactly once.
/// </summary>
public sealed record class PendingCredentialReveal(string TargetKey, string Name, string Password);
