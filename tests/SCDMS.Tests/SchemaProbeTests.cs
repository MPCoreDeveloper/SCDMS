using Microsoft.Extensions.DependencyInjection;
using SharpCoreDB;
using SharpCoreDB.DataStructures;
using SharpCoreDB.Interfaces;
using Scdms.Models;
using Scdms.Services;

namespace Scdms.Tests;

public sealed class SchemaProbeTests
{
    [Fact]
    public async Task LocalSelect_SupportsPagingQuotedSortingAndKeyMetadata()
    {
        string databasePath = Path.Combine(
            Path.GetTempPath(),
            "scdms-schema-probe",
            Guid.NewGuid().ToString("N"));
        try
        {
            ServiceCollection services = new();
            services.AddSharpCoreDB();
            await using ServiceProvider provider = services.BuildServiceProvider();
            DatabaseFactory factory = provider.GetRequiredService<DatabaseFactory>();
            await using var database = await Task.Run(
                () => factory.CreateWithOptions(
                    databasePath,
                    "schema-probe-password",
                    DatabaseOptions.CreateDirectoryDefault()));

            await database.ExecuteSQLAsync("CREATE TABLE people (id INTEGER PRIMARY KEY, name TEXT, note TEXT);", TestContext.Current.CancellationToken);
            await database.ExecuteSQLAsync("INSERT INTO people (id, name, note) VALUES (1, 'Ada', NULL);", TestContext.Current.CancellationToken);
            await database.ExecuteSQLAsync("INSERT INTO people (id, name, note) VALUES (2, 'Grace', 'navy');", TestContext.Current.CancellationToken);
            await database.ExecuteSQLAsync("INSERT INTO people (id, name, note) VALUES (3, 'Linus', 'kernel');", TestContext.Current.CancellationToken);
            await database.ExecuteSQLAsync("CREATE TABLE notes (body TEXT);", TestContext.Current.CancellationToken);

            var rows = database.ExecuteQuery(
                "SELECT \"id\", \"name\", \"note\" FROM \"people\" ORDER BY \"id\" ASC LIMIT 2",
                []);
            var descendingQuoted = database.ExecuteQuery(
                "SELECT \"id\", \"name\", \"note\" FROM \"people\" ORDER BY \"id\" DESC LIMIT 2",
                []);
            var descendingUnquoted = database.ExecuteQuery(
                "SELECT \"id\", \"name\", \"note\" FROM \"people\" ORDER BY id DESC LIMIT 2",
                []);
            var page = database.ExecuteQuery(
                "SELECT \"id\", \"name\" FROM \"people\" ORDER BY \"id\" ASC LIMIT 2 OFFSET 1",
                []);

            Assert.Equal(2, rows.Count);
            Assert.Equal("1", rows[0]["id"]?.ToString());
            Assert.Equal("Ada", rows[0]["name"]?.ToString());
            Assert.Equal("navy", rows[1]["note"]?.ToString());
            Assert.Equal(["3", "2"], descendingQuoted.Select(row => row["id"]?.ToString()));
            Assert.Equal(["3", "2"], descendingUnquoted.Select(row => row["id"]?.ToString()));
            Assert.Equal(["2", "3"], page.Select(row => row["id"]?.ToString()));

            // A bare OFFSET must be rejected instead of silently returning page 1.
            Exception offsetError = Assert.ThrowsAny<Exception>(() =>
                database.ExecuteQuery(
                    "SELECT \"id\" FROM \"people\" ORDER BY \"id\" ASC OFFSET 1",
                    []));
            Assert.Contains("OFFSET", offsetError.Message, StringComparison.OrdinalIgnoreCase);

            var pragma = database.ExecuteQuery("PRAGMA table_info('people')", []);
            Assert.Equal(3, pragma.Count);
            Assert.Equal("id", pragma[0]["name"]?.ToString());
            Assert.Equal("1", pragma[0]["pk"]?.ToString());

            var metadataProvider = Assert.IsAssignableFrom<IMetadataProvider>(database);
            var people = Assert.Single(
                metadataProvider.GetTables(),
                table => string.Equals(table.Name, "people", StringComparison.OrdinalIgnoreCase));
            Assert.Equal(["id"], people.PrimaryKeyColumns);
            Assert.Null(people.RowIdColumn);

            var idColumn = Assert.Single(
                metadataProvider.GetColumns("people"),
                column => string.Equals(column.Name, "id", StringComparison.OrdinalIgnoreCase));
            Assert.True(idColumn.IsPrimaryKey);
            Assert.False(idColumn.IsNullable);

            var notes = Assert.Single(
                metadataProvider.GetTables(),
                table => string.Equals(table.Name, "notes", StringComparison.OrdinalIgnoreCase));
            Assert.Equal("_rowid", notes.RowIdColumn);
        }
        finally
        {
            TryDeleteDirectory(databasePath);
        }
    }

    [Fact]
    public async Task LocalSelect_SupportsParameterizedFiltersAndOffsetPaging()
    {
        string databasePath = Path.Combine(
            Path.GetTempPath(),
            "scdms-schema-probe",
            Guid.NewGuid().ToString("N"));
        try
        {
            ServiceCollection services = new();
            services.AddSharpCoreDB();
            await using ServiceProvider provider = services.BuildServiceProvider();
            DatabaseFactory factory = provider.GetRequiredService<DatabaseFactory>();
            await using var database = await Task.Run(
                () => factory.CreateWithOptions(
                    databasePath,
                    "schema-probe-password",
                    DatabaseOptions.CreateDirectoryDefault()));

            CancellationToken cancellationToken = TestContext.Current.CancellationToken;
            await database.ExecuteSQLAsync(
                "CREATE TABLE people (id INTEGER PRIMARY KEY, name TEXT, note TEXT);",
                cancellationToken);
            await database.ExecuteSQLAsync(
                "INSERT INTO people (id, name, note) VALUES (1, 'Ada', NULL);",
                cancellationToken);
            await database.ExecuteSQLAsync(
                "INSERT INTO people (id, name, note) VALUES (2, 'Grace', 'navy');",
                cancellationToken);
            await database.ExecuteSQLAsync(
                "INSERT INTO people (id, name, note) VALUES (3, 'Linus', 'kernel');",
                cancellationToken);
            await database.ExecuteSQLAsync(
                "INSERT INTO people (id, name, note) VALUES (4, '100% sure', NULL);",
                cancellationToken);
            await database.ExecuteSQLAsync(
                "INSERT INTO people (id, name, note) VALUES (5, '1000', NULL);",
                cancellationToken);

            // The exact SQL the table preview builds: a bound LIKE pattern plus ESCAPE, where ~, % and _
            // in the user value are literal characters.
            var contains = database.ExecuteQuery(
                "SELECT \"id\" FROM \"people\" WHERE \"name\" LIKE @f0 ESCAPE '~' ORDER BY \"id\" ASC LIMIT 11",
                new Dictionary<string, object?> { ["@f0"] = "%a%" });
            Assert.Equal(["1", "2"], contains.Select(row => row["id"]?.ToString()));

            var escaped = database.ExecuteQuery(
                "SELECT \"id\" FROM \"people\" WHERE \"name\" LIKE @f0 ESCAPE '~' ORDER BY \"id\" ASC LIMIT 11",
                new Dictionary<string, object?> { ["@f0"] = "%100~%%" });
            Assert.Equal(["4"], escaped.Select(row => row["id"]?.ToString()));

            // A typed comparison parameter and LIMIT/OFFSET skip a page and return the next one.
            var paged = database.ExecuteQuery(
                "SELECT \"id\" FROM \"people\" WHERE \"id\" >= @f0 ORDER BY \"id\" ASC LIMIT 2 OFFSET 1",
                new Dictionary<string, object?> { ["@f0"] = 2L });
            Assert.Equal(["3", "4"], paged.Select(row => row["id"]?.ToString()));

            var nulls = database.ExecuteQuery(
                "SELECT \"id\" FROM \"people\" WHERE \"note\" IS NULL ORDER BY \"id\" ASC LIMIT 11",
                []);
            Assert.Equal(["1", "4", "5"], nulls.Select(row => row["id"]?.ToString()));
        }
        finally
        {
            TryDeleteDirectory(databasePath);
        }
    }

    [Fact]
    public async Task LocalDesignerDdl_RoundTripsConstraintsThroughTheEngine()
    {
        string databasePath = Path.Combine(
            Path.GetTempPath(),
            "scdms-schema-probe",
            Guid.NewGuid().ToString("N"));
        try
        {
            ServiceCollection services = new();
            services.AddSharpCoreDB();
            await using ServiceProvider provider = services.BuildServiceProvider();
            DatabaseFactory factory = provider.GetRequiredService<DatabaseFactory>();
            await using var database = await Task.Run(
                () => factory.CreateWithOptions(
                    databasePath,
                    "schema-probe-password",
                    DatabaseOptions.CreateDirectoryDefault()));

            CancellationToken cancellationToken = TestContext.Current.CancellationToken;
            await database.ExecuteSQLAsync(
                "CREATE TABLE customers (id INTEGER PRIMARY KEY, name TEXT NOT NULL);",
                cancellationToken);

            var designer = new TableDesignerService(new DesignerMetadata(), new CapturingQueryService());
            TableDesignPreview preview = await designer.PreviewAsync(
                new TableDesignRequest
                {
                    TableName = "orders",
                    Columns =
                    [
                        new TableDesignColumn { Name = "id", DataType = "INTEGER", IsNullable = false, IsAutoIncrement = true },
                        new TableDesignColumn { Name = "customer_id", DataType = "INTEGER", IsNullable = false },
                        new TableDesignColumn { Name = "status", DataType = "TEXT", IsNullable = false, Default = "'new'", Check = "length(\"status\") > 0" },
                        new TableDesignColumn { Name = "email", DataType = "TEXT", IsUnique = true },
                        new TableDesignColumn { Name = "total", DataType = "DECIMAL", Default = "0" }
                    ],
                    PrimaryKeyColumns = ["id"],
                    ForeignKeys =
                    [
                        new TableDesignForeignKey { Column = "customer_id", ReferencedTable = "customers", ReferencedColumn = "id", OnDelete = "CASCADE" }
                    ],
                    Indexes =
                    [
                        new TableDesignIndex { Name = "ix_orders_customer", Columns = ["customer_id"] },
                        new TableDesignIndex { Name = "ux_orders_email", Columns = ["email"], IsUnique = true }
                    ]
                },
                cancellationToken);
            Assert.True(preview.IsValid, string.Join(" | ", preview.Errors));

            foreach (string statement in preview.Statements)
            {
                await database.ExecuteSQLAsync(statement, cancellationToken);
            }

            IMetadataProvider metadata = Assert.IsAssignableFrom<IMetadataProvider>(database);
            var orders = Assert.Single(
                metadata.GetTables(),
                table => string.Equals(table.Name, "orders", StringComparison.OrdinalIgnoreCase));
            Assert.Equal(["id"], orders.PrimaryKeyColumns);

            var columns = metadata.GetColumns("orders");
            var idColumn = Assert.Single(columns, column => column.Name == "id");
            Assert.True(idColumn.IsPrimaryKey);
            Assert.True(idColumn.IsAutoIncrement);
            Assert.False(idColumn.IsNullable);
            var statusColumn = Assert.Single(columns, column => column.Name == "status");
            Assert.False(statusColumn.IsNullable);
            Assert.Equal("new", statusColumn.DefaultValue?.ToString());
            var emailColumn = Assert.Single(columns, column => column.Name == "email");
            Assert.True(emailColumn.IsNullable);

            var constraints = metadata.GetConstraints("orders");
            var foreignKey = Assert.Single(constraints, constraint => constraint.Kind == ConstraintKind.ForeignKey);
            Assert.Equal(["customer_id"], foreignKey.Columns);
            Assert.Equal("customers", foreignKey.ReferencedTable);
            Assert.Equal("id", foreignKey.ReferencedColumn);
            Assert.Equal("CASCADE", foreignKey.OnDelete);
            var check = Assert.Single(constraints, constraint => constraint.Kind == ConstraintKind.Check);
            Assert.Contains("length", check.Expression ?? string.Empty, StringComparison.OrdinalIgnoreCase);
            Assert.Contains(
                constraints,
                constraint => constraint.Kind == ConstraintKind.Unique
                    && constraint.Columns.Count == 1
                    && constraint.Columns[0] == "email");

            string? script = metadata.GetCreateTableScript("orders");
            Assert.NotNull(script);
            Assert.Contains("PRIMARY KEY", script, StringComparison.Ordinal);
            Assert.Contains("AUTOINCREMENT", script, StringComparison.Ordinal);
            Assert.Contains("UNIQUE (email)", script, StringComparison.Ordinal);
            Assert.Contains("FOREIGN KEY (customer_id) REFERENCES customers(id) ON DELETE CASCADE", script, StringComparison.Ordinal);
            Assert.Contains("DEFAULT 'new'", script, StringComparison.Ordinal);

            // 2.3.16 enforces the declared foreign key on INSERT (SQLite parity), so the referenced
            // customer has to exist first.
            await database.ExecuteSQLAsync(
                "INSERT INTO customers (id, name) VALUES (1, 'Ada');",
                cancellationToken);
            await database.ExecuteSQLAsync(
                "INSERT INTO orders (customer_id, status, email) VALUES (1, 'new', 'a@example.com');",
                cancellationToken);
            var rows = database.ExecuteQuery("SELECT id, status FROM orders", []);
            var row = Assert.Single(rows);
            Assert.Equal("new", row["status"]?.ToString());
        }
        finally
        {
            TryDeleteDirectory(databasePath);
        }
    }

    [Fact]
    public async Task LocalDesignerDdl_ScriptsGeneratedColumnsThatTheEngineEvaluates()
    {
        string databasePath = Path.Combine(
            Path.GetTempPath(),
            "scdms-schema-probe",
            Guid.NewGuid().ToString("N"));
        try
        {
            ServiceCollection services = new();
            services.AddSharpCoreDB();
            await using ServiceProvider provider = services.BuildServiceProvider();
            DatabaseFactory factory = provider.GetRequiredService<DatabaseFactory>();
            await using var database = await Task.Run(
                () => factory.CreateWithOptions(
                    databasePath,
                    "schema-probe-password",
                    DatabaseOptions.CreateDirectoryDefault()));

            CancellationToken cancellationToken = TestContext.Current.CancellationToken;
            var designer = new TableDesignerService(new DesignerMetadata(), new CapturingQueryService());
            TableDesignPreview preview = await designer.PreviewAsync(
                new TableDesignRequest
                {
                    TableName = "line_items",
                    Columns =
                    [
                        new TableDesignColumn { Name = "id", DataType = "INTEGER", IsNullable = false, IsAutoIncrement = true },
                        new TableDesignColumn { Name = "qty", DataType = "INTEGER", IsNullable = false },
                        new TableDesignColumn { Name = "price", DataType = "INTEGER", IsNullable = false },
                        new TableDesignColumn { Name = "total", DataType = "INTEGER", GeneratedExpression = "qty * price", GeneratedStorage = "STORED" },
                        new TableDesignColumn { Name = "doubled", DataType = "INTEGER", GeneratedExpression = "qty * 2" }
                    ],
                    PrimaryKeyColumns = ["id"]
                },
                cancellationToken);
            Assert.True(preview.IsValid, string.Join(" | ", preview.Errors));

            foreach (string statement in preview.Statements)
            {
                await database.ExecuteSQLAsync(statement, cancellationToken);
            }

            await database.ExecuteSQLAsync(
                "INSERT INTO \"line_items\" (\"qty\", \"price\") VALUES (3, 4);",
                cancellationToken);
            var row = Assert.Single(database.ExecuteQuery("SELECT \"qty\", \"price\", \"total\", \"doubled\" FROM \"line_items\"", []));
            Assert.Equal("12", row["total"]?.ToString());
            Assert.Equal("6", row["doubled"]?.ToString());

            // The designer's statement is the recorded CREATE TABLE text, so the generated clauses
            // survive on the table and the parsed metadata side of the studio.
            var masterRow = Assert.Single(
                database.ExecuteQuery("SELECT sql FROM sqlite_master WHERE type = 'table' AND name = 'line_items'", []));
            string createSql = masterRow.Values.FirstOrDefault()?.ToString() ?? string.Empty;
            Assert.Contains("GENERATED ALWAYS AS (qty * price) STORED", createSql, StringComparison.Ordinal);
            Assert.Contains("GENERATED ALWAYS AS (qty * 2) VIRTUAL", createSql, StringComparison.Ordinal);
        }
        finally
        {
            TryDeleteDirectory(databasePath);
        }
    }

    private sealed class CapturingQueryService : IViewerQueryService
    {
        public Task<QueryExecutionResult> ExecuteAsync(
            QueryExecutionRequest request,
            CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("The engine probe executes the preview statements directly.");
    }

    private sealed class DesignerMetadata : IMetadataService
    {
        public Task<IReadOnlyList<string>> GetTableNamesAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<string>>(["customers"]);

        public Task<IReadOnlyList<DatabaseObjectMetadata>> GetObjectsAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<DatabaseObjectMetadata>>(
                [new DatabaseObjectMetadata { Name = "customers" }]);

        public Task<IReadOnlyList<ProcedureMetadata>> GetProceduresAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<ProcedureMetadata>>([]);

        public Task<ProcedureMetadata?> GetProcedureAsync(
            string procedureName,
            CancellationToken cancellationToken = default) => Task.FromResult<ProcedureMetadata?>(null);

        public Task<IReadOnlyList<string>> GetSchemasAsync(CancellationToken cancellationToken = default) =>

            Task.FromResult<IReadOnlyList<string>>(["public"]);


        public Task<IReadOnlyList<SequenceMetadata>> GetSequencesAsync(
            CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<SequenceMetadata>>([]);

        public Task<TableMetadata?> GetTableMetadataAsync(
            string tableName,
            CancellationToken cancellationToken = default) =>
            Task.FromResult<TableMetadata?>(
                string.Equals(tableName, "customers", StringComparison.OrdinalIgnoreCase)
                    ? new TableMetadata
                    {
                        Name = "customers",
                        PrimaryKeyColumns = ["id"],
                        Columns =
                        [
                            new TableColumnMetadata { Name = "id", DataType = "INTEGER", IsNullable = false },
                            new TableColumnMetadata { Name = "name", DataType = "TEXT", IsNullable = false }
                        ]
                    }
                    : null);
    }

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
}
