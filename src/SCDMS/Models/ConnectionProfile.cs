namespace Scdms.Models;

/// <summary>
/// Represents a saved non-sensitive connection profile for fast reconnect workflows.
/// </summary>
public sealed record class ConnectionProfile
{
    public required string Name { get; init; }

    public required ViewerConnectionMode ConnectionMode { get; init; }

    public string? LocalDatabasePath { get; init; }

    public DatabaseStorageMode LocalStorageMode { get; init; } = DatabaseStorageMode.Directory;

    public bool LocalReadOnly { get; init; }

    public bool SafeModeEnabled { get; init; } = true;

    public string? ServerHost { get; init; }

    public int ServerPort { get; init; } = 5001;

    public bool ServerUseSsl { get; init; } = true;

    public bool ServerPreferHttp3 { get; init; } = false;

    public string? ServerDatabase { get; init; }

    public string? ServerUsername { get; init; }

    public DateTimeOffset LastUsedUtc { get; init; } = DateTimeOffset.UtcNow;

    public string DisplayTarget => ConnectionMode == ViewerConnectionMode.Server
        ? $"{ServerHost}:{ServerPort}/{ServerDatabase}"
        : LocalDatabasePath ?? string.Empty;
}

public enum ViewerConnectionMode
{
    Local = 0,
    Server = 1
}

public enum DatabaseStorageMode
{
    Directory = 0,
    SingleFile = 1
}

/// <summary>
/// Internal registry entry. <see cref="Session"/> contains credentials and must never be serialized
/// to a client response; use <see cref="ConnectionDescriptor"/> for UI/API data.
/// </summary>
public sealed record class RegisteredConnection
{
    public required Guid Id { get; init; }

    public required ViewerSessionState Session { get; init; }

    public DateTimeOffset LastUsedUtc { get; init; } = DateTimeOffset.UtcNow;
}

public sealed class SetSafeModeRequest
{
    public bool Enabled { get; set; }
}

/// <summary>
/// Credential-free connection descriptor with the capability contract for that connection.
/// </summary>
public sealed record class ConnectionDescriptor
{
    public required Guid Id { get; init; }

    public required string Name { get; init; }

    public required ViewerConnectionMode ConnectionMode { get; init; }

    public required string DisplayTarget { get; init; }

    public string? LocalStorageMode { get; init; }

    public bool LocalReadOnly { get; init; }

    public bool SafeModeEnabled { get; init; } = true;

    public bool IsActive { get; init; }

    public DateTimeOffset ConnectedAtUtc { get; init; }

    public DateTimeOffset LastUsedUtc { get; init; }

    public required CapabilityContract Capabilities { get; init; }
}
