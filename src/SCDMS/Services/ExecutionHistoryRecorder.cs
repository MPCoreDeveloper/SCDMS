using Scdms.Models;

namespace Scdms.Services;

/// <summary>
/// Persists a compact history entry for each terminal async execution.
/// </summary>
public sealed class ExecutionHistoryRecorder(IQueryWorkspaceStore workspaceStore) : IExecutionHistoryRecorder
{
    private readonly IQueryWorkspaceStore _workspaceStore = workspaceStore;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public async Task RecordAsync(
        ExecutionSnapshot snapshot,
        string sql,
        ExecutionStartContext context,
        CancellationToken cancellationToken = default)
    {
        if (snapshot.Status is not (ExecutionLifecycle.Succeeded
            or ExecutionLifecycle.Failed
            or ExecutionLifecycle.Cancelled))
        {
            return;
        }

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            QueryWorkspaceState workspace = await _workspaceStore.LoadAsync(cancellationToken).ConfigureAwait(false);
            string preview = sql.Length <= 180 ? sql : sql[..180] + "...";

            List<QueryHistoryItem> history = [.. workspace.History];
            history.Insert(0, new QueryHistoryItem
            {
                Id = Guid.NewGuid(),
                SqlPreview = preview,
                Sql = sql,
                // Bound parameter values are deliberately omitted from history; they may contain credentials.
                ParametersJson = string.Empty,
                ConnectionMode = context.ConnectionMode,
                TargetKey = context.TargetKey,
                TargetDisplay = context.TargetDisplay,
                Succeeded = snapshot.Status == ExecutionLifecycle.Succeeded,
                StatusMessage = snapshot.Error,
                ExecutedAtUtc = DateTimeOffset.UtcNow
            });

            await _workspaceStore.SaveAsync(new QueryWorkspaceState
            {
                SavedQueries = workspace.SavedQueries,
                History = history
            }, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }
}
