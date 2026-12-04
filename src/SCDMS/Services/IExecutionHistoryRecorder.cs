using Scdms.Models;

namespace Scdms.Services;

/// <summary>
/// Records terminal async executions in the workspace history.
/// </summary>
public interface IExecutionHistoryRecorder
{
    Task RecordAsync(
        ExecutionSnapshot snapshot,
        string sql,
        ExecutionStartContext context,
        CancellationToken cancellationToken = default);
}
