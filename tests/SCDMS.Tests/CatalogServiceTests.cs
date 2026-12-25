using Scdms.Models;
using Scdms.Services;

namespace Scdms.Tests;

public sealed class CatalogServiceTests
{
    private const string PeopleViewName = "people_public";

    private const string ProcedureName = "seed_gadgets"; // NOSONAR(S1192): test-only fixture

    [Fact]
    public async Task SearchAsync_FiltersObjectsAndTagsViews()
    {
        CatalogService service = new(new FakeMetadataService());

        IReadOnlyList<CatalogObjectInfo> all = await service.SearchAsync(null, TestContext.Current.CancellationToken);
        IReadOnlyList<CatalogObjectInfo> filtered = await service.SearchAsync("peo", TestContext.Current.CancellationToken);

        Assert.Equal(5, all.Count);
        Assert.Equal(2, filtered.Count);

        CatalogObjectInfo table = Assert.Single(filtered, item => item.Kind == "table");
        Assert.Equal("people", table.Name); // NOSONAR(S1192): test-only fixture
        Assert.Equal("Table", table.Detail);

        CatalogObjectInfo view = Assert.Single(filtered, item => item.Kind == "view");
        Assert.Equal(PeopleViewName, view.Name);
        Assert.Equal("View", view.Detail);

        Assert.Empty(await service.SearchAsync("missing", TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task SearchAsync_TagsStoredProcedures()
    {
        CatalogService service = new(new FakeMetadataService());

        CatalogObjectInfo procedure = Assert.Single(
            await service.SearchAsync("seed", TestContext.Current.CancellationToken));

        // SharpCoreDB 2.3.11 reports procedures beside tables and views (issue #658), so Open Anything
        // has to name the kind instead of calling everything a table.
        Assert.Equal("procedure", procedure.Kind);
        Assert.Equal(ProcedureName, procedure.Name);
        Assert.Equal("Stored procedure", procedure.Detail);
    }

    [Fact]
    public async Task SearchAndInspect_TagSequencesWithSchemaAndCreateScript()
    {
        CatalogService service = new(new FakeMetadataService());

        CatalogObjectInfo sequence = Assert.Single(
            await service.SearchAsync("order_seq", TestContext.Current.CancellationToken));
        Assert.Equal("sequence", sequence.Kind);
        Assert.Equal("Sequence", sequence.Detail);
        Assert.Equal("sales.order_seq", sequence.Name);
        Assert.Equal("sales", sequence.Schema);
        Assert.Equal("order_seq", sequence.LocalName);

        CatalogSequenceDetails details = Assert.IsType<CatalogSequenceDetails>(
            await service.InspectSequenceAsync("sales.order_seq", TestContext.Current.CancellationToken));
        Assert.Equal(DatabaseObjectKinds.Sequence, details.Kind);
        Assert.Equal("sales", details.Schema);
        Assert.Equal("order_seq", details.LocalName);
        Assert.Equal(10, details.StartWith);
        Assert.Equal(5, details.IncrementBy);
        Assert.Equal(10, details.CurrentValue);
        Assert.Equal(
            "CREATE SEQUENCE \"sales\".\"order_seq\" START WITH 10 INCREMENT BY 5; -- last value 10",
            details.Ddl);
        Assert.False(details.DdlIsApproximate);

        Assert.Null(await service.InspectSequenceAsync("missing", TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task InspectProcedureAsync_MapsParametersBodyAndScript()
    {
        CatalogService service = new(new FakeMetadataService());

        CatalogProcedureDetails details = Assert.IsType<CatalogProcedureDetails>(
            await service.InspectProcedureAsync(ProcedureName, TestContext.Current.CancellationToken));

        Assert.Equal(DatabaseObjectKinds.Procedure, details.Kind);
        Assert.Equal(2, details.Parameters.Count);
        Assert.Equal("@id", details.Parameters[0].Name);
        Assert.Equal("INTEGER", details.Parameters[0].TypeName);
        Assert.Equal("IN", details.Parameters[0].Mode);
        Assert.Equal("OUT", details.Parameters[1].Mode);
        Assert.Contains("INSERT INTO", details.Body, StringComparison.OrdinalIgnoreCase);
        Assert.StartsWith("CREATE PROCEDURE seed_gadgets ", details.Ddl, StringComparison.Ordinal);
        Assert.False(details.DdlIsApproximate);

        Assert.Null(await service.InspectProcedureAsync("missing", TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task InspectAsync_MapsColumnsConstraintsAndEngineDdl()
    {
        CatalogService service = new(new FakeMetadataService());

        CatalogTableDetails details = Assert.IsType<CatalogTableDetails>(
            await service.InspectAsync("people", TestContext.Current.CancellationToken));

        Assert.Equal("people", details.Name);
        Assert.Equal(DatabaseObjectKinds.Table, details.Kind);
        Assert.False(details.IsView);
        Assert.Null(details.Definition);
        Assert.Equal(2, details.Columns.Count);
        Assert.Equal("id", details.Columns[0].Name);
        Assert.Equal("INTEGER", details.Columns[0].DataType);
        Assert.False(details.Columns[0].IsNullable);
        Assert.Equal(["idx_people_name"], details.Indexes);
        Assert.Equal(["trg_people"], details.Triggers);
        Assert.Equal(["id"], details.PrimaryKeyColumns);
        Assert.Equal([["name"]], details.UniqueConstraints);
        Assert.Null(details.RowIdColumn);
        Assert.True(details.Columns[0].IsPrimaryKey);
        Assert.True(details.Columns[1].IsUnique);

        // The engine scripts the table itself (SharpCoreDB 2.3.7+, issue #574), so nothing is approximate.
        Assert.False(details.DdlIsApproximate);
        Assert.Contains("CREATE TABLE", details.Ddl, StringComparison.Ordinal);

        TableConstraintMetadata foreignKey = Assert.Single(
            details.Constraints,
            constraint => constraint.Kind == "FOREIGN KEY");
        Assert.Equal(["country_id"], foreignKey.Columns);
        Assert.Equal("countries", foreignKey.ReferencedTable);
        Assert.Equal(["id"], foreignKey.ReferencedColumns);
        Assert.Equal("CASCADE", foreignKey.OnDelete);

        TableConstraintMetadata check = Assert.Single(
            details.Constraints,
            constraint => constraint.Kind == "CHECK");
        Assert.Equal("age >= 0", check.Expression);
    }

    [Fact]
    public async Task InspectAsync_ForAView_ReportsKindDefinitionAndViewDdl()
    {
        CatalogService service = new(new FakeMetadataService());

        CatalogTableDetails details = Assert.IsType<CatalogTableDetails>(
            await service.InspectAsync(PeopleViewName, TestContext.Current.CancellationToken));

        Assert.Equal(DatabaseObjectKinds.View, details.Kind);
        Assert.True(details.IsView);
        Assert.Equal("SELECT \"id\", \"name\" FROM \"people\"", details.Definition);
        Assert.Empty(details.PrimaryKeyColumns);
        Assert.Empty(details.Constraints);
        Assert.False(details.DdlIsApproximate);
        Assert.StartsWith("CREATE VIEW \"people_public\" AS ", details.Ddl, StringComparison.Ordinal);
    }

    [Fact]
    public async Task InspectAsync_ReturnsNullForUnknownTable()
    {
        CatalogService service = new(new FakeMetadataService());

        Assert.Null(await service.InspectAsync("missing", TestContext.Current.CancellationToken));
        await Assert.ThrowsAsync<ArgumentException>(() =>
            service.InspectAsync(" ", TestContext.Current.CancellationToken));
    }

    private sealed class FakeMetadataService : IMetadataService
    {
        public Task<IReadOnlyList<string>> GetTableNamesAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<string>>(["people", "orders"]);

        public Task<IReadOnlyList<DatabaseObjectMetadata>> GetObjectsAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<DatabaseObjectMetadata>>(
            [
                new() { Name = "orders", Kind = DatabaseObjectKinds.Table },
                new() { Name = "people", Kind = DatabaseObjectKinds.Table },
                new() { Name = PeopleViewName, Kind = DatabaseObjectKinds.View },
                new() { Name = ProcedureName, Kind = DatabaseObjectKinds.Procedure },
                new() { Name = "sales.order_seq", Kind = DatabaseObjectKinds.Sequence }
            ]);

        public Task<IReadOnlyList<ProcedureMetadata>> GetProceduresAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<ProcedureMetadata>>([CreateProcedure()]);

        public Task<ProcedureMetadata?> GetProcedureAsync(
            string procedureName,
            CancellationToken cancellationToken = default) =>
            Task.FromResult<ProcedureMetadata?>(
                string.Equals(procedureName, ProcedureName, StringComparison.OrdinalIgnoreCase)
                    ? CreateProcedure()
                    : null);

        public Task<IReadOnlyList<string>> GetSchemasAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<string>>(["public", "sales"]);

        public Task<IReadOnlyList<SequenceMetadata>> GetSequencesAsync(
            CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<SequenceMetadata>>(
            [
                new SequenceMetadata
                {
                    Name = "sales.order_seq",
                    Schema = "sales",
                    LocalName = "order_seq",
                    StartWith = 10,
                    IncrementBy = 5,
                    CurrentValue = 10
                }
            ]);

        private static ProcedureMetadata CreateProcedure() => new()
        {
            Name = ProcedureName,
            Parameters =
            [
                new ProcedureParameterMetadata { Name = "@id", TypeName = "INTEGER", Mode = "IN" },
                new ProcedureParameterMetadata { Name = "@created", TypeName = "INTEGER", Mode = "OUT" }
            ],
            Body = "INSERT INTO gadgets (id, name) VALUES (@id, 'seeded');",
            Ddl = "CREATE PROCEDURE seed_gadgets @id INTEGER, @created INTEGER OUT\nBEGIN\n"
                + "INSERT INTO gadgets (id, name) VALUES (@id, 'seeded');\nEND;",
            DdlIsApproximate = false
        };

        public Task<TableMetadata?> GetTableMetadataAsync(
            string tableName,
            CancellationToken cancellationToken = default) => Task.FromResult(tableName switch
            {
                "people" => new TableMetadata
                {
                    Name = "people",
                    PrimaryKeyColumns = ["id"],
                    UniqueConstraints = [["name"]],
                    Columns =
                    [
                        new TableColumnMetadata
                        {
                            Name = "id",
                            DataType = "INTEGER",
                            IsNullable = false,
                            IsHidden = false,
                            IsPrimaryKey = true
                        },
                        new TableColumnMetadata
                        {
                            Name = "name",
                            DataType = "TEXT",
                            IsNullable = true,
                            IsHidden = false,
                            IsUnique = true
                        }
                    ],
                    Constraints =
                    [
                        new TableConstraintMetadata
                        {
                            Name = "PRIMARY_KEY:people",
                            Kind = "PRIMARY KEY",
                            Columns = ["id"]
                        },
                        new TableConstraintMetadata
                        {
                            Name = "CHECK:people:1",
                            Kind = "CHECK",
                            Expression = "age >= 0"
                        },
                        new TableConstraintMetadata
                        {
                            Name = "FOREIGN_KEY:people:country_id:countries",
                            Kind = "FOREIGN KEY",
                            Columns = ["country_id"],
                            ReferencedTable = "countries",
                            ReferencedColumns = ["id"],
                            ReferencedConstraint = "PRIMARY_KEY:countries",
                            OnDelete = "CASCADE"
                        }
                    ],
                    Indexes = ["idx_people_name"],
                    Triggers = ["trg_people"],
                    Ddl = "CREATE TABLE \"people\" (\"id\" INTEGER NOT NULL PRIMARY KEY, \"name\" TEXT UNIQUE);",
                    DdlIsApproximate = false
                },
                PeopleViewName => new TableMetadata
                {
                    Name = PeopleViewName,
                    Kind = DatabaseObjectKinds.View,
                    Definition = "SELECT \"id\", \"name\" FROM \"people\"",
                    Columns =
                    [
                        new TableColumnMetadata { Name = "id", DataType = "INTEGER", IsNullable = false },
                        new TableColumnMetadata { Name = "name", DataType = "TEXT", IsNullable = true }
                    ],
                    Ddl = "CREATE VIEW \"people_public\" AS SELECT \"id\", \"name\" FROM \"people\";",
                    DdlIsApproximate = false
                },
                _ => null
            });
    }
}
