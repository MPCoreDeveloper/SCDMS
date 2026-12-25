using System.Globalization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using SharpCoreDB;
using SharpCoreDB.Data.Provider;
using Scdms.Models;
using Scdms.Services;

namespace Scdms.Tests;

public sealed class SqlScriptImportServiceTests
{
    private const string Password = "import-test-password";

    [Fact]
    public async Task ImportAsync_CreatesTableInsertsRowsAndIndex()
    {
        string databasePath = TempDatabasePath();
        try
        {
            await CreateDatabaseAsync(databasePath);
            SqlScriptImportService service = CreateService(LocalSession(databasePath));

            SqlImportResult result = await service.ImportAsync(
                new SqlImportRequest
                {
                    FileName = "seed.sql",
                    Sql =
                        "CREATE TABLE \"people\" (\"id\" INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT, \"name\" TEXT NOT NULL);\n"
                        + "INSERT INTO \"people\" (\"name\") VALUES ('Ada');\n"
                        + "INSERT INTO \"people\" (\"name\") VALUES ('Grace');\n"
                        + "CREATE INDEX \"ix_people_name\" ON \"people\" (\"name\");",
                    ConfirmDestructive = true
                },
                TestContext.Current.CancellationToken);

            Assert.True(result.Success, result.Error);
            Assert.Equal(4, result.TotalStatements);
            Assert.Equal(4, result.ExecutedStatements);
            Assert.True(result.AffectedRows >= 2);
            Assert.Equal(0, result.FailedStatementIndex);
            Assert.Null(result.FailedStatementPreview);
            Assert.Equal(2L, await CountPeopleAsync(databasePath));
        }
        finally
        {
            DeleteDatabase(databasePath);
        }
    }

    [Fact]
    public async Task ImportAsync_ReplaysSchemasSequencesIdentityAndComputedColumns()
    {
        string databasePath = TempDatabasePath();
        try
        {
            await CreateDatabaseAsync(databasePath);
            SqlScriptImportService service = CreateService(LocalSession(databasePath));

            SqlImportResult result = await service.ImportAsync(
                new SqlImportRequest
                {
                    FileName = "schema-874.sql",
                    Sql =
                        "CREATE SCHEMA \"sales\";\n"
                        + "CREATE SEQUENCE \"sales\".\"order_seq\" START WITH 10 INCREMENT BY 5;\n"
                        + "CREATE TABLE \"sales\".\"orders\" (\n"
                        + "    \"id\" INTEGER NOT NULL PRIMARY KEY GENERATED ALWAYS AS IDENTITY (START WITH 100 INCREMENT BY 5),\n"
                        + "    \"qty\" INTEGER NOT NULL,\n"
                        + "    \"price\" INTEGER NOT NULL,\n"
                        + "    \"total\" INTEGER GENERATED ALWAYS AS (qty * price) STORED,\n"
                        + "    CONSTRAINT \"ck_price_pos\" CHECK (\"price\" > 0),\n"
                        + "    CONSTRAINT \"uq_orders_qty_price\" UNIQUE (\"qty\", \"price\")\n"
                        + ");\n"
                        + "INSERT INTO \"sales\".\"orders\" (\"id\", \"qty\", \"price\") OVERRIDING SYSTEM VALUE VALUES (105, 3, 4);\n"
                        + "CREATE INDEX \"ix_orders_total\" ON \"sales\".\"orders\" (\"total\");",
                    ConfirmDestructive = true
                },
                TestContext.Current.CancellationToken);

            Assert.True(result.Success, result.Error);
            Assert.Equal(5, result.ExecutedStatements);

            await using var connection = new SharpCoreDBConnection(ConnectionString(databasePath));
            await connection.OpenAsync(TestContext.Current.CancellationToken);
            using var command = new SharpCoreDBCommand("SELECT id, total FROM sales.orders", connection);
            await using var reader = await command.ExecuteReaderAsync(TestContext.Current.CancellationToken);
            Assert.True(await reader.ReadAsync(TestContext.Current.CancellationToken));
            Assert.Equal(105L, Convert.ToInt64(reader.GetValue(0), CultureInfo.InvariantCulture));
            Assert.Equal(12L, Convert.ToInt64(reader.GetValue(1), CultureInfo.InvariantCulture));
        }
        finally
        {
            DeleteDatabase(databasePath);
        }
    }

    [Fact]
    public async Task ImportAsync_StopsAtFirstFailureAndReportsTheStatement()
    {
        string databasePath = TempDatabasePath();
        try
        {
            await CreateDatabaseAsync(databasePath);
            SqlScriptImportService service = CreateService(LocalSession(databasePath));

            SqlImportResult result = await service.ImportAsync(
                new SqlImportRequest
                {
                    FileName = "broken.sql",
                    Sql =
                        "CREATE TABLE \"partial\" (\"id\" INTEGER PRIMARY KEY);\n"
                        + "INSERT INTO \"missing_table\" (\"x\") VALUES (1);\n"
                        + "INSERT INTO \"partial\" (\"id\") VALUES (2);",
                    ConfirmDestructive = true
                },
                TestContext.Current.CancellationToken);

            Assert.False(result.Success);
            Assert.Equal(3, result.TotalStatements);
            Assert.Equal(1, result.ExecutedStatements);
            Assert.Equal(2, result.FailedStatementIndex);
            Assert.Contains("missing_table", result.FailedStatementPreview ?? string.Empty, StringComparison.OrdinalIgnoreCase);
            Assert.False(string.IsNullOrWhiteSpace(result.Error));

            // Statements run without a transaction, so the CREATE before the failure stays applied.
            await using var connection = new SharpCoreDBConnection(ConnectionString(databasePath));
            await connection.OpenAsync(TestContext.Current.CancellationToken);
            using var command = new SharpCoreDBCommand("SELECT COUNT(*) FROM \"partial\"", connection)
            {
                CommandTimeout = 30
            };
            await using var reader = await command.ExecuteReaderAsync(TestContext.Current.CancellationToken);
            Assert.True(await reader.ReadAsync(TestContext.Current.CancellationToken));
            Assert.Equal(0, Convert.ToInt32(reader.GetValue(0), CultureInfo.InvariantCulture));
        }
        finally
        {
            DeleteDatabase(databasePath);
        }
    }

    [Fact]
    public async Task ImportAsync_SafeMode_RequiresConfirmationForDestructiveStatements()
    {
        string databasePath = TempDatabasePath();
        try
        {
            await CreateDatabaseAsync(databasePath);
            SqlScriptImportService service = CreateService(LocalSession(databasePath) with { SafeModeEnabled = true });
            // 2.3.16 resolves quoted DDL targets as one identifier token (#778), so the drop uses the
            // same quoting as the create.
            const string Sql =
                "CREATE TABLE \"temp_drop\" (\"id\" INTEGER PRIMARY KEY);\nDROP TABLE \"temp_drop\";";

            InvalidOperationException blocked = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.ImportAsync(
                    new SqlImportRequest { FileName = "drop.sql", Sql = Sql },
                    TestContext.Current.CancellationToken));
            Assert.Contains("Safe Mode", blocked.Message, StringComparison.OrdinalIgnoreCase);

            SqlImportResult confirmed = await service.ImportAsync(
                new SqlImportRequest { FileName = "drop.sql", Sql = Sql, ConfirmDestructive = true },
                TestContext.Current.CancellationToken);
            Assert.True(confirmed.Success, confirmed.Error);
            Assert.Equal(2, confirmed.ExecutedStatements);
        }
        finally
        {
            DeleteDatabase(databasePath);
        }
    }

    [Fact]
    public async Task ImportAsync_RejectsEmptyOversizedAndTooManyStatements()
    {
        SqlScriptImportService service = CreateService(
            LocalSession(Path.Combine(Path.GetTempPath(), "scdms-import-unused")),
            options =>
            {
                options.MaxSqlImportBytes = 1024;
                options.MaxSqlImportStatements = 2;
            });

        ArgumentException commentOnly = await Assert.ThrowsAsync<ArgumentException>(() =>
            service.ImportAsync(
                new SqlImportRequest { Sql = "  -- only a comment\n " },
                TestContext.Current.CancellationToken));
        Assert.Contains("no executable statement", commentOnly.Message, StringComparison.OrdinalIgnoreCase);

        ArgumentException tooMany = await Assert.ThrowsAsync<ArgumentException>(() =>
            service.ImportAsync(
                new SqlImportRequest { Sql = "SELECT 1; SELECT 2; SELECT 3;" },
                TestContext.Current.CancellationToken));
        Assert.Contains("limit is 2", tooMany.Message, StringComparison.OrdinalIgnoreCase);

        ArgumentException oversized = await Assert.ThrowsAsync<ArgumentException>(() =>
            service.ImportAsync(
                new SqlImportRequest { Sql = "SELECT 1;\n-- " + new string('x', 2000) },
                TestContext.Current.CancellationToken));
        Assert.Contains("import limit", oversized.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task ImportAsync_WithoutSessionOrOnReadOnlyConnection_Throws()
    {
        SqlScriptImportService noSession = CreateService(session: null);
        InvalidOperationException missing = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            noSession.ImportAsync(new SqlImportRequest { Sql = "SELECT 1;" }, TestContext.Current.CancellationToken));
        Assert.Contains("No active database connection", missing.Message, StringComparison.OrdinalIgnoreCase);

        ViewerSessionState readOnly = LocalSession(Path.Combine(Path.GetTempPath(), "scdms-import-unused")) with
        {
            LocalReadOnly = true
        };
        SqlScriptImportService readOnlyService = CreateService(readOnly);
        InvalidOperationException blocked = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            readOnlyService.ImportAsync(new SqlImportRequest { Sql = "SELECT 1;" }, TestContext.Current.CancellationToken));
        Assert.Contains("read-only", blocked.Message, StringComparison.OrdinalIgnoreCase);
    }

    private static string TempDatabasePath() => Path.Combine(
        Path.GetTempPath(),
        "scdms-sql-import",
        Guid.NewGuid().ToString("N"));

    private static async Task CreateDatabaseAsync(string databasePath)
    {
        ServiceCollection services = new();
        services.AddSharpCoreDB();
        await using ServiceProvider provider = services.BuildServiceProvider();
        DatabaseFactory factory = provider.GetRequiredService<DatabaseFactory>();
        await using var database = await Task.Run(
            () => factory.CreateWithOptions(databasePath, Password, DatabaseOptions.CreateDirectoryDefault()),
            TestContext.Current.CancellationToken);
        Assert.NotNull(database);
    }

    private static async Task<long> CountPeopleAsync(string databasePath)
    {
        await using var connection = new SharpCoreDBConnection(ConnectionString(databasePath));
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        using var command = new SharpCoreDBCommand("SELECT COUNT(*) FROM \"people\"", connection)
        {
            CommandTimeout = 30
        };
        await using var reader = await command.ExecuteReaderAsync(TestContext.Current.CancellationToken);
        Assert.True(await reader.ReadAsync(TestContext.Current.CancellationToken));
        return Convert.ToInt64(reader.GetValue(0), CultureInfo.InvariantCulture);
    }

    private static string ConnectionString(string databasePath) => new SharpCoreDBConnectionStringBuilder
    {
        Path = databasePath,
        Password = Password,
        ReadOnly = true,
        Cache = "Private"
    }.ConnectionString;

    private static ViewerSessionState LocalSession(string databasePath) => new()
    {
        Name = "import-test",
        ConnectionMode = ViewerConnectionMode.Local,
        LocalDatabasePath = databasePath,
        LocalStorageMode = DatabaseStorageMode.Directory,
        Password = Password
    };

    private static SqlScriptImportService CreateService(
        ViewerSessionState? session,
        Action<ScdmsOptions>? configure = null)
    {
        var options = new ScdmsOptions { QueryTimeoutSeconds = 30 };
        configure?.Invoke(options);
        return new SqlScriptImportService(
            new StubConnectionService(session),
            new StubTransactionService(),
            Options.Create(options));
    }

    private static void DeleteDatabase(string databasePath)
    {
        try
        {
            if (Directory.Exists(databasePath))
            {
                Directory.Delete(databasePath, recursive: true);
            }
        }
        catch (IOException)
        {
            // Best-effort cleanup of the temporary database.
        }
        catch (UnauthorizedAccessException)
        {
            // Best-effort cleanup of the temporary database.
        }
    }

    private sealed class StubConnectionService(ViewerSessionState? session) : IViewerConnectionService
    {
        public ViewerSessionState? GetCurrentSession() => session;

        public string BuildLocalConnectionString(ViewerSessionState state)
        {
            ArgumentNullException.ThrowIfNull(state);
            return new SharpCoreDBConnectionStringBuilder
            {
                Path = state.LocalDatabasePath!,
                Password = state.Password,
                ReadOnly = state.LocalReadOnly,
                Cache = "Private"
            }.ConnectionString;
        }

        public Task<ViewerSessionState> ConnectAsync(ConnectionRequest request, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<RegisteredConnection> ConnectRegisteredAsync(ConnectionRequest request, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Guid? ActiveConnectionId => null;

        public IReadOnlyList<RegisteredConnection> GetConnections() => [];

        public Task<bool> ActivateConnectionAsync(Guid id, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<bool> RemoveConnectionAsync(Guid id, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<bool> SetSafeModeAsync(Guid id, bool enabled, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task DisconnectAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public string BuildServerConnectionString(ViewerSessionState state) => throw new NotSupportedException();
    }

    private sealed class StubTransactionService : IViewerTransactionService
    {
        public bool TryGetExecutionScope(out TransactionExecutionScope? scope)
        {
            scope = null;
            return false;
        }

        public ViewerTransactionState? GetActiveTransaction() => null;

        public Task<ViewerTransactionState> BeginAsync(string? startedBy = null, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task CommitAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task RollbackAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task ClearAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public bool TryGetLocalExecutionConnection(out SharpCoreDBConnection? connection)
        {
            connection = null;
            return false;
        }

        public bool TryGetServerExecutionConnection(out SharpCoreDB.Client.SharpCoreDBConnection? connection)
        {
            connection = null;
            return false;
        }
    }
}