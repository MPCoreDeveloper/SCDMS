using Scdms.Models;
using Scdms.Services;

namespace Scdms.Tests;

public sealed class CatalogServiceTests
{
    private const string PeopleViewName = "people_public";

    [Fact]
    public async Task SearchAsync_FiltersObjectsAndTagsViews()
    {
        CatalogService service = new(new FakeMetadataService());

        IReadOnlyList<CatalogObjectInfo> all = await service.SearchAsync(null, TestContext.Current.CancellationToken);
        IReadOnlyList<CatalogObjectInfo> filtered = await service.SearchAsync("peo", TestContext.Current.CancellationToken);

        Assert.Equal(3, all.Count);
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
                new() { Name = PeopleViewName, Kind = DatabaseObjectKinds.View }
            ]);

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
