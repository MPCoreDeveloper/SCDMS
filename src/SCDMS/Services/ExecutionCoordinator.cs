using System.Collections.Concurrent;
using System.Data.Common;
using System.Diagnostics;
using Microsoft.Extensions.Options;
using Scdms.Models;
using SharpCoreDB.Client;
using SharpCoreDB.Data.Provider;

namespace Scdms.Services;

/// <summary>
/// Runs SQL batches in the background and stores bounded, credential-free snapshots in memory.
/// </summary>
public sealed class ExecutionCoordinator(
    IOptions<ScdmsOptions> options,
    IExecutionHistoryRecorder historyRecorder) : IExecutionCoordinator
{
    private const int MaxRetainedJobs = 50;
    private static readonly TimeSpan CompletedJobRetention = TimeSpan.FromMinutes(15);
    private const int MaxBatchStatements = 100;

    private readonly ConcurrentDictionary<Guid, ExecutionJob> _jobs = new();
    private readonly ScdmsOptions _options = options.Value;
    private readonly IExecutionHistoryRecorder _historyRecorder = historyRecorder;

    /// <inheritdoc />
    public ExecutionSnapshot Start(StartExecutionRequest request, ExecutionStartContext context)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(context);

        if (string.IsNullOrWhiteSpace(request.Sql))
        {
            throw new ArgumentException("Enter at least one SQL statement.", nameof(request));
        }

        IReadOnlyList<SqlStatement> statements = SqlStatementParser.ParseBatch(request.Sql);
        if (statements.Count == 0)
        {
            throw new ArgumentException("Enter at least one executable SQL statement.", nameof(request));
        }

        if (context.SafeModeEnabled && !request.ConfirmDestructive)
        {
            IReadOnlyList<SqlSafetyViolation> violations = SqlSafetyClassifier.FindDestructive(statements);
            if (violations.Count > 0)
            {
                throw new SafeModeViolationException(violations);
            }
        }

        if (statements.Count > MaxBatchStatements)
        {
            throw new ArgumentException(
                $"A batch may contain at most {MaxBatchStatements} statements.",
                nameof(request));
        }

        IReadOnlyDictionary<string, object?> parameters = SqlParameterParser.Parse(request.ParametersJson);
        PruneCompletedJobs();

        ExecutionJob job = new(
            statements,
            parameters,
            context,
            Math.Max(1, _options.QueryTimeoutSeconds),
            Math.Max(1, _options.ResultRowLimit),
            request.Sql);

        if (!_jobs.TryAdd(job.Id, job))
        {
            throw new InvalidOperationException("Could not allocate an execution id.");
        }

        _ = Task.Run(() => ExecuteAsync(job));
        return job.Snapshot();
    }

    /// <inheritdoc />
    public ExecutionSnapshot? Get(Guid id, string ownerKey) =>
        _jobs.TryGetValue(id, out ExecutionJob? job) && job.IsOwnedBy(ownerKey)
            ? job.Snapshot()
            : null;

    /// <inheritdoc />
    public ExecutionSnapshot? Cancel(Guid id, string ownerKey) =>
        _jobs.TryGetValue(id, out ExecutionJob? job) && job.IsOwnedBy(ownerKey)
            ? job.RequestCancellation()
            : null;

    /// <inheritdoc />
    public ExecutionExportDescriptor? GetExport(Guid id, string ownerKey, int statementIndex) =>
        _jobs.TryGetValue(id, out ExecutionJob? job) && job.IsOwnedBy(ownerKey)
            ? job.GetExport(statementIndex)
            : null;

    private async Task ExecuteAsync(ExecutionJob job)
    {
        job.MarkRunning();
        ExecutionStartContext context = job.Context;

        try
        {
            if (context.Transaction is { } transactionScope)
            {
                if (transactionScope.ConnectionMode != context.ConnectionMode)
                {
                    throw new InvalidOperationException("The active transaction does not match the execution connection mode.");
                }

                await transactionScope.Gate.WaitAsync(job.CancellationToken).ConfigureAwait(false);
                try
                {
                    if (transactionScope.LocalConnection is not null)
                    {
                        await ExecuteLocalStatementsAsync(job, transactionScope.LocalConnection).ConfigureAwait(false);
                    }
                    else if (transactionScope.ServerConnection is not null)
                    {
                        await ExecuteServerStatementsAsync(job, transactionScope.ServerConnection).ConfigureAwait(false);
                    }
                    else
                    {
                        throw new InvalidOperationException("The active transaction has no execution connection.");
                    }
                }
                finally
                {
                    transactionScope.Gate.Release();
                }
            }
            else if (context.ConnectionMode == ViewerConnectionMode.Server)
            {
                await ExecuteServerAsync(job, context.ConnectionString).ConfigureAwait(false);
            }
            else
            {
                await ExecuteLocalAsync(job, context.ConnectionString).ConfigureAwait(false);
            }

            job.Complete(ExecutionLifecycle.Succeeded, error: null);
        }
        catch (OperationCanceledException) when (job.IsCancellationRequested)
        {
            job.MarkCurrentStatementCancelled();
            job.Complete(ExecutionLifecycle.Cancelled, "Execution was cancelled.");
        }
        catch (Exception exception)
        {
            job.MarkCurrentStatementFailed(exception.Message);
            job.Complete(ExecutionLifecycle.Failed, exception.Message);
        }
        finally
        {
            job.ClearConnectionString();
            try
            {
                await _historyRecorder.RecordAsync(
                    job.Snapshot(),
                    job.OriginalSql,
                    context,
                    CancellationToken.None).ConfigureAwait(false);
            }
            catch
            {
                // History is best-effort and must never change the execution outcome.
            }
        }
    }

    private async Task ExecuteLocalAsync(ExecutionJob job, string connectionString)
    {
        await using SharpCoreDB.Data.Provider.SharpCoreDBConnection connection = new(connectionString);
        await connection.OpenAsync(job.CancellationToken).ConfigureAwait(false);
        await ExecuteLocalStatementsAsync(job, connection).ConfigureAwait(false);
    }

    private async Task ExecuteLocalStatementsAsync(
        ExecutionJob job,
        SharpCoreDB.Data.Provider.SharpCoreDBConnection connection)
    {
        foreach (SqlStatement statement in job.Statements)
        {
            job.CancellationToken.ThrowIfCancellationRequested();
            job.MarkStatementRunning(statement);
            int index = job.CurrentStatement;

            StatementExecutionSnapshot result = await RunStatementAsync(
                job,
                statement,
                index,
                async cancellationToken =>
                {
                    using SharpCoreDB.Data.Provider.SharpCoreDBCommand command = new(statement.ExecutableSql, connection)
                    {
                        CommandTimeout = job.TimeoutSeconds
                    };
                    foreach ((string name, object? value) in job.Parameters)
                    {
                        string normalizedName = name.StartsWith('@') ? name : $"@{name}";
                        command.Parameters.Add(normalizedName, value);
                    }

                    if (IsRowReturningStatement(statement.ExecutableSql))
                    {
                        await using DbDataReader reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
                        return await ReadResultAsync(reader, job.RowLimit, cancellationToken).ConfigureAwait(false);
                    }

                    int affectedRows = await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
                    return new StatementExecutionSnapshot
                    {
                        Index = 0,
                        SqlPreview = string.Empty,
                        Status = SqlStatementLifecycle.Succeeded,
                        AffectedRows = affectedRows
                    };
                }).ConfigureAwait(false);

            job.CompleteStatement(index, result);
        }
    }

    private async Task ExecuteServerAsync(ExecutionJob job, string connectionString)
    {
        await using SharpCoreDB.Client.SharpCoreDBConnection connection = new(connectionString);
        await connection.OpenAsync(job.CancellationToken).ConfigureAwait(false);
        await ExecuteServerStatementsAsync(job, connection).ConfigureAwait(false);
    }

    private async Task ExecuteServerStatementsAsync(
        ExecutionJob job,
        SharpCoreDB.Client.SharpCoreDBConnection connection)
    {
        foreach (SqlStatement statement in job.Statements)
        {
            job.CancellationToken.ThrowIfCancellationRequested();
            job.MarkStatementRunning(statement);
            int index = job.CurrentStatement;

            StatementExecutionSnapshot result = await RunStatementAsync(
                job,
                statement,
                index,
                async cancellationToken =>
                {
                    SharpCoreDB.Client.SharpCoreDBCommand command = connection.CreateCommand();
                    command.CommandText = statement.ExecutableSql;
                    command.CommandTimeout = Math.Max(1000, job.TimeoutSeconds * 1000);
                    foreach ((string name, object? value) in job.Parameters)
                    {
                        string normalizedName = name.StartsWith('@') ? name : $"@{name}";
                        command.AddParameter(normalizedName, value);
                    }

                    if (IsRowReturningStatement(statement.ExecutableSql))
                    {
                        await using DbDataReader reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
                        return await ReadResultAsync(reader, job.RowLimit, cancellationToken).ConfigureAwait(false);
                    }

                    int affectedRows = await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
                    return new StatementExecutionSnapshot
                    {
                        Index = 0,
                        SqlPreview = string.Empty,
                        Status = SqlStatementLifecycle.Succeeded,
                        AffectedRows = affectedRows
                    };
                }).ConfigureAwait(false);

            job.CompleteStatement(index, result);
        }
    }

    private void PruneCompletedJobs()
    {
        DateTimeOffset cutoff = DateTimeOffset.UtcNow - CompletedJobRetention;
        foreach ((Guid id, ExecutionJob job) in _jobs)
        {
            if (job.IsTerminal && job.CompletedAtUtc is DateTimeOffset completedAt && completedAt < cutoff)
            {
                if (_jobs.TryRemove(id, out ExecutionJob? removed))
                {
                    removed.Dispose();
                }
            }
        }

        if (_jobs.Count < MaxRetainedJobs)
        {
            return;
        }

        foreach ((Guid id, ExecutionJob job) in _jobs
                     .Where(pair => pair.Value.IsTerminal)
                     .OrderBy(pair => pair.Value.CompletedAtUtc)
                     .Take(_jobs.Count - MaxRetainedJobs + 1))
        {
            if (_jobs.TryRemove(id, out ExecutionJob? removed))
            {
                removed.Dispose();
            }
        }
    }

    private static async Task<StatementExecutionSnapshot> RunStatementAsync(
        ExecutionJob job,
        SqlStatement statement,
        int index,
        Func<CancellationToken, Task<StatementExecutionSnapshot>> execute)
    {
        Stopwatch stopwatch = Stopwatch.StartNew();
        using CancellationTokenSource statementTimeout = CancellationTokenSource.CreateLinkedTokenSource(job.CancellationToken);
        statementTimeout.CancelAfter(TimeSpan.FromSeconds(job.TimeoutSeconds));

        try
        {
            StatementExecutionSnapshot result = await execute(statementTimeout.Token).ConfigureAwait(false);
            stopwatch.Stop();
            return result with
            {
                Index = index + 1,
                SqlPreview = BuildPreview(statement.Sql),
                DurationMs = stopwatch.ElapsedMilliseconds
            };
        }
        catch (OperationCanceledException) when (job.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException exception)
        {
            stopwatch.Stop();
            string message = $"SQL execution exceeded {job.TimeoutSeconds} seconds.";
            job.FailStatement(index, message, stopwatch.ElapsedMilliseconds);
            throw new TimeoutException(message, exception);
        }
        catch (Exception exception)
        {
            stopwatch.Stop();
            job.FailStatement(index, exception.Message, stopwatch.ElapsedMilliseconds);
            throw;
        }
    }

    private static async Task<StatementExecutionSnapshot> ReadResultAsync(
        DbDataReader reader,
        int rowLimit,
        CancellationToken cancellationToken)
    {
        // Prime the reader: the gRPC client fills its column metadata with the first response frame,
        // so FieldCount/GetName/GetFieldType are only meaningful after the first ReadAsync.
        bool hasRow = await reader.ReadAsync(cancellationToken).ConfigureAwait(false);

        List<ExecutionColumn> columns = new(reader.FieldCount);
        for (int columnIndex = 0; columnIndex < reader.FieldCount; columnIndex++)
        {
            Type? fieldType = reader.GetFieldType(columnIndex);
            columns.Add(new ExecutionColumn
            {
                Name = reader.GetName(columnIndex),
                ClrType = fieldType?.Name ?? "Unknown"
            });
        }

        List<IReadOnlyList<object?>> rows = new(Math.Min(rowLimit, 256));
        bool truncated = false;

        while (hasRow)
        {
            if (rows.Count >= rowLimit)
            {
                truncated = true;
                break;
            }

            object?[] values = new object?[reader.FieldCount];
            for (int columnIndex = 0; columnIndex < reader.FieldCount; columnIndex++)
            {
                object value = reader.GetValue(columnIndex);
                values[columnIndex] = value is DBNull ? null : value;
            }

            rows.Add(values);
            hasRow = await reader.ReadAsync(cancellationToken).ConfigureAwait(false);
        }

        return new StatementExecutionSnapshot
        {
            Index = 0,
            SqlPreview = string.Empty,
            Status = SqlStatementLifecycle.Succeeded,
            Columns = columns,
            Rows = rows,
            Truncated = truncated
        };
    }

    private static bool IsRowReturningStatement(string statement)
    {
        string trimmed = statement.TrimStart();
        return trimmed.StartsWith("SELECT", StringComparison.OrdinalIgnoreCase)
            || trimmed.StartsWith("WITH", StringComparison.OrdinalIgnoreCase)
            || trimmed.StartsWith("EXPLAIN", StringComparison.OrdinalIgnoreCase)
            || trimmed.StartsWith("VALUES", StringComparison.OrdinalIgnoreCase)
            || trimmed.StartsWith("PRAGMA", StringComparison.OrdinalIgnoreCase);
    }

    private static string BuildPreview(string sql)
    {
        string normalized = sql.Trim();
        return normalized.Length <= 180 ? normalized : normalized[..180] + "...";
    }

    private sealed class ExecutionJob : IDisposable
    {
        private readonly object _gate = new();
        private readonly CancellationTokenSource _cancellation = new();
        private readonly StatementExecutionSnapshot[] _statementResults;
        private ExecutionStartContext _context;
        private ExecutionLifecycle _status = ExecutionLifecycle.Queued;
        private DateTimeOffset? _startedAtUtc;
        private DateTimeOffset? _completedAtUtc;
        private string? _error;
        private int _currentStatement;

        public ExecutionJob(
            IReadOnlyList<SqlStatement> statements,
            IReadOnlyDictionary<string, object?> parameters,
            ExecutionStartContext context,
            int timeoutSeconds,
            int rowLimit,
            string originalSql)
        {
            Id = Guid.NewGuid();
            Statements = statements;
            Parameters = parameters;
            _context = context;
            TimeoutSeconds = timeoutSeconds;
            RowLimit = rowLimit;
            OriginalSql = originalSql;
            SubmittedAtUtc = DateTimeOffset.UtcNow;
            _statementResults = statements
                .Select((statement, index) => new StatementExecutionSnapshot
                {
                    Index = index + 1,
                    SqlPreview = BuildPreview(statement.Sql),
                    Status = SqlStatementLifecycle.Pending
                })
                .ToArray();
        }

        /// <summary>Releases the per-job cancellation source once the job is evicted.</summary>
        public void Dispose() => _cancellation.Dispose();

        public Guid Id { get; }

        public IReadOnlyList<SqlStatement> Statements { get; }

        public IReadOnlyDictionary<string, object?> Parameters { get; }

        public string OriginalSql { get; }

        public int TimeoutSeconds { get; }

        public int RowLimit { get; }

        public DateTimeOffset SubmittedAtUtc { get; }

        public bool IsOwnedBy(string ownerKey)
        {
            lock (_gate)
            {
                return string.Equals(_context.OwnerKey, ownerKey, StringComparison.Ordinal);
            }
        }

        public ExecutionExportDescriptor? GetExport(int statementIndex)
        {
            lock (_gate)
            {
                if (!IsTerminalLocked() || statementIndex < 1 || statementIndex > Statements.Count)
                {
                    return null;
                }

                SqlStatement statement = Statements[statementIndex - 1];
                StatementExecutionSnapshot? result = _statementResults[statementIndex - 1];
                if (result.Status != SqlStatementLifecycle.Succeeded
                    || !IsRowReturningStatement(statement.ExecutableSql))
                {
                    return null;
                }

                return new ExecutionExportDescriptor
                {
                    Sql = statement.ExecutableSql,
                    Parameters = Parameters,
                    ConnectionMode = _context.ConnectionMode,
                    TargetKey = _context.TargetKey,
                    TargetDisplay = _context.TargetDisplay,
                    StatementIndex = statementIndex
                };
            }
        }

        public CancellationToken CancellationToken => _cancellation.Token;

        public bool IsCancellationRequested => _cancellation.IsCancellationRequested;

        public ViewerConnectionMode ConnectionMode
        {
            get
            {
                lock (_gate)
                {
                    return _context.ConnectionMode;
                }
            }
        }

        public ExecutionStartContext Context
        {
            get
            {
                lock (_gate)
                {
                    return _context;
                }
            }
        }

        public int CurrentStatement
        {
            get
            {
                lock (_gate)
                {
                    return _currentStatement;
                }
            }
        }

        public bool IsTerminal
        {
            get
            {
                lock (_gate)
                {
                    return IsTerminalLocked();
                }
            }
        }

        public DateTimeOffset? CompletedAtUtc
        {
            get
            {
                lock (_gate)
                {
                    return _completedAtUtc;
                }
            }
        }

        public void MarkRunning()
        {
            lock (_gate)
            {
                _status = ExecutionLifecycle.Running;
                _startedAtUtc = DateTimeOffset.UtcNow;
                if (_statementResults.Length > 0)
                {
                    _statementResults[0] = _statementResults[0] with
                    {
                        Status = SqlStatementLifecycle.Running
                    };
                }
            }
        }

        public void MarkStatementRunning(SqlStatement statement)
        {
            lock (_gate)
            {
                int index = _currentStatement;
                if (index >= 0 && index < _statementResults.Length)
                {
                    _statementResults[index] = _statementResults[index] with
                    {
                        SqlPreview = BuildPreview(statement.Sql),
                        Status = SqlStatementLifecycle.Running
                    };
                }
            }
        }

        public void CompleteStatement(int index, StatementExecutionSnapshot result)
        {
            lock (_gate)
            {
                if (index >= 0 && index < _statementResults.Length)
                {
                    _statementResults[index] = result;
                    if (index + 1 < _statementResults.Length)
                    {
                        _currentStatement = index + 1;
                    }
                }
            }
        }

        public void FailStatement(int index, string error, long durationMs)
        {
            lock (_gate)
            {
                if (index >= 0 && index < _statementResults.Length)
                {
                    _statementResults[index] = _statementResults[index] with
                    {
                        Status = SqlStatementLifecycle.Failed,
                        Error = error,
                        DurationMs = durationMs
                    };
                }
            }
        }

        public void MarkCurrentStatementFailed(string error)
        {
            lock (_gate)
            {
                int index = _currentStatement;
                if (index >= 0 && index < _statementResults.Length
                    && _statementResults[index].Status is SqlStatementLifecycle.Pending or SqlStatementLifecycle.Running)
                {
                    _statementResults[index] = _statementResults[index] with
                    {
                        Status = SqlStatementLifecycle.Failed,
                        Error = error
                    };
                }
            }
        }

        public void MarkCurrentStatementCancelled()
        {
            lock (_gate)
            {
                int index = _currentStatement;
                if (index >= 0 && index < _statementResults.Length
                    && _statementResults[index].Status is SqlStatementLifecycle.Pending or SqlStatementLifecycle.Running)
                {
                    _statementResults[index] = _statementResults[index] with
                    {
                        Status = SqlStatementLifecycle.Cancelled,
                        Error = "Execution was cancelled."
                    };
                }
            }
        }

        public void Complete(ExecutionLifecycle status, string? error)
        {
            lock (_gate)
            {
                if (IsTerminalLocked())
                {
                    return;
                }

                _status = status;
                _error = error;
                _completedAtUtc = DateTimeOffset.UtcNow;
            }
        }

        public ExecutionSnapshot RequestCancellation()
        {
            ExecutionSnapshot snapshot;
            bool shouldCancel = false;
            lock (_gate)
            {
                if (!IsTerminalLocked() && _status is ExecutionLifecycle.Queued or ExecutionLifecycle.Running)
                {
                    _status = ExecutionLifecycle.Cancelling;
                    shouldCancel = true;
                }

                snapshot = BuildSnapshotLocked();
            }

            if (shouldCancel)
            {
                _cancellation.Cancel();
            }

            return snapshot;
        }

        public void ClearConnectionString()
        {
            lock (_gate)
            {
                _context = _context with { ConnectionString = string.Empty };
            }
        }

        public ExecutionSnapshot Snapshot()
        {
            lock (_gate)
            {
                return BuildSnapshotLocked();
            }
        }

        private bool IsTerminalLocked() =>
            _status is ExecutionLifecycle.Succeeded or ExecutionLifecycle.Failed or ExecutionLifecycle.Cancelled;

        private ExecutionSnapshot BuildSnapshotLocked() => new()
        {
            Id = Id,
            Status = _status,
            SubmittedAtUtc = SubmittedAtUtc,
            StartedAtUtc = _startedAtUtc,
            CompletedAtUtc = _completedAtUtc,
            TargetDisplay = _context.TargetDisplay,
            CurrentStatement = _startedAtUtc is null ? 0 : _currentStatement + 1,
            StatementCount = _statementResults.Length,
            CanCancel = !IsTerminalLocked() && _status is ExecutionLifecycle.Queued or ExecutionLifecycle.Running,
            Error = _error,
            Statements = [.. _statementResults]
        };
    }
}




