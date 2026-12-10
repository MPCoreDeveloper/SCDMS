namespace Scdms.Models;

/// <summary>
/// Database user accounts and the master-password capability of the active local connection.
/// Credential-free: it carries user names only, never a password, salt or hash.
/// </summary>
public sealed record class DatabaseAccountsInfo
{
    public required string Database { get; init; }

    public required string StorageMode { get; init; }

    /// <summary>User names, ordered case-insensitively. Never the stored hashes.</summary>
    public IReadOnlyList<string> Users { get; init; } = [];

    /// <summary>Whether the active connection may rotate the database master password.</summary>
    public bool CanChangeMasterPassword { get; init; }

    /// <summary>Why the capability is unavailable, in the same words the studio shows.</summary>
    public string? UnavailableReason { get; init; }
}

/// <summary>
/// Result of a master-password rotation, including what the caller has to do next.
/// </summary>
public sealed record class MasterPasswordChangeOutcome
{
    public bool Success { get; init; }

    public string? Error { get; init; }

    /// <summary>
    /// <see langword="true"/> after a successful rotation: SCDMS drops the session, because the password it
    /// holds is the old one. Reconnecting is the only way to prove the new password works.
    /// </summary>
    public bool ReconnectRequired { get; init; }

    /// <summary>
    /// What the engine rewrote: tables for a directory database (its records are keyed by a password-derived
    /// key, so it is rewritten through a logical copy and swapped in) and 0 for a single-file database,
    /// whose data key is only re-wrapped under a fresh salt.
    /// </summary>
    public int UnitsRewritten { get; init; }
}

/// <summary>Request for changing one database user's password.</summary>
public sealed record class DatabaseUserPasswordChangeRequest
{
    public required string CurrentPassword { get; init; }

    public required string NewPassword { get; init; }
}

/// <summary>Request for rotating the database master password.</summary>
public sealed record class MasterPasswordChangeRequest
{
    public required string CurrentPassword { get; init; }

    public required string NewPassword { get; init; }
}
