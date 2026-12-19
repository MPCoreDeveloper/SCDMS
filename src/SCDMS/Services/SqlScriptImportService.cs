using System.Diagnostics;
using System.Text;
using Microsoft.Extensions.Options;
using Scdms.Models;

namespace Scdms.Services;

/// <summary>
/// Executes a SQL script statement by statement on a dedicated connection (the embedded provider or
/// the gRPC client, matching the active session). Statements are not wrapped in a transaction, so a
/// failure leaves the statements before it applied; the report names the failing statement index,
/// its preview and how many statements ran before it.
/// </summary>
public sealed class SqlScriptImportService(
    IViewerConnectionService connectionService,
    IViewerTransactionService transactionService,
    IOptions<ScdmsOptions> options) : ISqlScriptImportService
{
    private const int PreviewLength = 160;

    private readonly IViewerConnectionService _connectionService = connectionService;
    private readonly IViewerTransactionService _transactionService = transactionService;
    private readonly ScdmsOptions _options = options.Value;

    /// <inheritdoc />
    public async Task<SqlImportResult> ImportAsync(
        SqlImportRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (string.IsNullOrWhiteSpace(request.Sql))
        {
            throw new ArgumentException("The SQL file is empty.", nameof(request));
        }

        int maxBytes = Math.Max(1024, _options.MaxSqlImportBytes);
        if (Encoding.UTF8.GetByteCount(request.Sql) > maxBytes)
        {
            throw new ArgumentException(
                $"The SQL file is larger than the {maxBytes / (1024 * 1024)} MB import limit.");
        }

        IReadOnlyList<SqlStatement> statements = SqlStatementParser.ParseBatch(request.Sql);
        if (statements.Count == 0)
        {
            throw new ArgumentException("The SQL file contains no executable statement.");
        }

        int maxStatements = Math.Max(1, _options.MaxSqlImportStatements);
        if (statements.Count > maxStatements)
        {
            throw new ArgumentException(
                $"The SQL file contains {statements.Count:N0} statements; the limit is {maxStatements:N0} per import.");
        }

        ViewerSessionState session = _connectionService.GetCurrentSession()
            ?? throw new InvalidOperationException("No active database connection is available.");
        if (session.ConnectionMode == ViewerConnectionMode.Local && session.LocalReadOnly)
        {
            throw new InvalidOperationException(
                "The active local connection is read-only; reopen it without Read-only to import a script.");
        }

        if (_transactionService.GetActiveTransaction() is not null)
        {
            throw new InvalidOperationException(
                "Commit or roll back the active transaction before importing a script.");
        }

        if (session.SafeModeEnabled && !request.ConfirmDestructive)
        {
            IReadOnlyList<SqlSafetyViolation> violations = SqlSafetyClassifier.FindDestructive(statements);
            if (violations.Count > 0)
            {
                throw new InvalidOperationException(
                    $"Safe Mode is enabled and the script contains {violations.Count} destructive statement(s) "
                    + $"(first: {violations[0].Reason}). Confirm the import to run it.");
            }
        }

        await using IScriptCommandConnection connection = await OpenAsync(session, cancellationToken)
            .ConfigureAwait(false);
        var stopwatch = Stopwatch.StartNew();
        var executed = 0;
        long affectedRows = 0;
        for (var index = 0; index < statements.Count; index++)
        {
            string sql = statements[index].ExecutableSql;
            try
            {
                affectedRows += await connection.ExecuteAsync(sql, cancellationToken).ConfigureAwait(false);
                executed++;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception exception)
            {
                stopwatch.Stop();
                return new SqlImportResult
                {
                    Success = false,
                    Error = DescribeError(exception),
                    TotalStatements = statements.Count,
                    ExecutedStatements = executed,
                    AffectedRows = affectedRows,
                    DurationMs = stopwatch.ElapsedMilliseconds,
                    FailedStatementIndex = index + 1,
                    FailedStatementPreview = Preview(sql)
                };
            }
        }

        stopwatch.Stop();
        return new SqlImportResult
        {
            Success = true,
            TotalStatements = statements.Count,
            ExecutedStatements = executed,
            AffectedRows = affectedRows,
            DurationMs = stopwatch.ElapsedMilliseconds
        };
    }

    private async Task<IScriptCommandConnection> OpenAsync(
        ViewerSessionState session,
        CancellationToken cancellationToken)
    {
        if (session.ConnectionMode == ViewerConnectionMode.Server)
        {
            var serverConnection = new SharpCoreDB.Client.SharpCoreDBConnection(
                _connectionService.BuildServerConnectionString(session));
            await serverConnection.OpenAsync(cancellationToken).ConfigureAwait(false);
            return new ServerScriptConnection(
                serverConnection,
                Math.Max(1000, _options.QueryTimeoutSeconds * 1000));
        }

        var localConnection = new SharpCoreDB.Data.Provider.SharpCoreDBConnection(
            _connectionService.BuildLocalConnectionString(session));
        await localConnection.OpenAsync(cancellationToken).ConfigureAwait(false);
        return new LocalScriptConnection(localConnection, Math.Max(1, _options.QueryTimeoutSeconds));
    }

    private static string Preview(string sql)
    {
        string collapsed = string.Join(' ', sql.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return collapsed.Length <= PreviewLength ? collapsed : collapsed[..PreviewLength] + "…";
    }

    /// <summary>
    /// Unwraps the provider's generic wrapper messages (for example "Error executing non-query command
    /// asynchronously.") so the report carries the engine's own failure text.
    /// </summary>
    private static string DescribeError(Exception exception)
    {
        var messages = new List<string>();
        for (Exception? current = exception; current is not null; current = current.InnerException)
        {
            if (!string.IsNullOrWhiteSpace(current.Message)
                && !messages.Contains(current.Message, StringComparer.Ordinal))
            {
                messages.Add(current.Message);
            }
        }

        return messages.Count == 0 ? exception.Message : string.Join(" → ", messages);
    }

    private interface IScriptCommandConnection : IAsyncDisposable
    {
        Task<int> ExecuteAsync(string sql, CancellationToken cancellationToken);
    }

    private sealed class LocalScriptConnection(
        SharpCoreDB.Data.Provider.SharpCoreDBConnection connection,
        int timeoutSeconds) : IScriptCommandConnection
    {
        public async Task<int> ExecuteAsync(string sql, CancellationToken cancellationToken)
        {
            using var command = new SharpCoreDB.Data.Provider.SharpCoreDBCommand(sql, connection)
            {
                CommandTimeout = timeoutSeconds
            };
            return await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        public async ValueTask DisposeAsync() => await connection.DisposeAsync().ConfigureAwait(false);
    }

    private sealed class ServerScriptConnection(
        SharpCoreDB.Client.SharpCoreDBConnection connection,
        int timeoutMilliseconds) : IScriptCommandConnection
    {
        public async Task<int> ExecuteAsync(string sql, CancellationToken cancellationToken)
        {
            SharpCoreDB.Client.SharpCoreDBCommand command = connection.CreateCommand();
            command.CommandText = sql;
            command.CommandTimeout = timeoutMilliseconds;
            return await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        public async ValueTask DisposeAsync() => await connection.DisposeAsync().ConfigureAwait(false);
    }
}