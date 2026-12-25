using System.Text.Json.Serialization;

namespace Scdms.Models;

/// <summary>
/// Versioned, credential-free description of what the active SharpCoreDB connection and SCDMS
/// studio can currently support.
/// </summary>
public sealed record class CapabilityContract
{
    public const int CurrentVersion = 1;

    public int ContractVersion { get; init; } = CurrentVersion;

    public bool Connected { get; init; }

    public DateTimeOffset GeneratedAtUtc { get; init; } = DateTimeOffset.UtcNow;

    public CapabilityEngineInfo? Engine { get; init; }

    public CapabilityConnectionInfo? Connection { get; init; }

    public IReadOnlyList<FeatureCapability> Features { get; init; } = [];
}

/// <summary>
/// Engine and studio versions used to explain compatibility decisions.
/// </summary>
public sealed record class CapabilityEngineInfo
{
    public required string Name { get; init; }

    public required string Version { get; init; }

    public required string StudioVersion { get; init; }
}

/// <summary>
/// Safe connection metadata. This deliberately contains no password or server credential.
/// </summary>
public sealed record class CapabilityConnectionInfo
{
    public required string Name { get; init; }

    public required string Mode { get; init; }

    public required string Target { get; init; }

    public required string StorageMode { get; init; }

    public required bool ReadOnly { get; init; }

    public bool SafeMode { get; init; }

    public required string Protocol { get; init; }

    /// <summary>SQL dialect profile of a local connection (SharpCoreDB 2.3.16); null on server connections.</summary>
    public string? SqlDialect { get; init; }

    /// <summary>SQLite rowid mode of a local connection (SharpCoreDB 2.3.16); null on server connections.</summary>
    public string? SqliteRowIdMode { get; init; }

    /// <summary>Writer concurrency of a local connection (SharpCoreDB 2.3.18; provider option since 2.3.19); null on server connections.</summary>
    public string? ConcurrencyMode { get; init; }
}

/// <summary>
/// A feature has separate engine and studio states because SharpCoreDB may support an operation
/// that SCDMS has not implemented yet, or SCDMS may know how to call it while the active connection
/// does not support it.
/// </summary>
public sealed record class FeatureCapability
{
    public required string Id { get; init; }

    public required CapabilityState Engine { get; init; }

    public required CapabilityState Studio { get; init; }

    public string? Reason { get; init; }

    /// <summary>
    /// Gets whether the feature can be offered by the current studio without overstating capability.
    /// </summary>
    public bool IsOffered => Engine == CapabilityState.Available && Studio == CapabilityState.Available;
}

/// <summary>
/// Describes whether a capability is available, limited, unsupported, or not yet determined.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter<CapabilityState>))]
public enum CapabilityState
{
    Unknown,
    Available,
    Limited,
    Unavailable
}
