namespace Scdms.Models;

/// <summary>
/// Request for converting the active local database to the other storage layout (directory ⇄ single file).
/// </summary>
public sealed record class DatabaseConversionRequest
{
    /// <summary>Path for the new database; must not exist yet. A <c>.scdb</c> suffix means single-file.</summary>
    public required string TargetPath { get; init; }

    /// <summary>Master password for the new database (never the current one — the engine takes both).</summary>
    public required string TargetPassword { get; init; }
}

/// <summary>
/// Result of a storage-layout conversion. The source is never modified, so the active connection keeps
/// working; the caller only has to connect to <see cref="Target"/> to use the copy.
/// </summary>
public sealed record class DatabaseConversionOutcome
{
    public bool Success { get; init; }

    public string? Error { get; init; }

    public required string Source { get; init; }

    public required string Target { get; init; }

    /// <summary>Tables the engine replayed into the target (its own count, not a guess).</summary>
    public int TablesCopied { get; init; }

    /// <summary>Rows copied through SQL.</summary>
    public long RowsCopied { get; init; }

    /// <summary>
    /// Always <see langword="true"/>: SCDMS keeps the session on the source, so using the copy means
    /// connecting to <see cref="Target"/> with the password that was just set.
    /// </summary>
    public bool ReconnectRequired => Success;
}
