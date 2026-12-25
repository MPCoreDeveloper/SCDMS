using Scdms.Models;
using Scdms.Services;

namespace Scdms.Tests;

public sealed class TableDesignerServiceTests
{
    [Fact]
    public async Task PreviewAsync_BuildsCreateTableAndIndexesInTheEngineShape()
    {
        FakeQueryService queryService = new();
        TableDesignerService service = CreateService(queryService);

        TableDesignPreview preview = await service.PreviewAsync(
            new TableDesignRequest
            {
                TableName = "orders",
                Columns =
                [
                    new TableDesignColumn { Name = "id", DataType = "INTEGER", IsNullable = false, IsAutoIncrement = true },
                    new TableDesignColumn { Name = "customer_id", DataType = "INTEGER", IsNullable = false },
                    new TableDesignColumn { Name = "status", DataType = "TEXT", IsNullable = false, Default = "'new'", Check = "length(\"status\") > 0" },
                    new TableDesignColumn { Name = "email", DataType = "TEXT", IsNullable = true, IsUnique = true },
                    new TableDesignColumn { Name = "total", DataType = "DECIMAL", IsNullable = true, Default = "0" }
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
            TestContext.Current.CancellationToken);

        Assert.True(preview.IsValid, string.Join(" | ", preview.Errors));
        Assert.Empty(preview.Errors);
        Assert.Equal(3, preview.Statements.Count);
        Assert.Equal(
            "CREATE TABLE \"orders\" (\n"
            + "    \"id\" INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,\n"
            + "    \"customer_id\" INTEGER NOT NULL,\n"
            + "    \"status\" TEXT NOT NULL DEFAULT 'new' CHECK (length(\"status\") > 0),\n"
            + "    \"email\" TEXT,\n"
            + "    \"total\" DECIMAL DEFAULT 0,\n"
            + "    UNIQUE (\"email\"),\n"
            + "    FOREIGN KEY (\"customer_id\") REFERENCES \"customers\"(\"id\") ON DELETE CASCADE\n"
            + ");\n"
            + "CREATE INDEX \"ix_orders_customer\" ON \"orders\" (\"customer_id\");\n"
            + "CREATE UNIQUE INDEX \"ux_orders_email\" ON \"orders\" (\"email\");",
            preview.Sql);
        Assert.Null(queryService.LastRequest);
    }

    [Fact]
    public async Task PreviewAsync_WritesACompositePrimaryKeyAsATableConstraint()
    {
        TableDesignerService service = CreateService(new FakeQueryService());

        TableDesignPreview preview = await service.PreviewAsync(
            new TableDesignRequest
            {
                TableName = "memberships",
                Columns =
                [
                    new TableDesignColumn { Name = "tenant_id", DataType = "INTEGER" },
                    new TableDesignColumn { Name = "user_id", DataType = "INTEGER" },
                    new TableDesignColumn { Name = "role", DataType = "TEXT", IsNullable = false }
                ],
                PrimaryKeyColumns = ["tenant_id", "user_id"]
            },
            TestContext.Current.CancellationToken);

        Assert.True(preview.IsValid, string.Join(" | ", preview.Errors));
        Assert.Equal(
            "CREATE TABLE \"memberships\" (\n"
            + "    \"tenant_id\" INTEGER NOT NULL,\n"
            + "    \"user_id\" INTEGER NOT NULL,\n"
            + "    \"role\" TEXT NOT NULL,\n"
            + "    PRIMARY KEY (\"tenant_id\", \"user_id\")\n"
            + ");",
            preview.Sql);
    }

    [Fact]
    public async Task PreviewAsync_SkipsBlankEditorRowsAndNeedsAtLeastOneColumn()
    {
        TableDesignerService service = CreateService(new FakeQueryService());

        TableDesignPreview preview = await service.PreviewAsync(
            new TableDesignRequest
            {
                TableName = "notes",
                Columns =
                [
                    new TableDesignColumn { Name = "id", DataType = "INTEGER", IsNullable = false },
                    new TableDesignColumn()
                ],
                ForeignKeys = [new TableDesignForeignKey()],
                Indexes = [new TableDesignIndex()]
            },
            TestContext.Current.CancellationToken);
        Assert.True(preview.IsValid, string.Join(" | ", preview.Errors));
        Assert.Equal("CREATE TABLE \"notes\" (\n    \"id\" INTEGER NOT NULL\n);", preview.Sql);

        TableDesignPreview empty = await service.PreviewAsync(
            new TableDesignRequest
            {
                TableName = "notes",
                Columns = [new TableDesignColumn()]
            },
            TestContext.Current.CancellationToken);
        Assert.False(empty.IsValid);
        Assert.Contains(empty.Errors, error => error.Contains("Add at least one column", StringComparison.OrdinalIgnoreCase));
        Assert.Equal(string.Empty, empty.Sql);
    }

    [Fact]
    public async Task PreviewAsync_ReportsIdentifierAndColumnErrors()
    {
        TableDesignerService service = CreateService(new FakeQueryService());

        TableDesignPreview missingName = await service.PreviewAsync(
            new TableDesignRequest
            {
                TableName = " ",
                Columns = [new TableDesignColumn { Name = "id", DataType = "INTEGER" }]
            },
            TestContext.Current.CancellationToken);
        Assert.Contains(missingName.Errors, error => error.Contains("Table name is required", StringComparison.Ordinal));

        TableDesignPreview existing = await service.PreviewAsync(
            new TableDesignRequest
            {
                TableName = "customers",
                Columns = [new TableDesignColumn { Name = "id", DataType = "INTEGER" }]
            },
            TestContext.Current.CancellationToken);
        Assert.Contains(existing.Errors, error => error.Contains("already exists", StringComparison.OrdinalIgnoreCase));

        TableDesignPreview problems = await service.PreviewAsync(
            new TableDesignRequest
            {
                TableName = "gadgets",
                Columns =
                [
                    new TableDesignColumn { Name = "code", DataType = "TEXT" },
                    new TableDesignColumn { Name = "CODE", DataType = "TEXT" },
                    new TableDesignColumn { Name = "shape", DataType = "GEOMETRY" },
                    new TableDesignColumn { Name = "_rowid", DataType = "INTEGER" },
                    new TableDesignColumn { Name = "amount", DataType = "DECIMAL", IsAutoIncrement = true },
                    new TableDesignColumn { Name = "", IsUnique = true }
                ],
                PrimaryKeyColumns = ["ghost"]
            },
            TestContext.Current.CancellationToken);

        Assert.Contains(problems.Errors, error => error.Contains("declared more than once", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(problems.Errors, error => error.Contains("unsupported type 'GEOMETRY'", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(problems.Errors, error => error.Contains("'_rowid'", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(problems.Errors, error => error.Contains("cannot be AUTOINCREMENT", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(problems.Errors, error => error.Contains("Column 6 name is required", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(problems.Errors, error => error.Contains("Primary-key column 'ghost'", StringComparison.OrdinalIgnoreCase));
        Assert.False(problems.IsValid);
    }

    [Fact]
    public async Task PreviewAsync_ValidatesForeignKeysAgainstLiveMetadata()
    {
        TableDesignerService service = CreateService(new FakeQueryService());
        static TableDesignRequest Request(IReadOnlyList<TableDesignForeignKey> foreignKeys) => new()
        {
            TableName = "orders",
            Columns =
            [
                new TableDesignColumn { Name = "id", DataType = "INTEGER", IsNullable = false },
                new TableDesignColumn { Name = "customer_id", DataType = "INTEGER", IsNullable = false }
            ],
            PrimaryKeyColumns = ["id"],
            ForeignKeys = foreignKeys
        };

        TableDesignPreview valid = await service.PreviewAsync(
            Request(
            [
                new TableDesignForeignKey
                {
                    Column = "CUSTOMER_ID",
                    ReferencedTable = "CUSTOMERS",
                    ReferencedColumn = "ID",
                    OnDelete = "set_null",
                    OnUpdate = "RESTRICT"
                }
            ]),
            TestContext.Current.CancellationToken);
        Assert.True(valid.IsValid, string.Join(" | ", valid.Errors));
        Assert.Contains(
            "FOREIGN KEY (\"customer_id\") REFERENCES \"customers\"(\"id\") ON DELETE SET NULL ON UPDATE RESTRICT",
            valid.Sql,
            StringComparison.Ordinal);

        TableDesignPreview broken = await service.PreviewAsync(
            Request(
            [
                new TableDesignForeignKey { Column = "missing", ReferencedTable = "customers" },
                new TableDesignForeignKey { Column = "customer_id", ReferencedTable = "v_orders" },
                new TableDesignForeignKey { Column = "customer_id", ReferencedTable = "missing_table" },
                new TableDesignForeignKey { Column = "customer_id", ReferencedTable = "customers", ReferencedColumn = "ghost" },
                new TableDesignForeignKey { Column = "customer_id", ReferencedTable = "customers", OnDelete = "SET DEFAULT" },
                new TableDesignForeignKey { Column = "", ReferencedTable = "customers" }
            ]),
            TestContext.Current.CancellationToken);
        Assert.Contains(broken.Errors, error => error.Contains("Foreign key column 'missing' is not one of the columns", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(broken.Errors, error => error.Contains("'v_orders', which is a view", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(broken.Errors, error => error.Contains("table 'missing_table', which does not exist", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(broken.Errors, error => error.Contains("column 'ghost'", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(broken.Errors, error => error.Contains("unsupported ON DELETE action 'SET DEFAULT'", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(broken.Errors, error => error.Contains("Foreign key 6 needs a column", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task PreviewAsync_ValidatesIndexesAndSqlFragments()
    {
        TableDesignerService service = CreateService(new FakeQueryService());
        static TableDesignRequest Request(
            IReadOnlyList<TableDesignIndex> indexes,
            string? defaultValue = null,
            string? check = null) => new()
        {
            TableName = "orders",
            Columns =
            [
                new TableDesignColumn { Name = "id", DataType = "INTEGER", IsNullable = false },
                new TableDesignColumn { Name = "code", DataType = "TEXT", Default = defaultValue, Check = check }
            ],
            PrimaryKeyColumns = ["id"],
            Indexes = indexes
        };

        TableDesignPreview badIndexes = await service.PreviewAsync(
            Request(
            [
                new TableDesignIndex { Name = "ix_orders_code", Columns = ["code"] },
                new TableDesignIndex { Name = "IX_ORDERS_CODE", Columns = ["code"] },
                new TableDesignIndex { Name = "customers", Columns = ["code"] },
                new TableDesignIndex { Name = "orders", Columns = ["code"] },
                new TableDesignIndex { Name = "ix_missing", Columns = ["ghost"] },
                new TableDesignIndex { Name = "ix_dupe_cols", Columns = ["code", "code"] },
                new TableDesignIndex { Name = "ix_empty", Columns = [] },
                new TableDesignIndex { Name = "", Columns = ["code"] }
            ]),
            TestContext.Current.CancellationToken);
        Assert.Contains(badIndexes.Errors, error => error.Contains("Index 'IX_ORDERS_CODE' is declared more than once", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(badIndexes.Errors, error => error.Contains("An object named 'customers' already exists", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(badIndexes.Errors, error => error.Contains("Index 'orders' has the same name as its table", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(badIndexes.Errors, error => error.Contains("Index 'ix_missing' references column 'ghost'", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(badIndexes.Errors, error => error.Contains("lists column 'code' more than once", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(badIndexes.Errors, error => error.Contains("Index 'ix_empty' needs at least one column", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(badIndexes.Errors, error => error.Contains("Index 8 name is required", StringComparison.OrdinalIgnoreCase));

        TableDesignPreview unbalanced = await service.PreviewAsync(
            Request([], check: "length(code > 0"),
            TestContext.Current.CancellationToken);
        Assert.Contains(unbalanced.Errors, error => error.Contains("unbalanced parentheses", StringComparison.OrdinalIgnoreCase));

        TableDesignPreview unterminated = await service.PreviewAsync(
            Request([], check: "code = 'new"),
            TestContext.Current.CancellationToken);
        Assert.Contains(unterminated.Errors, error => error.Contains("unterminated string literal", StringComparison.OrdinalIgnoreCase));

        TableDesignPreview separator = await service.PreviewAsync(
            Request([], defaultValue: "'x'; DROP TABLE orders"),
            TestContext.Current.CancellationToken);
        Assert.Contains(separator.Errors, error => error.Contains("statement separator", StringComparison.OrdinalIgnoreCase));

        TableDesignPreview comment = await service.PreviewAsync(
            Request([], defaultValue: "'x' -- trailing"),
            TestContext.Current.CancellationToken);
        Assert.Contains(comment.Errors, error => error.Contains("SQL comment", StringComparison.OrdinalIgnoreCase));

        TableDesignPreview quotedDefault = await service.PreviewAsync(
            Request([], defaultValue: "'it''s fine'", check: "length(code) > 0"),
            TestContext.Current.CancellationToken);
        Assert.True(quotedDefault.IsValid, string.Join(" | ", quotedDefault.Errors));
        Assert.Contains("DEFAULT 'it''s fine' CHECK (length(code) > 0)", quotedDefault.Sql, StringComparison.Ordinal);
    }

    [Fact]
    public async Task PreviewAsync_WritesGeneratedColumnsWithTheirStorage()
    {
        TableDesignerService service = CreateService(new FakeQueryService());

        TableDesignPreview preview = await service.PreviewAsync(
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
            TestContext.Current.CancellationToken);

        Assert.True(preview.IsValid, string.Join(" | ", preview.Errors));
        Assert.Equal(
            "CREATE TABLE \"line_items\" (\n"
            + "    \"id\" INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,\n"
            + "    \"qty\" INTEGER NOT NULL,\n"
            + "    \"price\" INTEGER NOT NULL,\n"
            + "    \"total\" INTEGER GENERATED ALWAYS AS (qty * price) STORED,\n"
            + "    \"doubled\" INTEGER GENERATED ALWAYS AS (qty * 2) VIRTUAL\n"
            + ");",
            preview.Sql);
    }

    [Fact]
    public async Task PreviewAsync_RejectsGeneratedColumnsThatBreakTheEngineRules()
    {
        TableDesignerService service = CreateService(new FakeQueryService());

        TableDesignPreview preview = await service.PreviewAsync(
            new TableDesignRequest
            {
                TableName = "bad_items",
                Columns =
                [
                    new TableDesignColumn { Name = "id", DataType = "INTEGER", GeneratedExpression = "qty * 2" },
                    new TableDesignColumn { Name = "qty", DataType = "INTEGER", IsUnique = true, GeneratedExpression = "id + 1", Default = "0", Check = "qty > 0" },
                    new TableDesignColumn { Name = "flag", DataType = "INTEGER", IsAutoIncrement = true, GeneratedExpression = "id + 1", GeneratedStorage = "MAGIC" },
                    new TableDesignColumn { Name = "evil", DataType = "INTEGER", GeneratedExpression = "qty * 2; DROP TABLE bad_items" }
                ],
                PrimaryKeyColumns = ["id"]
            },
            TestContext.Current.CancellationToken);

        Assert.False(preview.IsValid);
        Assert.Contains(preview.Errors, error => error.Contains("Primary-key column 'id' is generated", StringComparison.Ordinal));
        Assert.Contains(preview.Errors, error => error.Contains("UNIQUE", StringComparison.Ordinal));
        Assert.Contains(preview.Errors, error => error.Contains("DEFAULT", StringComparison.Ordinal));
        Assert.Contains(preview.Errors, error => error.Contains("column CHECK", StringComparison.Ordinal));
        Assert.Contains(preview.Errors, error => error.Contains("AUTOINCREMENT", StringComparison.Ordinal));
        Assert.Contains(preview.Errors, error => error.Contains("STORED or VIRTUAL", StringComparison.Ordinal));
        Assert.Contains(preview.Errors, error => error.Contains("Column 'evil' generation expression", StringComparison.Ordinal));
    }

    [Fact]
    public async Task PreviewAsync_WritesIdentityColumnsWithGenerationStartAndStep()
    {
        TableDesignerService service = CreateService(new FakeQueryService());

        TableDesignPreview preview = await service.PreviewAsync(
            new TableDesignRequest
            {
                TableName = "gadgets",
                Columns =
                [
                    new TableDesignColumn
                    {
                        Name = "id",
                        DataType = "INTEGER",
                        IsNullable = false,
                        IsAutoIncrement = true,
                        IdentityGeneration = "ALWAYS",
                        IdentityStart = 100,
                        IdentityIncrement = 5
                    },
                    new TableDesignColumn { Name = "name", DataType = "TEXT" }
                ],
                PrimaryKeyColumns = ["id"]
            },
            TestContext.Current.CancellationToken);

        Assert.True(preview.IsValid, string.Join(" | ", preview.Errors));
        Assert.Equal(
            "CREATE TABLE \"gadgets\" (\n"
            + "    \"id\" INTEGER NOT NULL PRIMARY KEY GENERATED ALWAYS AS IDENTITY (START WITH 100 INCREMENT BY 5),\n"
            + "    \"name\" TEXT\n"
            + ");",
            preview.Sql);
    }

    [Fact]
    public async Task PreviewAsync_RejectsInvalidIdentityOptions()
    {
        TableDesignerService service = CreateService(new FakeQueryService());

        TableDesignPreview preview = await service.PreviewAsync(
            new TableDesignRequest
            {
                TableName = "bad_gadgets",
                Columns =
                [
                    new TableDesignColumn
                    {
                        Name = "id",
                        DataType = "INTEGER",
                        IsAutoIncrement = true,
                        IdentityGeneration = "SOMETIMES",
                        IdentityIncrement = 0
                    },
                    new TableDesignColumn { Name = "other", DataType = "INTEGER", IdentityGeneration = "ALWAYS" },
                    new TableDesignColumn { Name = "third", DataType = "INTEGER", IdentityStart = 10 }
                ],
                PrimaryKeyColumns = ["id"]
            },
            TestContext.Current.CancellationToken);

        Assert.False(preview.IsValid);
        Assert.Contains(preview.Errors, error => error.Contains("ALWAYS or BY DEFAULT", StringComparison.Ordinal));
        Assert.Contains(preview.Errors, error => error.Contains("identity increment cannot be 0", StringComparison.Ordinal));
        Assert.Contains(preview.Errors, error => error.Contains("not marked auto-increment", StringComparison.Ordinal));
        Assert.Contains(preview.Errors, error => error.Contains("without GENERATED ... AS IDENTITY", StringComparison.Ordinal));
    }

    [Fact]
    public async Task CreateAsync_RunsTheGeneratedScriptThroughTheQueryService()
    {
        FakeQueryService queryService = new()
        {
            ResultFactory = _ => new QueryExecutionResult
            {
                Columns = [],
                Rows = [],
                StatementCount = 2,
                ExecutionTimeMs = 14,
                Summary = "ok"
            }
        };
        TableDesignerService service = CreateService(queryService);
        TableDesignRequest request = new()
        {
            TableName = "orders",
            Columns = [new TableDesignColumn { Name = "id", DataType = "INTEGER", IsNullable = false, IsAutoIncrement = true }],
            PrimaryKeyColumns = ["id"],
            Indexes = [new TableDesignIndex { Name = "ix_orders_id", Columns = ["id"] }]
        };

        TableDesignOutcome outcome = await service.CreateAsync(request, TestContext.Current.CancellationToken);

        Assert.True(outcome.Success, outcome.Error);
        Assert.Equal("orders", outcome.TableName);
        Assert.Equal(2, outcome.ExecutedStatements);
        Assert.Equal(14, outcome.DurationMs);
        Assert.Equal(
            "CREATE TABLE \"orders\" (\n    \"id\" INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT\n);\n"
            + "CREATE INDEX \"ix_orders_id\" ON \"orders\" (\"id\");",
            queryService.LastRequest?.Sql);
        Assert.False(queryService.LastRequest?.ConfirmDestructive);
    }

    [Fact]
    public async Task CreateAsync_ReturnsValidationAndEngineFailuresWithoutThrowing()
    {
        FakeQueryService queryService = new();
        TableDesignerService service = CreateService(queryService);

        TableDesignOutcome invalid = await service.CreateAsync(
            new TableDesignRequest
            {
                TableName = "customers",
                Columns = [new TableDesignColumn { Name = "id", DataType = "INTEGER" }]
            },
            TestContext.Current.CancellationToken);
        Assert.False(invalid.Success);
        Assert.Contains(invalid.Errors, error => error.Contains("already exists", StringComparison.OrdinalIgnoreCase));
        Assert.Contains("already exists", invalid.Error ?? string.Empty, StringComparison.OrdinalIgnoreCase);
        Assert.Null(queryService.LastRequest);

        FakeQueryService failingQuery = new()
        {
            ResultFactory = _ => throw new ArgumentException("CHECK expression not supported")
        };
        TableDesignerService failingService = CreateService(failingQuery);
        TableDesignOutcome engineFailure = await failingService.CreateAsync(
            new TableDesignRequest
            {
                TableName = "gadgets",
                Columns = [new TableDesignColumn { Name = "id", DataType = "INTEGER" }]
            },
            TestContext.Current.CancellationToken);
        Assert.False(engineFailure.Success);
        Assert.Contains("CHECK expression not supported", engineFailure.Error ?? string.Empty, StringComparison.OrdinalIgnoreCase);
    }

    private static TableDesignerService CreateService(FakeQueryService queryService) =>
        new(new FakeMetadataService(), queryService);

    private sealed class FakeQueryService : IViewerQueryService
    {
        public QueryExecutionRequest? LastRequest { get; private set; }

        public Func<QueryExecutionRequest, QueryExecutionResult>? ResultFactory { get; init; }

        public Task<QueryExecutionResult> ExecuteAsync(
            QueryExecutionRequest request,
            CancellationToken cancellationToken = default)
        {
            LastRequest = request;
            return Task.FromResult(ResultFactory?.Invoke(request) ?? new QueryExecutionResult
            {
                Columns = [],
                Rows = [],
                StatementCount = 2,
                Summary = "ok"
            });
        }
    }

    private sealed class FakeMetadataService : IMetadataService
    {
        public Task<IReadOnlyList<string>> GetTableNamesAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<string>>(["customers"]);

        public Task<IReadOnlyList<DatabaseObjectMetadata>> GetObjectsAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<DatabaseObjectMetadata>>(
            [
                new DatabaseObjectMetadata { Name = "customers" },
                new DatabaseObjectMetadata { Name = "v_orders", Kind = DatabaseObjectKinds.View },
                new DatabaseObjectMetadata { Name = "p_maintenance", Kind = DatabaseObjectKinds.Procedure }
            ]);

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
            CancellationToken cancellationToken = default)
        {
            if (string.Equals(tableName, "customers", StringComparison.OrdinalIgnoreCase))
            {
                return Task.FromResult<TableMetadata?>(new TableMetadata
                {
                    Name = "customers",
                    PrimaryKeyColumns = ["id"],
                    Columns =
                    [
                        new TableColumnMetadata { Name = "id", DataType = "INTEGER", IsNullable = false },
                        new TableColumnMetadata { Name = "email", DataType = "TEXT" }
                    ]
                });
            }

            if (string.Equals(tableName, "v_orders", StringComparison.OrdinalIgnoreCase))
            {
                return Task.FromResult<TableMetadata?>(new TableMetadata
                {
                    Name = "v_orders",
                    Kind = DatabaseObjectKinds.View
                });
            }

            return Task.FromResult<TableMetadata?>(null);
        }
    }
}