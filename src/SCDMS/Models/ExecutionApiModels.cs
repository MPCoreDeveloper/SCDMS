using System.Text.Json.Serialization;

namespace Scdms.Models;

/// <summary>
/// Request body for starting an asynchronous SQL batch.
/// </summary>
public sealed class StartExecutionRequest
{
    public string Sql { get; set; } = string.Empty;

    public string? ParametersJson { get; set; }

    /// <summary>Set only after the user explicitly confirms Safe Mode findings.</summary>
    public bool ConfirmDestructive { get; set; }
}

/// <summary>
/// Request body for saving a query to the current workspace.
/// </summary>
public sealed class SaveWorkspaceQueryRequest
{
    public string Name { get; set; } = string.Empty;

    public string Sql { get; set; } = string.Empty;

    public string? ParametersJson { get; set; }
}

/// <summary>
/// Immutable snapshot of a running or completed execution. Job internals and credentials are never
/// represented here.
/// </summary>
public sealed record class ExecutionSnapshot
{
    public required Guid Id { get; init; }

    public required ExecutionLifecycle Status { get; init; }

    public required DateTimeOffset SubmittedAtUtc { get; init; }

    public DateTimeOffset? StartedAtUtc { get; init; }

    public DateTimeOffset? CompletedAtUtc { get; init; }

    public string? TargetDisplay { get; init; }

    public int CurrentStatement { get; init; }

    public required int StatementCount { get; init; }

    public bool CanCancel { get; init; }

    public string? Error { get; init; }

    public IReadOnlyList<StatementExecutionSnapshot> Statements { get; init; } = [];
}

/// <summary>
/// Per-statement execution result with typed columns and values.
/// </summary>
public sealed record class StatementExecutionSnapshot
{
    public required int Index { get; init; }

    public required string SqlPreview { get; init; }

    public required SqlStatementLifecycle Status { get; init; }

    public IReadOnlyList<ExecutionColumn> Columns { get; init; } = [];

    public IReadOnlyList<IReadOnlyList<object?>> Rows { get; init; } = [];

    public int AffectedRows { get; init; }

    public bool Truncated { get; init; }

    public long DurationMs { get; init; }

    public string? Error { get; init; }
}

/// <summary>
/// Result column metadata. <see cref="ClrType"/> allows the UI to select an appropriate cell renderer.
/// </summary>
public sealed record class ExecutionColumn
{
    public required string Name { get; init; }

    public required string ClrType { get; init; }
}

/// <summary>
/// Server-only details needed to re-run one successful row-returning statement for export.
/// </summary>
public sealed record class ExecutionExportDescriptor
{
    public required string Sql { get; init; }

    public required IReadOnlyDictionary<string, object?> Parameters { get; init; }

    public required ViewerConnectionMode ConnectionMode { get; init; }

    public string? TargetKey { get; init; }

    public required string TargetDisplay { get; init; }

    public required int StatementIndex { get; init; }
}

public enum ExportFormat
{
    Csv,
    Json
}

/// <summary>
/// Fully resolved connection and statement used by the export spooler.
/// </summary>
public sealed record class ExportSource
{
    public required string Sql { get; init; }

    public required IReadOnlyDictionary<string, object?> Parameters { get; init; }

    public required ViewerConnectionMode ConnectionMode { get; init; }

    public required string ConnectionString { get; init; }

    public required int TimeoutSeconds { get; init; }
}

public sealed record class SpooledExport
{
    public required string FilePath { get; init; }

    public required string ContentType { get; init; }

    public required string FileName { get; init; }

    public required long Bytes { get; init; }

    public required int Rows { get; init; }
}

public sealed class ExportLimitExceededException(string message) : InvalidOperationException(message);

/// <summary>
/// Lifecycle of the whole execution.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter<ExecutionLifecycle>))]
public enum ExecutionLifecycle
{
    Queued,
    Running,
    Cancelling,
    Succeeded,
    Failed,
    Cancelled
}

/// <summary>
/// Lifecycle of one statement in the batch.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter<SqlStatementLifecycle>))]
public enum SqlStatementLifecycle
{
    Pending,
    Running,
    Succeeded,
    Failed,
    Cancelled,
    NotRun
}
