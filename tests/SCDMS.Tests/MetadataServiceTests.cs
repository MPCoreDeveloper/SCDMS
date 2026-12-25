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
    public async Task LocalMetadata_ReportsGeneratedAndIdentityColumnsFromTheEngine()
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

            // SharpCoreDB 2.3.17 reports computed columns on ColumnInfo (IsGenerated, GenerationExpression,
            // GeneratedStorage); 2.3.16 reported is_generated = NEVER and had no expression anywhere but the
            // recorded CREATE TABLE text, which stays the fallback for an older engine.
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

            // 2.3.17 keeps the GENERATED ALWAYS AS clause in the engine's round-trip script (issue #874),
            // so the engine's own script is the DDL again (2.3.16 dropped it and needed the recorded text).
            Assert.False(items.DdlIsApproximate);
            Assert.Contains("GENERATED ALWAYS AS (qty * price) STORED", items.Ddl, StringComparison.Ordinal);
            Assert.Contains("GENERATED ALWAYS AS (qty * 2) VIRTUAL", items.Ddl, StringComparison.Ordinal);

            TableMetadata gadgets = Assert.IsType<TableMetadata>(
                await metadata.GetTableMetadataAsync("gadgets", TestContext.Current.CancellationToken));
            TableColumnMetadata identity = Assert.Single(gadgets.Columns, column => column.Name == "id");
            Assert.True(identity.IsAutoIncrement);
            Assert.False(identity.IsGenerated);
            Assert.True(identity.IsIdentity);
            Assert.Equal("ALWAYS", identity.IdentityGeneration);
            Assert.Equal(1, identity.IdentityStart);
            Assert.Equal(1, identity.IdentityIncrement);
            Assert.Contains("GENERATED ALWAYS AS IDENTITY", gadgets.Ddl, StringComparison.Ordinal);
        }
        finally
        {
            TryDeleteDirectory(databasePath);
        }
    }

    [Fact]
    public async Task LocalMetadata_ReportsSequencesAndDeclaredConstraintNames()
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
                    "CREATE SEQUENCE order_seq START WITH 10 INCREMENT BY 5;",
                    TestContext.Current.CancellationToken);
                await database.ExecuteSQLAsync(
                    "CREATE TABLE lines (id INTEGER CONSTRAINT pk_lines PRIMARY KEY, "
                    + "code TEXT CONSTRAINT uq_lines_code UNIQUE, amount INTEGER, "
                    + "CONSTRAINT ck_amount CHECK (amount >= 0));",
                    TestContext.Current.CancellationToken);
                _ = database.ExecuteQuery("SELECT NEXT VALUE FOR order_seq", []);
            }

            // A second handle: SharpCoreDB 2.3.17 persists a sequence's definition and current value on
            // both storage layouts (issue #874).
            MetadataService metadata = new(new FakeConnectionService(CreateSession(databasePath)), factory);

            IReadOnlyList<SequenceMetadata> sequences =
                await metadata.GetSequencesAsync(TestContext.Current.CancellationToken);
            SequenceMetadata sequence = Assert.Single(sequences);
            Assert.Equal("order_seq", sequence.Name);
            Assert.Equal("public", sequence.Schema);
            Assert.Equal("order_seq", sequence.LocalName);
            Assert.Equal(10, sequence.StartWith);
            Assert.Equal(5, sequence.IncrementBy);
            Assert.Equal(10, sequence.CurrentValue);

            TableMetadata lines = Assert.IsType<TableMetadata>(
                await metadata.GetTableMetadataAsync("lines", TestContext.Current.CancellationToken));
            TableConstraintMetadata primaryKey = Assert.Single(
                lines.Constraints,
                constraint => constraint.Kind == "PRIMARY KEY");
            Assert.Equal("pk_lines", primaryKey.Name);
            TableConstraintMetadata unique = Assert.Single(
                lines.Constraints,
                constraint => constraint.Kind == "UNIQUE"
                    && constraint.Columns.Contains("code", StringComparer.OrdinalIgnoreCase));
            Assert.Equal("uq_lines_code", unique.Name);
            TableConstraintMetadata check = Assert.Single(
                lines.Constraints,
                constraint => constraint.Kind == "CHECK");
            Assert.Equal("ck_amount", check.Name);
        }
        finally
        {
            TryDeleteDirectory(databasePath);
        }
    }

    [Fact]
    public async Task LocalMetadata_ReportsSchemasObjectsAndIdentityOptions()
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
                await database.ExecuteSQLAsync("CREATE SCHEMA sales;", TestContext.Current.CancellationToken);
                await database.ExecuteSQLAsync(
                    "CREATE TABLE sales.orders (id INTEGER PRIMARY KEY, amount INTEGER);",
                    TestContext.Current.CancellationToken);
                await database.ExecuteSQLAsync(
                    "CREATE SEQUENCE sales.order_seq START WITH 3 INCREMENT BY 2;",
                    TestContext.Current.CancellationToken);
                await database.ExecuteSQLAsync(
                    "CREATE TABLE gadgets (id INTEGER GENERATED ALWAYS AS IDENTITY (START WITH 100 INCREMENT BY 5) PRIMARY KEY, name TEXT);",
                    TestContext.Current.CancellationToken);
            }

            MetadataService metadata = new(new FakeConnectionService(CreateSession(databasePath)), factory);

            // SharpCoreDB 2.3.17 lists created and implied schemas (issue #874); built-ins stay.
            IReadOnlyList<string> schemas = await metadata.GetSchemasAsync(TestContext.Current.CancellationToken);
            Assert.Contains("public", schemas, StringComparer.OrdinalIgnoreCase);
            Assert.Contains("sales", schemas, StringComparer.OrdinalIgnoreCase);
            Assert.Contains("information_schema", schemas, StringComparer.OrdinalIgnoreCase);
            Assert.True(schemas.Count == schemas.Distinct(StringComparer.OrdinalIgnoreCase).Count());

            // The object list carries a sequence beside tables, views and procedures.
            IReadOnlyList<DatabaseObjectMetadata> objects =
                await metadata.GetObjectsAsync(TestContext.Current.CancellationToken);
            DatabaseObjectMetadata sequenceObject = Assert.Single(
                objects,
                item => item.Kind == DatabaseObjectKinds.Sequence && item.Name == "sales.order_seq");
            Assert.Equal("sales", sequenceObject.Schema);
            Assert.Equal("order_seq", sequenceObject.LocalName);

            IReadOnlyList<SequenceMetadata> sequences =
                await metadata.GetSequencesAsync(TestContext.Current.CancellationToken);
            SequenceMetadata salesSequence = Assert.Single(sequences, item => item.Name == "sales.order_seq");
            Assert.Equal("sales", salesSequence.Schema);
            Assert.Equal("order_seq", salesSequence.LocalName);
            Assert.Equal(3, salesSequence.StartWith);
            Assert.Equal(2, salesSequence.IncrementBy);
            Assert.Null(salesSequence.CurrentValue);

            TableMetadata orders = Assert.IsType<TableMetadata>(
                await metadata.GetTableMetadataAsync("sales.orders", TestContext.Current.CancellationToken));
            Assert.Equal("sales.orders", orders.Name);
            Assert.Equal("sales", orders.Schema);
            Assert.Equal("orders", orders.LocalName);
            Assert.False(orders.DdlIsApproximate);
            Assert.Contains("CREATE TABLE sales.orders", orders.Ddl, StringComparison.OrdinalIgnoreCase);

            TableMetadata gadgets = Assert.IsType<TableMetadata>(
                await metadata.GetTableMetadataAsync("gadgets", TestContext.Current.CancellationToken));
            TableColumnMetadata identity = Assert.Single(gadgets.Columns, column => column.Name == "id");
            Assert.True(identity.IsIdentity);
            Assert.Equal("ALWAYS", identity.IdentityGeneration);
            Assert.Equal(100, identity.IdentityStart);
            Assert.Equal(5, identity.IdentityIncrement);
            Assert.Contains(
                "GENERATED ALWAYS AS IDENTITY (START WITH 100 INCREMENT BY 5)",
                gadgets.Ddl,
                StringComparison.Ordinal);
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
