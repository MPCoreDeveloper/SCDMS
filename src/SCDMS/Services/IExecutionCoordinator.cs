using Scdms.Models;

namespace Scdms.Services;

/// <summary>
/// Immutable connection details captured for one background execution. The connection string is
/// held in memory only and is removed from the job after completion.
/// </summary>
public sealed record ExecutionStartContext(
    ViewerConnectionMode ConnectionMode,
    string ConnectionString,
    string TargetDisplay,
    string OwnerKey,
    TransactionExecutionScope? Transaction = null,
    string? TargetKey = null,
    bool SafeModeEnabled = true);

/// <summary>
/// Coordinates asynchronous SQL executions for the current SCDMS process.
/// </summary>
public interface IExecutionCoordinator
{
    ExecutionSnapshot Start(StartExecutionRequest request, ExecutionStartContext context);

    ExecutionSnapshot? Get(Guid id, string ownerKey);

    ExecutionSnapshot? Cancel(Guid id, string ownerKey);

    /// <summary>
    /// Returns the server-only descriptor for exporting one successful row-returning statement.
    /// </summary>
    ExecutionExportDescriptor? GetExport(Guid id, string ownerKey, int statementIndex);
}
