using Scdms.Services;

namespace Scdms.Tests;

/// <summary>
/// SharpCoreDB 2.3.17 reports computed columns through metadata (ColumnInfo, information_schema.columns
/// and the gRPC schema) and keeps the clause in its round-trip script; 2.3.16 and older record only the
/// CREATE TABLE text in sqlite_master and leave GENERATED ALWAYS AS
/// clauses out of ColumnInfo, information_schema.columns and the round-trip script; these tests pin the
/// scan that reads the expressions back from that text.
/// </summary>
public sealed class GeneratedColumnSqlTests
{
    [Fact]
    public void Parse_ReadsStoredVirtualAndShorthandDeclarations()
    {
        IReadOnlyDictionary<string, GeneratedColumnSpec> generated = GeneratedColumnSql.Parse(
            "CREATE TABLE items (id INTEGER PRIMARY KEY, qty INTEGER NOT NULL, price DECIMAL NOT NULL, "
            + "total DECIMAL GENERATED ALWAYS AS (qty * price) STORED, doubled INTEGER AS (qty * 2) VIRTUAL)");

        Assert.Equal(2, generated.Count);
        Assert.Equal("qty * price", generated["total"].Expression);
        Assert.Equal("STORED", generated["total"].Storage);
        Assert.Equal("qty * 2", generated["doubled"].Expression);
        Assert.Equal("VIRTUAL", generated["doubled"].Storage);
    }

    [Fact]
    public void Parse_LeavesStorageNullWhenNeitherKeywordIsWritten()
    {
        IReadOnlyDictionary<string, GeneratedColumnSpec> generated = GeneratedColumnSql.Parse(
            "CREATE TABLE g_default (a INTEGER, b INTEGER GENERATED ALWAYS AS (a + 1))");

        GeneratedColumnSpec spec = Assert.Single(generated).Value;
        Assert.Equal("a + 1", spec.Expression);
        Assert.Null(spec.Storage);
    }

    [Fact]
    public void Parse_HandlesQuotedNamesNestedCallsStringsAndCommas()
    {
        IReadOnlyDictionary<string, GeneratedColumnSpec> generated = GeneratedColumnSql.Parse(
            "CREATE TABLE \"order lines\" (\n"
            + "    \"unit price\" DECIMAL NOT NULL,\n"
            + "    `qty` INTEGER NOT NULL,\n"
            + "    [label] TEXT DEFAULT 'a,b',\n"
            + "    [total] DECIMAL GENERATED ALWAYS AS (round(\"unit price\" * `qty`, 2)) STORED,\n"
            + "    \"tag\" TEXT GENERATED ALWAYS AS (case when qty > 1 then 'many, \\)' else 'one' end) VIRTUAL,\n"
            + "    CONSTRAINT ck_positive CHECK (qty > 0),\n"
            + "    UNIQUE (qty)\n"
            + ")");

        Assert.Equal(2, generated.Count);
        Assert.Equal("round(\"unit price\" * `qty`, 2)", generated["total"].Expression);
        Assert.Equal("STORED", generated["total"].Storage);
        Assert.Equal("case when qty > 1 then 'many, \\)' else 'one' end", generated["tag"].Expression);
        Assert.Equal("VIRTUAL", generated["tag"].Storage);
        Assert.False(generated.ContainsKey("CONSTRAINT"));
        Assert.False(generated.ContainsKey("UNIQUE"));
        Assert.False(generated.ContainsKey("label"));
    }

    [Fact]
    public void Parse_IgnoresCastAsInsideParenthesesAndReturnsEmptyForPlainOrMissingSql()
    {
        Assert.Empty(GeneratedColumnSql.Parse("CREATE TABLE plain (a INTEGER, b TEXT DEFAULT 'x')"));
        GeneratedColumnSpec castSpec = Assert.Single(
            GeneratedColumnSql.Parse("CREATE TABLE casts (a TEXT, b INTEGER GENERATED ALWAYS AS (CAST(a AS INTEGER) + 1))")).Value;
        Assert.Equal("CAST(a AS INTEGER) + 1", castSpec.Expression);
        Assert.Empty(GeneratedColumnSql.Parse(null));
        Assert.Empty(GeneratedColumnSql.Parse("   "));
        Assert.Empty(GeneratedColumnSql.Parse("not a create statement"));
    }
}
