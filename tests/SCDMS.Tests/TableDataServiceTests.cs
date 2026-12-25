using System.Text.Json;
using Microsoft.Extensions.Options;
using Scdms.Models;
using Scdms.Services;

namespace Scdms.Tests;

public sealed class TableDataServiceTests
{
    [Fact]
    public async Task GetPageAsync_ValidatesAndQuotesSortAndReturnsBoundedPreview()
    {
        FakeQueryService queryService = new()
        {
            ResultFactory = _ => new QueryExecutionResult
            {
                Columns = ["id", "name"],
                Rows =
                [
                    Row("2", "Grace"), // NOSONAR(S1192): test-only fixture
                    Row("3", "Linus"),
                    Row("4", "Margaret")
                ],
                ExecutionTimeMs = 12,
                Summary = "ok"
            }
        };
        TableDataService service = CreateService(queryService);

        TableDataPage? page = await service.GetPageAsync(
            " people ",
            limit: 2,
            orderBy: "NAME",
            descending: true,
            TestContext.Current.CancellationToken);

        Assert.NotNull(page);
        Assert.Equal("people", page.Table); // NOSONAR(S1192): test-only fixture
        Assert.Equal(
            "SELECT \"id\", \"name\" FROM \"people\" ORDER BY \"name\" DESC LIMIT 3",
            queryService.LastRequest?.Sql);
        Assert.Equal(["id", "name"], page.Columns.Select(column => column.Name));
        Assert.Equal(2, page.Rows.Count);
        Assert.Equal("Grace", page.Rows[0][1]);
        Assert.Equal(2, page.Limit);
        Assert.Equal("name", page.OrderBy);
        Assert.True(page.Descending);
        Assert.True(page.HasMore);
        Assert.Equal(12, page.DurationMs);
        Assert.True(page.EditingSupported);
        Assert.Null(page.EditingReason);
        Assert.Equal(["id"], page.IdentityColumns);
        Assert.Equal(2, page.RowKeys.Count);
        Assert.Equal(["2", "3"], page.RowKeys.Select(key => key["id"]));
        Assert.False(page.Columns[0].IsEditable);
        Assert.True(page.Columns[1].IsEditable);
    }

    [Fact]
    public async Task GetPageAsync_MarksGeneratedColumnsReadOnly()
    {
        FakeQueryService queryService = new()
        {
            ResultFactory = _ => new QueryExecutionResult
            {
                Columns = ["id", "qty", "total"],
                Rows = [Row("1", "2", "10")],
                Summary = "ok"
            }
        };
        TableDataService service = CreateService(queryService);

        TableDataPage page = Assert.IsType<TableDataPage>(await service.GetPageAsync(
            "computed",
            limit: 100,
            orderBy: null,
            descending: false,
            TestContext.Current.CancellationToken));

        // The computed column is still read for display; only editing it is refused, because
        // SharpCoreDB 2.3.17 rejects an INSERT or UPDATE that writes a computed column.
        Assert.Equal(
            "SELECT \"id\", \"qty\", \"total\" FROM \"computed\" ORDER BY \"id\" ASC LIMIT 101",
            queryService.LastRequest?.Sql);
        TableDataColumn total = Assert.Single(page.Columns, column => column.Name == "total");
        Assert.True(total.IsGenerated);
        Assert.False(total.IsEditable);
        TableDataColumn qty = Assert.Single(page.Columns, column => column.Name == "qty");
        Assert.False(qty.IsGenerated);
        Assert.True(qty.IsEditable);
    }

    [Fact]
    public async Task GetPageAsync_DefaultsToFirstVisibleColumnAndClampsLimit()
    {
        FakeQueryService queryService = new()
        {
            ResultFactory = _ => new QueryExecutionResult
            {
                Columns = ["id", "name"],
                Rows = [.. Enumerable.Range(1, 201).Select(index => Row(index.ToString(), $"row {index}"))],
                Summary = "ok"
            }
        };
        TableDataService service = CreateService(queryService);

        TableDataPage page = Assert.IsType<TableDataPage>(await service.GetPageAsync(
            "people",
            limit: 99_999,
            orderBy: null,
            descending: false,
            TestContext.Current.CancellationToken));

        Assert.Equal(
            "SELECT \"id\", \"name\" FROM \"people\" ORDER BY \"id\" ASC LIMIT 201",
            queryService.LastRequest?.Sql);
        Assert.Equal(TableDataService.MaxPreviewRows, page.Limit);
        Assert.Equal(TableDataService.MaxPreviewRows, page.Rows.Count);
        Assert.Equal("id", page.OrderBy);
        Assert.True(page.HasMore);
    }

    [Fact]
    public async Task GetPageAsync_RespectsConfiguredResultRowLimit()
    {
        FakeQueryService queryService = new();
        TableDataService service = CreateService(queryService, resultRowLimit: 50);

        TableDataPage page = Assert.IsType<TableDataPage>(await service.GetPageAsync(
            "people",
            limit: 200,
            orderBy: null,
            descending: false,
            TestContext.Current.CancellationToken));

        Assert.Equal(50, page.Limit);
        Assert.Equal(
            "SELECT \"id\", \"name\" FROM \"people\" ORDER BY \"id\" ASC LIMIT 51",
            queryService.LastRequest?.Sql);
    }

    [Fact]
    public async Task GetPageAsync_ReturnsNullForUnknownTableAndRejectsUnsafeSort()
    {
        TableDataService service = CreateService(new FakeQueryService());

        Assert.Null(await service.GetPageAsync(
            "missing",
            limit: 100,
            orderBy: null,
            descending: false,
            TestContext.Current.CancellationToken));

        ArgumentException exception = await Assert.ThrowsAsync<ArgumentException>(() =>
            service.GetPageAsync(
                "people",
                limit: 100,
                orderBy: "name\" DESC; DROP TABLE people; --",
                descending: false,
                TestContext.Current.CancellationToken));
        Assert.Contains("not part", exception.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task GetPageAsync_QuotesDescendingSortForNonPlainColumn()
    {
        FakeQueryService queryService = new();
        TableDataService service = CreateService(queryService);

        TableDataPage page = Assert.IsType<TableDataPage>(await service.GetPageAsync(
            "quoted", // NOSONAR(S1192): test-only fixture
            limit: 10,
            orderBy: "full name", // NOSONAR(S1192): test-only fixture
            descending: true,
            TestContext.Current.CancellationToken));

        Assert.Equal(
            "SELECT \"full name\" FROM \"quoted\" ORDER BY \"full name\" DESC LIMIT 11",
            queryService.LastRequest?.Sql);
        Assert.Equal("full name", page.OrderBy);
        Assert.True(page.Descending);

        _ = await service.GetPageAsync(
            "quoted",
            limit: 10,
            orderBy: "full name",
            descending: false,
            TestContext.Current.CancellationToken);
        Assert.Equal(
            "SELECT \"full name\" FROM \"quoted\" ORDER BY \"full name\" ASC LIMIT 11",
            queryService.LastRequest?.Sql);
    }

    [Fact]
    public async Task GetPageAsync_AllowsLeadingUnderscoreAndQuotesEscapedIdentifiers()
    {
        FakeQueryService queryService = new();
        TableDataService service = CreateService(queryService);

        TableDataPage underscored = Assert.IsType<TableDataPage>(await service.GetPageAsync(
            "underscore",
            limit: 10,
            orderBy: "_id",
            descending: true,
            TestContext.Current.CancellationToken));
        Assert.Equal("_id", underscored.OrderBy);
        Assert.Equal(
            "SELECT \"_id\" FROM \"underscore\" ORDER BY \"_id\" DESC LIMIT 11",
            queryService.LastRequest?.Sql);

        _ = await service.GetPageAsync(
            "weird",
            limit: 10,
            orderBy: "a\"b",
            descending: false,
            TestContext.Current.CancellationToken);
        Assert.Equal(
            "SELECT \"a\"\"b\" FROM \"weird\" ORDER BY \"a\"\"b\" ASC LIMIT 11",
            queryService.LastRequest?.Sql);
    }

    [Fact]
    public async Task GetPageAsync_RejectsBlankTableName()
    {
        TableDataService service = CreateService(new FakeQueryService());

        await Assert.ThrowsAsync<ArgumentException>(() =>
            service.GetPageAsync(
                " ",
                limit: 10,
                orderBy: null,
                descending: false,
                TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task GetPageAsync_TreatsZeroLimitAsDefaultAndStaysReadOnly()
    {
        FakeQueryService queryService = new();
        TableDataService service = CreateService(queryService);

        _ = await service.GetPageAsync(
            "people",
            limit: 0,
            orderBy: null,
            descending: false,
            TestContext.Current.CancellationToken);

        Assert.Equal(
            "SELECT \"id\", \"name\" FROM \"people\" ORDER BY \"id\" ASC LIMIT 101",
            queryService.LastRequest?.Sql);
        Assert.False(queryService.LastRequest?.ConfirmDestructive);
    }

    [Fact]
    public async Task GetPageAsync_ExactlyPageLimitRowsHasNoMore()
    {
        FakeQueryService queryService = new()
        {
            ResultFactory = _ => new QueryExecutionResult
            {
                Columns = ["id", "name"],
                Rows = [Row("1", "Ada"), Row("2", "Grace")],
                Summary = "ok"
            }
        };
        TableDataService service = CreateService(queryService);

        TableDataPage page = Assert.IsType<TableDataPage>(await service.GetPageAsync(
            "people",
            limit: 2,
            orderBy: null,
            descending: false,
            TestContext.Current.CancellationToken));

        Assert.False(page.HasMore);
    }

    [Fact]
    public async Task GetPageAsync_RejectsTablesWithoutVisibleColumns()
    {
        TableDataService service = CreateService(new FakeQueryService());

        ArgumentException exception = await Assert.ThrowsAsync<ArgumentException>(() =>
            service.GetPageAsync(
                "hidden",
                limit: 10,
                orderBy: null,
                descending: false,
                TestContext.Current.CancellationToken));
        Assert.Contains("visible", exception.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task GetPageAsync_ReportsEngineTruncationAsMoreRows()
    {
        FakeQueryService queryService = new()
        {
            ResultFactory = _ => new QueryExecutionResult
            {
                Columns = ["id", "name"],
                Rows = [Row("1", "Ada"), Row("2", "Grace")],
                Truncated = true,
                Summary = "truncated"
            }
        };
        TableDataService service = CreateService(queryService);

        TableDataPage page = Assert.IsType<TableDataPage>(await service.GetPageAsync(
            "people",
            limit: 100,
            orderBy: "id",
            descending: false,
            TestContext.Current.CancellationToken));

        Assert.True(page.HasMore);
        Assert.True(page.Truncated);
    }

    [Fact]
    public async Task GetPageAsync_UsesRowIdWhenTableHasNoPrimaryKey()
    {
        FakeQueryService queryService = new()
        {
            ResultFactory = _ => new QueryExecutionResult
            {
                Columns = ["body", "_rowid"], // NOSONAR(S1192): test-only fixture
                Rows = [Row("first note", "row-1")],
                Summary = "ok"
            }
        };
        TableDataService service = CreateService(queryService);

        TableDataPage page = Assert.IsType<TableDataPage>(await service.GetPageAsync(
            "notes",
            limit: 10,
            orderBy: null,
            descending: false,
            TestContext.Current.CancellationToken));

        Assert.Equal(
            "SELECT \"body\", \"_rowid\" FROM \"notes\" ORDER BY \"_rowid\" ASC LIMIT 11",
            queryService.LastRequest?.Sql);
        Assert.Equal(["_rowid"], page.IdentityColumns);
        Assert.Equal("row-1", page.RowKeys[0]["_rowid"]);
        Assert.Equal("_rowid", page.OrderBy);
        Assert.True(page.EditingSupported);
    }

    [Fact]
    public async Task GetPageAsync_ReportsEditingReasonsForServerReadOnlyAndKeylessTables()
    {
        FakeQueryService queryService = new();
        ViewerSessionState serverSession = LocalSession() with
        {
            ConnectionMode = ViewerConnectionMode.Server,
            ServerHost = "db.example.com",
            ServerDatabase = "catalog"
        };
        TableDataService serverService = CreateService(queryService, session: serverSession);
        TableDataPage serverPage = Assert.IsType<TableDataPage>(await serverService.GetPageAsync(
            "people",
            limit: 10,
            orderBy: null,
            descending: false,
            TestContext.Current.CancellationToken));
        Assert.True(serverPage.EditingSupported);
        Assert.Null(serverPage.EditingReason);

        ViewerSessionState readOnlySession = LocalSession() with { LocalReadOnly = true };
        TableDataService readOnlyService = CreateService(queryService, session: readOnlySession);
        TableDataPage readOnlyPage = Assert.IsType<TableDataPage>(await readOnlyService.GetPageAsync(
            "people",
            limit: 10,
            orderBy: null,
            descending: false,
            TestContext.Current.CancellationToken));
        Assert.False(readOnlyPage.EditingSupported);
        Assert.Contains("read-only", readOnlyPage.EditingReason ?? string.Empty, StringComparison.OrdinalIgnoreCase);

        TableDataService keylessService = CreateService(queryService);
        TableDataPage keylessPage = Assert.IsType<TableDataPage>(await keylessService.GetPageAsync(
            "no-key",
            limit: 10,
            orderBy: null,
            descending: false,
            TestContext.Current.CancellationToken));
        Assert.False(keylessPage.EditingSupported);
        Assert.Contains("no primary key", keylessPage.EditingReason ?? string.Empty, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task GetPageAsync_AppendsOffsetAndBindsFiltersAsParameters()
    {
        FakeQueryService queryService = new();
        TableDataService service = CreateService(queryService);

        TableDataPage page = Assert.IsType<TableDataPage>(await service.GetPageAsync(
            "people",
            limit: 2,
            orderBy: null,
            descending: false,
            offset: 20,
            filters:
            [
                new TableDataFilter { Column = "name", Operator = "contains", Value = "gr%_~" },
                new TableDataFilter { Column = "id", Operator = "gte", Value = "5" }
            ],
            TestContext.Current.CancellationToken));

        Assert.Equal(
            "SELECT \"id\", \"name\" FROM \"people\" WHERE \"name\" LIKE @f0 ESCAPE '~' AND \"id\" >= @f1 ORDER BY \"id\" ASC LIMIT 3 OFFSET 20",
            queryService.LastRequest?.Sql);
        Assert.False(string.IsNullOrEmpty(queryService.LastRequest?.ParametersJson));

        using JsonDocument parameters = JsonDocument.Parse(queryService.LastRequest!.ParametersJson);
        Assert.Equal("%gr~%~_~~%", parameters.RootElement.GetProperty("@f0").GetString());
        Assert.Equal(5, parameters.RootElement.GetProperty("@f1").GetInt64());
        Assert.Equal(20, page.Offset);
        Assert.Collection(
            page.Filters,
            filter =>
            {
                Assert.Equal("name", filter.Column);
                Assert.Equal("contains", filter.Operator);
                Assert.Equal("gr%_~", filter.Value);
            },
            filter =>
            {
                Assert.Equal("id", filter.Column);
                Assert.Equal("gte", filter.Operator);
                Assert.Equal("5", filter.Value);
            });
    }

    [Fact]
    public async Task GetPageAsync_NormalizesOperatorsAndSupportsNullChecks()
    {
        FakeQueryService queryService = new();
        TableDataService service = CreateService(queryService);

        TableDataPage page = Assert.IsType<TableDataPage>(await service.GetPageAsync(
            "people",
            limit: 10,
            orderBy: null,
            descending: false,
            offset: -5,
            filters:
            [
                new TableDataFilter { Column = " NAME ", Operator = "STARTSWITH", Value = "A" },
                new TableDataFilter { Column = "name", Operator = "ISNULL" },
                new TableDataFilter { Column = "id", Operator = "isNotNull" },
                new TableDataFilter { Column = "id", Operator = "NE", Value = "3" }
            ],
            TestContext.Current.CancellationToken));

        Assert.Equal(
            "SELECT \"id\", \"name\" FROM \"people\" WHERE \"name\" LIKE @f0 ESCAPE '~' AND \"name\" IS NULL AND \"id\" IS NOT NULL AND \"id\" <> @f3 ORDER BY \"id\" ASC LIMIT 11",
            queryService.LastRequest?.Sql);
        Assert.Equal(["startsWith", "isNull", "isNotNull", "ne"], page.Filters.Select(filter => filter.Operator));
        Assert.Null(page.Filters[1].Value);
        Assert.Equal("name", page.Filters[0].Column);
        Assert.Equal(0, page.Offset);

        using JsonDocument parameters = JsonDocument.Parse(queryService.LastRequest!.ParametersJson);
        Assert.Equal("A%", parameters.RootElement.GetProperty("@f0").GetString());
        Assert.Equal(3, parameters.RootElement.GetProperty("@f3").GetInt64());
    }

    [Fact]
    public async Task GetPageAsync_ReportsAutoIncrementColumnsForTheInsertEditor()
    {
        TableDataService service = CreateService(new FakeQueryService());

        TableDataPage page = Assert.IsType<TableDataPage>(await service.GetPageAsync(
            "people",
            limit: 10,
            orderBy: null,
            descending: false,
            TestContext.Current.CancellationToken));

        Assert.True(page.Columns[0].IsAutoIncrement);
        Assert.False(page.Columns[1].IsAutoIncrement);
        Assert.Empty(page.Filters);
    }

    [Fact]
    public async Task GetPageAsync_ConvertsTypedFilterValuesAndRejectsInvalidInput()
    {
        FakeQueryService queryService = new();
        TableDataService service = CreateService(queryService);

        _ = await service.GetPageAsync(
            "people",
            limit: 10,
            orderBy: null,
            descending: false,
            offset: 0,
            filters: [new TableDataFilter { Column = "id", Operator = "gt", Value = "4" }],
            TestContext.Current.CancellationToken);

        using JsonDocument parameters = JsonDocument.Parse(queryService.LastRequest!.ParametersJson);
        Assert.Equal(JsonValueKind.Number, parameters.RootElement.GetProperty("@f0").ValueKind);
        Assert.Equal(4, parameters.RootElement.GetProperty("@f0").GetInt64());

        ArgumentException invalidNumber = await Assert.ThrowsAsync<ArgumentException>(() =>
            service.GetPageAsync(
                "people",
                limit: 10,
                orderBy: null,
                descending: false,
                offset: 0,
                filters: [new TableDataFilter { Column = "id", Operator = "eq", Value = "not-a-number" }],
                TestContext.Current.CancellationToken));
        Assert.Contains("expects an integer", invalidNumber.Message, StringComparison.OrdinalIgnoreCase);

        ArgumentException unknownColumn = await Assert.ThrowsAsync<ArgumentException>(() =>
            service.GetPageAsync(
                "people",
                limit: 10,
                orderBy: null,
                descending: false,
                offset: 0,
                filters: [new TableDataFilter { Column = "secret", Operator = "eq", Value = "1" }],
                TestContext.Current.CancellationToken));
        Assert.Contains("not part", unknownColumn.Message, StringComparison.OrdinalIgnoreCase);

        ArgumentException unknownOperator = await Assert.ThrowsAsync<ArgumentException>(() =>
            service.GetPageAsync(
                "people",
                limit: 10,
                orderBy: null,
                descending: false,
                offset: 0,
                filters: [new TableDataFilter { Column = "name", Operator = "matches", Value = "A" }],
                TestContext.Current.CancellationToken));
        Assert.Contains("not supported", unknownOperator.Message, StringComparison.OrdinalIgnoreCase);

        ArgumentException missingValue = await Assert.ThrowsAsync<ArgumentException>(() =>
            service.GetPageAsync(
                "people",
                limit: 10,
                orderBy: null,
                descending: false,
                offset: 0,
                filters: [new TableDataFilter { Column = "name", Operator = "eq", Value = null }],
                TestContext.Current.CancellationToken));
        Assert.Contains("needs a value", missingValue.Message, StringComparison.OrdinalIgnoreCase);

        TableDataFilter[] tooMany = [.. Enumerable.Range(0, TableDataService.MaxFilters + 1)
            .Select(_ => new TableDataFilter { Column = "name", Operator = "eq", Value = "A" })];
        ArgumentException tooManyError = await Assert.ThrowsAsync<ArgumentException>(() =>
            service.GetPageAsync(
                "people",
                limit: 10,
                orderBy: null,
                descending: false,
                offset: 0,
                filters: tooMany,
                TestContext.Current.CancellationToken));
        Assert.Contains("at most", tooManyError.Message, StringComparison.OrdinalIgnoreCase);
    }

    private static ViewerSessionState LocalSession() => new()
    {
        Name = "test",
        ConnectionMode = ViewerConnectionMode.Local,
        LocalDatabasePath = @"C:\data\test", // NOSONAR(S1075): test-only fixture
        LocalStorageMode = DatabaseStorageMode.Directory,
        Password = "test-password"
    };


    private static TableDataService CreateService(
        FakeQueryService queryService,
        int resultRowLimit = 200,
        ViewerSessionState? session = null) =>
        new(
            new FakeMetadataService(),
            queryService,
            new FakeConnectionService(session),
            Options.Create(new ScdmsOptions { ResultRowLimit = resultRowLimit }));

    private static QueryResultRow Row(params string?[] values) => new() { Values = values };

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
                Columns = ["id", "name"],
                Rows = [],
                Summary = "empty"
            });
        }
    }

    private sealed class FakeMetadataService : IMetadataService
    {
        public Task<IReadOnlyList<string>> GetTableNamesAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<string>>(["people"]);

        public Task<IReadOnlyList<DatabaseObjectMetadata>> GetObjectsAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<DatabaseObjectMetadata>>([new() { Name = "people" }]);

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
            if (string.Equals(tableName, "quoted", StringComparison.Ordinal))
            {
                return Task.FromResult<TableMetadata?>(new TableMetadata
                {
                    Name = "quoted",
                    Columns =
                    [
                        new TableColumnMetadata
                        {
                            Name = "full name",
                            DataType = "TEXT",
                            IsNullable = true
                        }
                    ]
                });
            }

            if (string.Equals(tableName, "hidden", StringComparison.Ordinal))
            {
                return Task.FromResult<TableMetadata?>(new TableMetadata
                {
                    Name = "hidden",
                    Columns =
                    [
                        new TableColumnMetadata
                        {
                            Name = "_rowid",
                            DataType = "INTEGER", // NOSONAR(S1192): test-only fixture
                            IsNullable = false,
                            IsHidden = true
                        }
                    ]
                });
            }

            if (string.Equals(tableName, "underscore", StringComparison.Ordinal))
            {
                return Task.FromResult<TableMetadata?>(new TableMetadata
                {
                    Name = "underscore",
                    Columns =
                    [
                        new TableColumnMetadata
                        {
                            Name = "_id",
                            DataType = "INTEGER",
                            IsNullable = false
                        }
                    ]
                });
            }

            if (string.Equals(tableName, "weird", StringComparison.Ordinal))
            {
                return Task.FromResult<TableMetadata?>(new TableMetadata
                {
                    Name = "weird",
                    Columns =
                    [
                        new TableColumnMetadata
                        {
                            Name = "a\"b",
                            DataType = "TEXT",
                            IsNullable = true
                        }
                    ]
                });
            }

            if (string.Equals(tableName, "notes", StringComparison.Ordinal))
            {
                return Task.FromResult<TableMetadata?>(new TableMetadata
                {
                    Name = "notes",
                    RowIdColumn = "_rowid",
                    Columns =
                    [
                        new TableColumnMetadata { Name = "body", DataType = "TEXT", IsNullable = true }
                    ]
                });
            }

            if (string.Equals(tableName, "no-key", StringComparison.Ordinal))
            {
                return Task.FromResult<TableMetadata?>(new TableMetadata
                {
                    Name = "no-key",
                    Columns =
                    [
                        new TableColumnMetadata { Name = "name", DataType = "TEXT", IsNullable = true }
                    ]
                });
            }

            if (string.Equals(tableName, "computed", StringComparison.Ordinal))
            {
                return Task.FromResult<TableMetadata?>(new TableMetadata
                {
                    Name = "computed",
                    PrimaryKeyColumns = ["id"],
                    Columns =
                    [
                        new TableColumnMetadata { Name = "id", DataType = "INTEGER", IsNullable = false, IsPrimaryKey = true },
                        new TableColumnMetadata { Name = "qty", DataType = "INTEGER", IsNullable = false },
                        new TableColumnMetadata
                        {
                            Name = "total",
                            DataType = "INTEGER",
                            IsGenerated = true,
                            GenerationExpression = "qty * 5",
                            GeneratedStorage = "STORED"
                        }
                    ]
                });
            }

            if (!string.Equals(tableName, "people", StringComparison.Ordinal))
            {
                return Task.FromResult<TableMetadata?>(null);
            }

            return Task.FromResult<TableMetadata?>(new TableMetadata
            {
                Name = "people",
                PrimaryKeyColumns = ["id"],
                Columns =
                [
                    new TableColumnMetadata
                    {
                        Name = "id",
                        DataType = "INTEGER",
                        IsNullable = false,
                        IsAutoIncrement = true
                    },
                    new TableColumnMetadata
                    {
                        Name = "name",
                        DataType = "TEXT",
                        IsNullable = true
                    },
                    new TableColumnMetadata
                    {
                        Name = "_rowid",
                        DataType = "INTEGER",
                        IsNullable = false,
                        IsHidden = true
                    }
                ]
            });
        }
    }

    private sealed class FakeConnectionService(ViewerSessionState? session = null) : IViewerConnectionService
    {
        private readonly ViewerSessionState _session = session ?? LocalSession();

        public Guid? ActiveConnectionId => null;

        public ViewerSessionState? GetCurrentSession() => _session;

        public Task<ViewerSessionState> ConnectAsync(
            ConnectionRequest request,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<RegisteredConnection> ConnectRegisteredAsync(
            ConnectionRequest request,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public IReadOnlyList<RegisteredConnection> GetConnections() => [];

        public Task<bool> ActivateConnectionAsync(Guid id, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<bool> RemoveConnectionAsync(Guid id, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<bool> SetSafeModeAsync(
            Guid id,
            bool enabled,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task DisconnectAsync(CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public string BuildLocalConnectionString(ViewerSessionState session) =>
            "Data Source=:memory:";

        public string BuildServerConnectionString(ViewerSessionState session) =>
            throw new NotSupportedException();
    }
}
