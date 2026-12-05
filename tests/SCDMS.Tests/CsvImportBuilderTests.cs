using Scdms.Services;

namespace SCDMS.Tests;

public sealed class CsvImportBuilderTests
{
    [Fact]
    public void BuildSql_InfersTypesAndEscapesTextValues()
    {
        var (createSql, insertSqls) = CsvImportBuilder.BuildSql(
            "people",
            "id,score,name\n1,1.5,O'Brien\n2,,Ada");

        Assert.Equal(
            "CREATE TABLE IF NOT EXISTS \"people\" (\"id\" INTEGER, \"score\" REAL, \"name\" TEXT);",
            createSql);
        Assert.Collection(
            insertSqls,
            first => Assert.Equal(
                "INSERT INTO \"people\" (\"id\", \"score\", \"name\") VALUES (1, 1.5, 'O''Brien');",
                first),
            second => Assert.Equal(
                "INSERT INTO \"people\" (\"id\", \"score\", \"name\") VALUES (2, NULL, 'Ada');",
                second));
    }

    [Fact]
    public void BuildSql_DoublesQuotedIdentifiers_InsteadOfAllowingInjection()
    {
        var (createSql, _) = CsvImportBuilder.BuildSql(
            "people\"; DROP TABLE safe; --",
            "\"na\"\"me\"\nvalue");

        Assert.Contains("\"people\"\"; DROP TABLE safe; --\"", createSql, StringComparison.Ordinal);
        Assert.Contains("\"na\"\"me\"", createSql, StringComparison.Ordinal);
        Assert.DoesNotContain("people\"; DROP", createSql, StringComparison.Ordinal);
    }

    [Fact]
    public void BuildSql_RejectsCsvWithoutDataRows()
    {
        InvalidOperationException exception = Assert.Throws<InvalidOperationException>(
            () => CsvImportBuilder.BuildSql("empty", "id,name"));

        Assert.Contains("at least one data row", exception.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void BuildSql_UsesFallbackHeadersAndNullForMissingFields()
    {
        var (createSql, insertSqls) = CsvImportBuilder.BuildSql(
            "measurements",
            ",score\n1,1.5\n2");

        Assert.Equal(
            "CREATE TABLE IF NOT EXISTS \"measurements\" (\"Column1\" INTEGER, \"score\" REAL);",
            createSql);
        Assert.Collection(
            insertSqls,
            first => Assert.Equal(
                "INSERT INTO \"measurements\" (\"Column1\", \"score\") VALUES (1, 1.5);",
                first),
            second => Assert.Equal(
                "INSERT INTO \"measurements\" (\"Column1\", \"score\") VALUES (2, NULL);",
                second));
    }

    [Fact]
    public void BuildSql_PreservesQuotedMultilineValuesAndSkipsBlankRows()
    {
        var (createSql, insertSqls) = CsvImportBuilder.BuildSql(
            "notes",
            "name,note\nAda,\"line1\nline2\"\n\nGrace,ok");

        Assert.Equal(
            "CREATE TABLE IF NOT EXISTS \"notes\" (\"name\" TEXT, \"note\" TEXT);",
            createSql);
        Assert.Equal(2, insertSqls.Count);
        Assert.Contains("'line1\nline2'", insertSqls[0], StringComparison.Ordinal);
        Assert.Contains("'Grace', 'ok'", insertSqls[1], StringComparison.Ordinal);
    }
}
