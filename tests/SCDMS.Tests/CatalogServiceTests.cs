using Scdms.Models;
using Scdms.Services;

namespace Scdms.Tests;

public sealed class CatalogServiceTests
{
    [Fact]
    public async Task SearchAsync_FiltersTablesAndReturnsTableObjects()
    {
        CatalogService service = new(new FakeMetadataService());

        IReadOnlyList<CatalogObjectInfo> all = await service.SearchAsync(null, TestContext.Current.CancellationToken);
        IReadOnlyList<CatalogObjectInfo> filtered = await service.SearchAsync("peo", TestContext.Current.CancellationToken);

        Assert.Equal(2, all.Count);
        CatalogObjectInfo person = Assert.Single(filtered);
        Assert.Equal("table", person.Kind);
        Assert.Equal("people", person.Name); // NOSONAR(S1192): test-only fixture
        Assert.Equal("Table", person.Detail);
        Assert.Equal("people", (await service.SearchAsync("people", TestContext.Current.CancellationToken)).Single().Name);
        Assert.Empty(await service.SearchAsync("missing", TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task InspectAsync_MapsColumnsIndexesTriggersAndApproximateDdl()
    {
        CatalogService service = new(new FakeMetadataService());

        CatalogTableDetails details = Assert.IsType<CatalogTableDetails>(
            await service.InspectAsync("people", TestContext.Current.CancellationToken));

        Assert.Equal("people", details.Name);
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
        Assert.True(details.DdlIsApproximate);
        Assert.Contains("CREATE TABLE", details.Ddl, StringComparison.Ordinal);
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

        public Task<TableMetadata?> GetTableMetadataAsync(
            string tableName,
            CancellationToken cancellationToken = default)
        {
            if (!string.Equals(tableName, "people", StringComparison.Ordinal))
            {
                return Task.FromResult<TableMetadata?>(null);
            }

            return Task.FromResult<TableMetadata?>(new TableMetadata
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
                Indexes = ["idx_people_name"],
                Triggers = ["trg_people"],
                Ddl = "CREATE TABLE \"people\" (\"id\" INTEGER NOT NULL, \"name\" TEXT);"
            });
        }
    }
}
