using Scdms.Services;

namespace SCDMS.Tests;

public sealed class SqlParsingTests
{
    [Fact]
    public void ParseBatch_RespectsQuotedSemicolonsAndStripsCommentsForExecution()
    {
        IReadOnlyList<SqlStatement> statements = SqlStatementParser.ParseBatch(
            "-- heading;\nSELECT 'a;b' AS value; /* between ; */ SELECT 2 AS other;");

        Assert.Equal(2, statements.Count);
        Assert.Contains("heading", statements[0].Sql, StringComparison.Ordinal);
        Assert.Equal("SELECT 'a;b' AS value", statements[0].ExecutableSql);
        Assert.Equal("SELECT 2 AS other", statements[1].ExecutableSql);
    }

    [Fact]
    public void ParseBatch_DropsCommentOnlyAndWhitespaceStatements()
    {
        IReadOnlyList<SqlStatement> statements = SqlStatementParser.ParseBatch("-- only a comment;\n ; \n");

        Assert.Empty(statements);
    }

    [Fact]
    public void ParseBatch_DoesNotTreatMinusOrSlashAsCommentStarts()
    {
        IReadOnlyList<SqlStatement> statements = SqlStatementParser.ParseBatch(
            "SELECT 5-2 AS diff, 8/2 AS quotient;");

        Assert.Single(statements);
        Assert.Equal("SELECT 5-2 AS diff, 8/2 AS quotient", statements[0].ExecutableSql);
        Assert.DoesNotContain("/*", statements[0].ExecutableSql, StringComparison.Ordinal);
    }

    [Fact]
    public void ParseBatch_HandlesEscapedQuotesAndCommentMarkersInsideLiterals()
    {
        IReadOnlyList<SqlStatement> statements = SqlStatementParser.ParseBatch(
            "SELECT '-- not a comment; /* not a block */' AS literal, \"a\"\"b\" AS quoted;");

        Assert.Single(statements);
        Assert.Equal(
            "SELECT '-- not a comment; /* not a block */' AS literal, \"a\"\"b\" AS quoted",
            statements[0].ExecutableSql);
    }

    [Fact]
    public void ParseBatch_StripsMultilineBlockCommentsAndUnterminatedComments()
    {
        IReadOnlyList<SqlStatement> statements = SqlStatementParser.ParseBatch(
            "/* first\nsecond; */ SELECT 1 AS value /* trailing");

        Assert.Single(statements);
        Assert.Equal("SELECT 1 AS value", statements[0].ExecutableSql);
    }

    [Fact]
    public void ParseBatch_KeepsAStoredProcedureBodyTogether()
    {
        // SharpCoreDB 2.3.11 exposes procedures (issue #658) and declares them as
        // CREATE PROCEDURE name @p TYPE [MODE] BEGIN … END — the body's semicolons are not batch separators.
        IReadOnlyList<SqlStatement> statements = SqlStatementParser.ParseBatch(
            "CREATE PROCEDURE seed_rows @id INTEGER, @note TEXT OUT " +
            "BEGIN INSERT INTO rows (id) VALUES (@id); UPDATE counters SET n = n + 1; END;" +
            " SELECT COUNT(*) AS total FROM rows;");

        Assert.Equal(2, statements.Count);
        Assert.Equal(
            "CREATE PROCEDURE seed_rows @id INTEGER, @note TEXT OUT BEGIN INSERT INTO rows (id) VALUES (@id); "
            + "UPDATE counters SET n = n + 1; END",
            statements[0].ExecutableSql);
        Assert.Equal("SELECT COUNT(*) AS total FROM rows", statements[1].ExecutableSql);
    }

    [Fact]
    public void ParseBatch_HandlesNestedBeginAndEndIfInsideAProcedure()
    {
        IReadOnlyList<SqlStatement> statements = SqlStatementParser.ParseBatch(
            "CREATE PROCEDURE bump @id INTEGER BEGIN IF @id > 0 THEN BEGIN UPDATE rows SET n = n + 1 WHERE id = @id; END; "
            + "END IF; END; SELECT 1 AS done;");

        Assert.Equal(2, statements.Count);
        Assert.Contains("END IF", statements[0].ExecutableSql, StringComparison.Ordinal);
        Assert.EndsWith("END IF; END", statements[0].ExecutableSql, StringComparison.Ordinal);
        Assert.Equal("SELECT 1 AS done", statements[1].ExecutableSql);
    }

    [Fact]
    public void ParseBatch_StillSplitsATransactionBatchOnEverySemicolon()
    {
        // A bare BEGIN/END outside a procedure body must not swallow the rest of the batch.
        IReadOnlyList<SqlStatement> statements = SqlStatementParser.ParseBatch(
            "BEGIN TRANSACTION; INSERT INTO rows (id) VALUES (1); COMMIT;");

        Assert.Equal(3, statements.Count);
        Assert.Equal("BEGIN TRANSACTION", statements[0].ExecutableSql);
        Assert.Equal("COMMIT", statements[2].ExecutableSql);
    }

    [Fact]
    public void ParseParameters_ConvertsSupportedJsonTypes()
    {
        IReadOnlyDictionary<string, object?> parameters = SqlParameterParser.Parse(
            """
            {
              "@id": 42,
              "name": "Ada",
              "ratio": 1.5,
              "active": true,
              "inactive": false,
              "nothing": null,
              "items": [1, "x"],
              "obj": { "a": 1 }
            }
            """);

        Assert.Equal(42, parameters["@id"]);
        Assert.Equal("Ada", parameters["name"]);
        Assert.Equal(1.5m, parameters["ratio"]);
        Assert.Equal(true, parameters["active"]);
        Assert.Equal(false, parameters["inactive"]);
        Assert.Null(parameters["nothing"]);
        Assert.Equal([1, "x"], Assert.IsType<object?[]>(parameters["items"]));
        Assert.Equal("{ \"a\": 1 }", parameters["obj"]);
    }

    [Fact]
    public void ParseParameters_RejectsNonObjectPayload()
    {
        InvalidOperationException exception = Assert.Throws<InvalidOperationException>(
            () => SqlParameterParser.Parse("[1,2,3]"));

        Assert.Contains("must be an object", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ParseParameters_ReportsMalformedJson()
    {
        InvalidOperationException exception = Assert.Throws<InvalidOperationException>(
            () => SqlParameterParser.Parse("{invalid}"));

        Assert.Contains("Invalid parameters JSON", exception.Message, StringComparison.Ordinal);
    }
}
