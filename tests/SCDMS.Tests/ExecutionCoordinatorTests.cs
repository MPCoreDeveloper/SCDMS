using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Scdms.Models;
using Scdms.Services;
using SharpCoreDB;
using SharpCoreDB.Data.Provider;

namespace SCDMS.Tests;

public sealed class ExecutionCoordinatorTests
{
    [Fact]
    public async Task LocalBatch_ReturnsEveryTypedStatementAndClearsCredentials()
    {
        string databasePath = CreateDatabasePath();
        try
        {
            await CreateDatabaseAsync(databasePath);
            ExecutionCoordinator coordinator = CreateCoordinator();
            ExecutionStartContext context = CreateContext(databasePath);

            ExecutionSnapshot started = coordinator.Start(new StartExecutionRequest
            {
                Sql = "CREATE TABLE people (id INTEGER PRIMARY KEY AUTOINCREMENT, name TEXT NOT NULL);"
                    + "INSERT INTO people (name) VALUES ('Ada');"
                    + "SELECT id, name FROM people;"
            }, context);

            ExecutionSnapshot completed = await WaitForTerminalAsync(coordinator, started.Id);

            Assert.Equal(ExecutionLifecycle.Succeeded, completed.Status);
            Assert.Equal(3, completed.StatementCount);
            Assert.All(completed.Statements, statement => Assert.Equal(SqlStatementLifecycle.Succeeded, statement.Status));

            StatementExecutionSnapshot select = completed.Statements[2];
            Assert.Equal(["id", "name"], select.Columns.Select(column => column.Name));
            Assert.Single(select.Rows);
            Assert.Equal("1", select.Rows[0][0]?.ToString());
            Assert.Equal("Ada", select.Rows[0][1]?.ToString());
            Assert.Null(coordinator.Get(completed.Id, "another-session"));
            Assert.Null(coordinator.Cancel(completed.Id, "another-session"));

            string json = JsonSerializer.Serialize(completed);
            Assert.DoesNotContain("phase0-test-password", json, StringComparison.Ordinal);
            Assert.DoesNotContain("password=", json, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            TryDeleteDirectory(databasePath);
        }
    }

    [Fact]
    public async Task CommentLeadingSelect_StillReturnsTypedRows()
    {
        string databasePath = CreateDatabasePath();
        try
        {
            await CreateDatabaseAsync(databasePath);
            ExecutionCoordinator coordinator = CreateCoordinator();

            ExecutionSnapshot started = coordinator.Start(new StartExecutionRequest
            {
                Sql = "-- heading\nSELECT 42 AS answer;"
            }, CreateContext(databasePath));

            ExecutionSnapshot completed = await WaitForTerminalAsync(coordinator, started.Id);

            Assert.Equal(ExecutionLifecycle.Succeeded, completed.Status);
            StatementExecutionSnapshot select = Assert.Single(completed.Statements);
            Assert.Equal(["answer"], select.Columns.Select(column => column.Name));
            Assert.Equal("42", Assert.Single(select.Rows)[0]?.ToString());
        }
        finally
        {
            TryDeleteDirectory(databasePath);
        }
    }

    [Fact]
    public async Task InvalidSql_FailsTheCurrentStatementWithoutLosingTheBatch()
    {
        string databasePath = CreateDatabasePath();
        try
        {
            await CreateDatabaseAsync(databasePath);
            ExecutionCoordinator coordinator = CreateCoordinator();

            ExecutionSnapshot started = coordinator.Start(new StartExecutionRequest
            {
                Sql = "SELEC broken syntax; SELECT 2 AS never;",
                ConfirmDestructive = true
            }, CreateContext(databasePath));

            ExecutionSnapshot completed = await WaitForTerminalAsync(coordinator, started.Id);

            Assert.Equal(ExecutionLifecycle.Failed, completed.Status);
            Assert.False(string.IsNullOrWhiteSpace(completed.Error));
            Assert.Equal(SqlStatementLifecycle.Failed, completed.Statements[0].Status);
            Assert.Equal(SqlStatementLifecycle.Pending, completed.Statements[1].Status);
        }
        finally
        {
            TryDeleteDirectory(databasePath);
        }
    }

    [Fact]
    public async Task TransactionScope_RunsOnTheLiveConnectionUntilCommit()
    {
        string databasePath = CreateDatabasePath();
        try
        {
            await CreateDatabaseAsync(databasePath);
            ExecutionCoordinator coordinator = CreateCoordinator();
            ExecutionStartContext baseContext = CreateContext(databasePath);

            ExecutionSnapshot setup = coordinator.Start(new StartExecutionRequest
            {
                Sql = "CREATE TABLE tx_people (id INTEGER PRIMARY KEY, name TEXT);"
            }, baseContext);
            Assert.Equal(ExecutionLifecycle.Succeeded, (await WaitForTerminalAsync(coordinator, setup.Id)).Status);

            CancellationToken cancellationToken = TestContext.Current.CancellationToken;
            await using (SharpCoreDBConnection connection = new(baseContext.ConnectionString))
            {
                await connection.OpenAsync(cancellationToken);
                await using (SharpCoreDBTransaction transaction =
                    (SharpCoreDBTransaction)await connection.BeginTransactionAsync(cancellationToken))
                {
                    using SemaphoreSlim gate = new(1, 1);
                    TransactionExecutionScope scope = new(
                        ViewerConnectionMode.Local,
                        connection,
                        null,
                        gate);

                    ExecutionSnapshot started = coordinator.Start(new StartExecutionRequest
                    {
                        Sql = "INSERT INTO tx_people (id, name) VALUES (1, 'Ada');"
                    }, baseContext with { Transaction = scope });

                    ExecutionSnapshot completed = await WaitForTerminalAsync(coordinator, started.Id);
                    Assert.Equal(ExecutionLifecycle.Succeeded, completed.Status);
                    await transaction.CommitAsync(cancellationToken);
                }
            }

            ExecutionSnapshot verification = coordinator.Start(new StartExecutionRequest
            {
                Sql = "SELECT name FROM tx_people WHERE id = 1;"
            }, baseContext);
            ExecutionSnapshot verified = await WaitForTerminalAsync(coordinator, verification.Id);

            Assert.Equal(ExecutionLifecycle.Succeeded, verified.Status);
            Assert.Equal("Ada", verified.Statements[0].Rows[0][0]?.ToString());
        }
        finally
        {
            TryDeleteDirectory(databasePath);
        }
    }

    [Fact]
    public async Task SafeMode_BlocksDestructiveSqlUntilExplicitlyConfirmed()
    {
        string databasePath = CreateDatabasePath();
        try
        {
            await CreateDatabaseAsync(databasePath);
            ExecutionCoordinator coordinator = CreateCoordinator();
            ExecutionStartContext context = CreateContext(databasePath);

            SafeModeViolationException exception = Assert.Throws<SafeModeViolationException>(() =>
                coordinator.Start(new StartExecutionRequest
                {
                    Sql = "DELETE FROM people;"
                }, context));
            Assert.Single(exception.Violations);
            Assert.Equal(1, exception.Violations[0].StatementIndex);

            ExecutionSnapshot confirmed = coordinator.Start(new StartExecutionRequest
            {
                Sql = "DELETE FROM people;",
                ConfirmDestructive = true
            }, context);
            ExecutionSnapshot result = await WaitForTerminalAsync(coordinator, confirmed.Id);
            Assert.NotEqual(ExecutionLifecycle.Queued, result.Status);
        }
        finally
        {
            TryDeleteDirectory(databasePath);
        }
    }

    private static ExecutionCoordinator CreateCoordinator() => new(
        Options.Create(new ScdmsOptions
        {
            QueryTimeoutSeconds = 10,
            ResultRowLimit = 100
        }),
        new NoopHistoryRecorder());

    private static ExecutionStartContext CreateContext(string databasePath)
    {
        SharpCoreDBConnectionStringBuilder builder = new()
        {
            Path = databasePath,
            Password = "phase0-test-password",
            ReadOnly = false,
            Cache = "Private"
        };

        return new ExecutionStartContext(
            ViewerConnectionMode.Local,
            builder.ConnectionString,
            databasePath,
            "test-session",
            null);
    }

    private static async Task CreateDatabaseAsync(string databasePath)
    {
        ServiceCollection services = new();
        services.AddSharpCoreDB();
        await using ServiceProvider provider = services.BuildServiceProvider();
        DatabaseFactory factory = provider.GetRequiredService<DatabaseFactory>();
        await using var database = await Task.Run(
            () => factory.CreateWithOptions(databasePath, "phase0-test-password", DatabaseOptions.CreateDirectoryDefault()));
    }

    private static async Task<ExecutionSnapshot> WaitForTerminalAsync(
        ExecutionCoordinator coordinator,
        Guid executionId)
    {
        for (int attempt = 0; attempt < 200; attempt++)
        {
            ExecutionSnapshot? snapshot = coordinator.Get(executionId, "test-session");
            Assert.NotNull(snapshot);
            if (snapshot.Status is ExecutionLifecycle.Succeeded
                or ExecutionLifecycle.Failed
                or ExecutionLifecycle.Cancelled)
            {
                return snapshot;
            }

            await Task.Delay(50);
        }

        throw new TimeoutException("Execution did not reach a terminal state.");
    }

    private static string CreateDatabasePath() =>
        Path.Combine(Path.GetTempPath(), "scdms-execution-tests", Guid.NewGuid().ToString("N"));

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            Directory.Delete(path, recursive: true);
        }
        catch (IOException exception)
        {
            System.Diagnostics.Debug.WriteLine($"Cleanup failed: {exception.Message}");
        }
        catch (UnauthorizedAccessException exception)
        {
            System.Diagnostics.Debug.WriteLine($"Cleanup denied: {exception.Message}");
        }
    }

    private sealed class NoopHistoryRecorder : IExecutionHistoryRecorder
    {
        public Task RecordAsync(
            ExecutionSnapshot snapshot,
            string sql,
            ExecutionStartContext context,
            CancellationToken cancellationToken = default) => Task.CompletedTask;
    }
}
