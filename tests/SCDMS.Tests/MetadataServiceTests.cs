using Microsoft.Extensions.DependencyInjection;
using SharpCoreDB;
using Scdms.Models;
using Scdms.Services;

namespace Scdms.Tests;

/// <summary>
/// Exercises the embedded metadata route against the real engine: SharpCoreDB 2.3.9 publishes foreign
/// keys and a round-trip CREATE TABLE script (issue #574), lists views (issue #570) and persists the
/// catalog, so a CHECK constraint created in one handle still reaches a fresh metadata handle — the
/// shape SCDMS's metadata route opens per call.
/// </summary>
public sealed class MetadataServiceTests
{
    private const string Password = "metadata-test-password";

    private const string AmountColumn = "amount";

    [Fact]
    public async Task LocalMetadata_ReportsKeysForeignKeysChecksAndExactDdl()
    {
        string databasePath = CreateDatabasePath();
        try
        {
            ServiceCollection services = new();
            services.AddSharpCoreDB();
            await using ServiceProvider provider = services.BuildServiceProvider();
            DatabaseFactory factory = provider.GetRequiredService<DatabaseFactory>();

            await using (var database = await Task.Run(() => factory.CreateWithOptions(
                databasePath, Password, DatabaseOptions.CreateDirectoryDefault())))
            {
                await database.ExecuteSQLAsync(
                    "CREATE TABLE customers (id INTEGER PRIMARY KEY, name TEXT);",
                    TestContext.Current.CancellationToken);
                await database.ExecuteSQLAsync(
                    "CREATE TABLE orders (id INTEGER PRIMARY KEY, amount INTEGER CHECK (amount > 0), "
                    + "customer_id INTEGER REFERENCES customers(id));",
                    TestContext.Current.CancellationToken);
            }

            MetadataService metadata = new(new FakeConnectionService(CreateSession(databasePath)), factory);

            IReadOnlyList<string> tables = await metadata.GetTableNamesAsync(TestContext.Current.CancellationToken);
            Assert.Equal(["customers", "orders"], tables);

            IReadOnlyList<DatabaseObjectMetadata> objects =
                await metadata.GetObjectsAsync(TestContext.Current.CancellationToken);
            Assert.Equal(["customers", "orders"], objects.Select(item => item.Name));
            Assert.All(objects, item => Assert.False(item.IsView));

            TableMetadata orders = Assert.IsType<TableMetadata>(
                await metadata.GetTableMetadataAsync("orders", TestContext.Current.CancellationToken));

            Assert.Equal(DatabaseObjectKinds.Table, orders.Kind);
            Assert.False(orders.IsView);
            Assert.Equal(["id"], orders.PrimaryKeyColumns);

            TableConstraintMetadata foreignKey = Assert.Single(
                orders.Constraints,
                constraint => constraint.Kind == "FOREIGN KEY");
            Assert.Equal(["customer_id"], foreignKey.Columns);
            Assert.Equal("customers", foreignKey.ReferencedTable);
            Assert.Equal(["id"], foreignKey.ReferencedColumns);

            // SharpCoreDB 2.3.9 persists the whole constraint set, so a handle opened after the creating
            // session closed still reports the column CHECK with its expression; 2.3.8 and older dropped
            // it. This pins the engine behaviour the metadata route depends on.
            TableConstraintMetadata check = Assert.Single(
                orders.Constraints,
                constraint => constraint.Kind == "CHECK");
            Assert.Equal([AmountColumn], check.Columns);
            Assert.Contains(AmountColumn, check.Expression, StringComparison.OrdinalIgnoreCase);
            Assert.Contains(orders.Constraints, constraint => constraint.Kind == "PRIMARY KEY");
            Assert.Contains(orders.Constraints, constraint => constraint.Kind == "NOT NULL");

            // SharpCoreDB 2.3.7+ scripts the table from its own model, so the inspector must not warn.
            Assert.False(orders.DdlIsApproximate);
            Assert.Contains("CREATE TABLE", orders.Ddl, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("REFERENCES", orders.Ddl, StringComparison.OrdinalIgnoreCase);

            Assert.Null(await metadata.GetTableMetadataAsync("missing", TestContext.Current.CancellationToken));
        }
        finally
        {
            TryDeleteDirectory(databasePath);
        }
    }

    [Fact]
    public async Task LocalMetadata_ReportsGeneratedColumnsFromTheRecordedCreateTableText()
    {
        string databasePath = CreateDatabasePath();
        try
        {
            ServiceCollection services = new();
            services.AddSharpCoreDB();
            await using ServiceProvider provider = services.BuildServiceProvider();
            DatabaseFactory factory = provider.GetRequiredService<DatabaseFactory>();

            await using (var database = await Task.Run(() => factory.CreateWithOptions(
                databasePath, Password, DatabaseOptions.CreateDirectoryDefault())))
            {
                await database.ExecuteSQLAsync(
                    "CREATE TABLE items (id INTEGER PRIMARY KEY, qty INTEGER NOT NULL, price DECIMAL NOT NULL, "
                    + "total DECIMAL GENERATED ALWAYS AS (qty * price) STORED, doubled INTEGER AS (qty * 2) VIRTUAL);",
                    TestContext.Current.CancellationToken);
                await database.ExecuteSQLAsync(
                    "CREATE TABLE gadgets (id INTEGER GENERATED ALWAYS AS IDENTITY PRIMARY KEY, name TEXT);",
                    TestContext.Current.CancellationToken);
            }

            MetadataService metadata = new(new FakeConnectionService(CreateSession(databasePath)), factory);

            // 2.3.16 reports is_generated = NEVER and get_columns carries no expression; the recorded
            // CREATE TABLE text in sqlite_master is the surface the studio reads them from.
            TableMetadata items = Assert.IsType<TableMetadata>(
                await metadata.GetTableMetadataAsync("items", TestContext.Current.CancellationToken));

            TableColumnMetadata total = Assert.Single(items.Columns, column => column.Name == "total");
            Assert.True(total.IsGenerated);
            Assert.Equal("qty * price", total.GenerationExpression);
            Assert.Equal("STORED", total.GeneratedStorage);
            TableColumnMetadata doubled = Assert.Single(items.Columns, column => column.Name == "doubled");
            Assert.True(doubled.IsGenerated);
            Assert.Equal("qty * 2", doubled.GenerationExpression);
            Assert.Equal("VIRTUAL", doubled.GeneratedStorage);
            TableColumnMetadata qty = Assert.Single(items.Columns, column => column.Name == "qty");
            Assert.False(qty.IsGenerated);
            Assert.Null(qty.GenerationExpression);

            // The engine's round-trip script drops the clause, so the recorded statement is the DDL.
            Assert.False(items.DdlIsApproximate);
            Assert.Contains("GENERATED ALWAYS AS (qty * price) STORED", items.Ddl, StringComparison.Ordinal);
            Assert.Contains("AS (qty * 2) VIRTUAL", items.Ddl, StringComparison.Ordinal);

            TableMetadata gadgets = Assert.IsType<TableMetadata>(
                await metadata.GetTableMetadataAsync("gadgets", TestContext.Current.CancellationToken));
            TableColumnMetadata identity = Assert.Single(gadgets.Columns, column => column.Name == "id");
            Assert.True(identity.IsAutoIncrement);
            Assert.False(identity.IsGenerated);
        }
        finally
        {
            TryDeleteDirectory(databasePath);
        }
    }

    [Fact]
    public async Task LocalMetadata_ReportsDeclaredIndexDefinitions()
    {
        string databasePath = CreateDatabasePath();
        try
        {
            ServiceCollection services = new();
            services.AddSharpCoreDB();
            await using ServiceProvider provider = services.BuildServiceProvider();
            DatabaseFactory factory = provider.GetRequiredService<DatabaseFactory>();

            await using (var database = await Task.Run(() => factory.CreateWithOptions(
                databasePath, Password, DatabaseOptions.CreateDirectoryDefault())))
            {
                await database.ExecuteSQLAsync(
                    "CREATE TABLE invoices (id INTEGER PRIMARY KEY, customer TEXT, amount INTEGER);",
                    TestContext.Current.CancellationToken);
                await database.ExecuteSQLAsync(
                    "CREATE INDEX ix_invoices_customer ON invoices (customer, amount);",
                    TestContext.Current.CancellationToken);
                await database.ExecuteSQLAsync(
                    "CREATE UNIQUE INDEX ux_invoices_amount ON invoices (amount);",
                    TestContext.Current.CancellationToken);
            }

            MetadataService metadata = new(new FakeConnectionService(CreateSession(databasePath)), factory);

            TableMetadata invoices = Assert.IsType<TableMetadata>(
                await metadata.GetTableMetadataAsync("invoices", TestContext.Current.CancellationToken));

            // SharpCoreDB 2.3.9 persists the declared definitions, and the metadata route reads them through
            // information_schema.indexes — a second handle, so this is the reopened-database shape.
            TableIndexMetadata composite = Assert.Single(
                invoices.IndexDefinitions,
                index => index.Name == "ix_invoices_customer");
            Assert.Equal(["customer", AmountColumn], composite.Columns);
            Assert.False(composite.IsUnique);
            Assert.False(string.IsNullOrWhiteSpace(composite.Type));

            TableIndexMetadata unique = Assert.Single(
                invoices.IndexDefinitions,
                index => index.Name == "ux_invoices_amount");
            Assert.Equal([AmountColumn], unique.Columns);
            Assert.True(unique.IsUnique);

            Assert.Contains("ix_invoices_customer", invoices.Indexes);
        }
        finally
        {
            TryDeleteDirectory(databasePath);
        }
    }

    [Fact]
    public async Task LocalMetadata_ReportsQuotedCreateIndexWithBareNamesInDirectoryMode()
    {
        string databasePath = CreateDatabasePath();
        try
        {
            ServiceCollection services = new();
            services.AddSharpCoreDB();
            await using ServiceProvider provider = services.BuildServiceProvider();
            DatabaseFactory factory = provider.GetRequiredService<DatabaseFactory>();

            await using (var database = await Task.Run(() => factory.CreateWithOptions(
                databasePath, Password, DatabaseOptions.CreateDirectoryDefault())))
            {
                await database.ExecuteSQLAsync(
                    "CREATE TABLE \"invoices\" (\"id\" INTEGER PRIMARY KEY, \"customer\" TEXT, \"amount\" INTEGER);",
                    TestContext.Current.CancellationToken);
                await database.ExecuteSQLAsync(
                    "CREATE INDEX \"ix_invoices_customer\" ON \"invoices\" (\"customer\", \"amount\");",
                    TestContext.Current.CancellationToken);
                await database.ExecuteSQLAsync(
                    "CREATE UNIQUE INDEX \"ux_invoices_amount\" ON \"invoices\" (\"amount\");",
                    TestContext.Current.CancellationToken);
            }

            MetadataService metadata = new(new FakeConnectionService(CreateSession(databasePath)), factory);

            TableMetadata invoices = Assert.IsType<TableMetadata>(
                await metadata.GetTableMetadataAsync("invoices", TestContext.Current.CancellationToken));

            // The quoted CREATE INDEX is exactly what the ANSI export and the table designer emit.
            // SharpCoreDB 2.3.15 and older catalogued that statement with its quotes in directory mode
            // (2.3.16 strips them, #778; single-file always reported bare names), so the metadata route
            // unquotes the reported name and columns: the catalog never shows quotes and the SQL export
            // keeps the index on either engine line.
            TableIndexMetadata composite = Assert.Single(
                invoices.IndexDefinitions,
                index => index.Name == "ix_invoices_customer");
            Assert.Equal(["customer", AmountColumn], composite.Columns);
            Assert.False(composite.IsUnique);

            TableIndexMetadata unique = Assert.Single(
                invoices.IndexDefinitions,
                index => index.Name == "ux_invoices_amount");
            Assert.Equal([AmountColumn], unique.Columns);
            Assert.True(unique.IsUnique);
        }
        finally
        {
            TryDeleteDirectory(databasePath);
        }
    }

    [Fact]
    public async Task LocalMetadata_ReportsTheMaterializedFlagOfAView()
    {
        string databasePath = CreateDatabasePath();
        try
        {
            ServiceCollection services = new();
            services.AddSharpCoreDB();
            await using ServiceProvider provider = services.BuildServiceProvider();
            DatabaseFactory factory = provider.GetRequiredService<DatabaseFactory>();

            await using (var database = await Task.Run(() => factory.CreateWithOptions(
                databasePath, Password, DatabaseOptions.CreateDirectoryDefault())))
            {
                await database.ExecuteSQLAsync(
                    "CREATE TABLE earners (id INTEGER PRIMARY KEY, amount INTEGER);",
                    TestContext.Current.CancellationToken);
                await database.ExecuteSQLAsync(
                    "CREATE VIEW plain_earners AS SELECT id FROM earners;",
                    TestContext.Current.CancellationToken);
                await database.ExecuteSQLAsync(
                    "CREATE MATERIALIZED VIEW all_earners AS SELECT id FROM earners;",
                    TestContext.Current.CancellationToken);
            }

            // The metadata route opens its own handle, so this also proves the flag comes back from the
            // persisted catalogue (SharpCoreDB 2.3.9) instead of the session that created the view.
            MetadataService metadata = new(new FakeConnectionService(CreateSession(databasePath)), factory);

            TableMetadata materialized = Assert.IsType<TableMetadata>(
                await metadata.GetTableMetadataAsync("all_earners", TestContext.Current.CancellationToken));
            Assert.True(materialized.IsView);
            Assert.True(materialized.IsMaterialized);

            TableMetadata plain = Assert.IsType<TableMetadata>(
                await metadata.GetTableMetadataAsync("plain_earners", TestContext.Current.CancellationToken));
            Assert.True(plain.IsView);
            Assert.False(plain.IsMaterialized);
        }
        finally
        {
            TryDeleteDirectory(databasePath);
        }
    }

    [Fact]
    public async Task LocalMetadata_ReportsStoredProceduresWithParametersAndScript()
    {
        string databasePath = CreateDatabasePath();
        try
        {
            ServiceCollection services = new();
            services.AddSharpCoreDB();
            await using ServiceProvider provider = services.BuildServiceProvider();
            DatabaseFactory factory = provider.GetRequiredService<DatabaseFactory>();

            await using (var database = await Task.Run(() => factory.CreateWithOptions(
                databasePath, Password, DatabaseOptions.CreateDirectoryDefault())))
            {
                await database.ExecuteSQLAsync(
                    "CREATE TABLE seeds (id INTEGER PRIMARY KEY, name TEXT);",
                    TestContext.Current.CancellationToken);
                await database.ExecuteSQLAsync(
                    "CREATE PROCEDURE seed_gadgets @id INTEGER, @created INTEGER OUT "
                    + "BEGIN INSERT INTO seeds (id, name) VALUES (@id, 'seeded'); END;",
                    TestContext.Current.CancellationToken);
            }

            // A second handle: SharpCoreDB 2.3.9 persists the registry, so the procedure is not a
            // property of the creating session (issue #658 exposes it to metadata consumers).
            MetadataService metadata = new(new FakeConnectionService(CreateSession(databasePath)), factory);

            IReadOnlyList<ProcedureMetadata> procedures =
                await metadata.GetProceduresAsync(TestContext.Current.CancellationToken);
            ProcedureMetadata procedure = Assert.Single(procedures);

            Assert.Equal("seed_gadgets", procedure.Name);
            Assert.Equal(2, procedure.Parameters.Count);
            Assert.Equal("@id", procedure.Parameters[0].Name);
            Assert.Equal("INTEGER", procedure.Parameters[0].TypeName);
            Assert.Equal("IN", procedure.Parameters[0].Mode);
            Assert.Equal("@created", procedure.Parameters[1].Name);
            Assert.Equal("OUT", procedure.Parameters[1].Mode);
            Assert.Contains("INSERT INTO seeds", procedure.Body, StringComparison.OrdinalIgnoreCase);
            Assert.StartsWith("CREATE PROCEDURE seed_gadgets ", procedure.Ddl, StringComparison.Ordinal);
            Assert.False(procedure.DdlIsApproximate);

            IReadOnlyList<DatabaseObjectMetadata> objects =
                await metadata.GetObjectsAsync(TestContext.Current.CancellationToken);
            DatabaseObjectMetadata catalogEntry = Assert.Single(objects, item => item.Name == "seed_gadgets");
            Assert.Equal(DatabaseObjectKinds.Procedure, catalogEntry.Kind);

            Assert.NotNull(await metadata.GetProcedureAsync("SEED_GADGETS", TestContext.Current.CancellationToken));
            Assert.Null(await metadata.GetProcedureAsync("missing", TestContext.Current.CancellationToken));
        }
        finally
        {
            TryDeleteDirectory(databasePath);
        }
    }

    private static string CreateDatabasePath()
    {
        string path = Path.Combine(Path.GetTempPath(), "scdms-metadata", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }

    private static ViewerSessionState CreateSession(string databasePath) => new()
    {
        Name = "metadata-test",
        ConnectionMode = ViewerConnectionMode.Local,
        LocalDatabasePath = databasePath,
        LocalStorageMode = DatabaseStorageMode.Directory,
        LocalReadOnly = false,
        Password = Password
    };

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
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

    private sealed class FakeConnectionService(ViewerSessionState session) : IViewerConnectionService
    {
        public Guid? ActiveConnectionId => null;

        public ViewerSessionState? GetCurrentSession() => session;

        public Task<ViewerSessionState> ConnectAsync(ConnectionRequest request, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<RegisteredConnection> ConnectRegisteredAsync(
            ConnectionRequest request,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public IReadOnlyList<RegisteredConnection> GetConnections() => [];

        public Task<bool> ActivateConnectionAsync(Guid id, CancellationToken cancellationToken = default) =>
            Task.FromResult(false);

        public Task<bool> RemoveConnectionAsync(Guid id, CancellationToken cancellationToken = default) =>
            Task.FromResult(false);

        public Task<bool> SetSafeModeAsync(Guid id, bool enabled, CancellationToken cancellationToken = default) =>
            Task.FromResult(false);

        public Task DisconnectAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

        public string BuildLocalConnectionString(ViewerSessionState session) => string.Empty;

        public string BuildServerConnectionString(ViewerSessionState session) => string.Empty;
    }
}
