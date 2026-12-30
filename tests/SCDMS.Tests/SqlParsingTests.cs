using Scdms.Services;

namespace SCDMS.Tests;

public sealed class SqlParsingTests
{
    [Fact]
    public void ParseBatch_RespectsQuotedSemicolonsAndKeepsCommentsForExecution()
    {
        IReadOnlyList<SqlStatement> statements = SqlStatementParser.ParseBatch(
            "-- heading;\nSELECT 'a;b' AS value; /* between ; */ SELECT 2 AS other;");

        Assert.Equal(2, statements.Count);
        Assert.Contains("heading", statements[0].Sql, StringComparison.Ordinal);
        Assert.Equal("-- heading;\nSELECT 'a;b' AS value", statements[0].ExecutableSql);
        Assert.Equal("/* between ; */ SELECT 2 AS other", statements[1].ExecutableSql);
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
    public void ParseBatch_KeepsMultilineBlockCommentsAndUnterminatedComments()
    {
        IReadOnlyList<SqlStatement> statements = SqlStatementParser.ParseBatch(
            "/* first\nsecond; */ SELECT 1 AS value /* trailing");

        Assert.Single(statements);
        Assert.Equal("/* first\nsecond; */ SELECT 1 AS value /* trailing", statements[0].ExecutableSql);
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
    public void ParseBatch_RejectsNullSql()
    {
        Assert.Throws<ArgumentNullException>(() => SqlStatementParser.ParseBatch(null!));
    }

    [Fact]
    public void ParseBatch_KeepsEveryLoopingConstructOfAProcedureTogether()
    {
        // Every construct that a later END closes (BEGIN, CASE, IF, LOOP, WHILE, REPEAT) participates in the
        // depth count, and END IF / END LOOP / END WHILE / END REPEAT close a construct whose opener already
        // counted. FOR is not an opener: `FOR … IN … LOOP … END LOOP` is closed by its LOOP.
        IReadOnlyList<SqlStatement> statements = SqlStatementParser.ParseBatch(
            "CREATE PROCEDURE mixed @i INTEGER BEGIN "
            + "CASE @i WHEN 1 THEN UPDATE t SET a = 1; END; "
            + "IF @i > 0 THEN BEGIN UPDATE t SET b = 2; END; END IF; "
            + "WHILE @i > 0 DO BEGIN UPDATE t SET c = 3; END; END WHILE; "
            + "REPEAT BEGIN UPDATE t SET d = 4; END; UNTIL @i = 0 END REPEAT; "
            + "FOR @j IN 1..3 LOOP BEGIN UPDATE t SET e = 5; END; END LOOP; "
            + "END; SELECT 1 AS done;");

        Assert.Equal(2, statements.Count);
        Assert.Contains("END REPEAT", statements[0].ExecutableSql, StringComparison.Ordinal);
        Assert.EndsWith("END LOOP; END", statements[0].ExecutableSql, StringComparison.Ordinal);
        Assert.Equal("SELECT 1 AS done", statements[1].ExecutableSql);
    }

    [Fact]
    public void ParseBatch_EndsTheBatchOnAnUnterminatedLiteralOrComment()
    {
        // The scanner has to stop on the very last character, so these inputs pin its end-of-buffer
        // boundaries (unterminated quote, line comment, block comment and an escaped quote at the end).
        Assert.Equal(["SELECT 'abc"], Executable("SELECT 'abc"));
        Assert.Equal(["SELECT 1 -- trailing"], Executable("SELECT 1 -- trailing"));
        Assert.Equal(["SELECT 1 /* unterminated"], Executable("SELECT 1 /* unterminated"));
        Assert.Equal(["SELECT 'a''"], Executable("SELECT 'a''"));
        Assert.Equal(["SELECT \"a\"\"b"], Executable("SELECT \"a\"\"b"));
    }

    [Fact]
    public void ParseBatch_StillSplitsAfterAnEndOutsideARoutine()
    {
        // A bare END must not push the depth below zero, which would merge every later statement.
        IReadOnlyList<SqlStatement> statements = SqlStatementParser.ParseBatch(
            "SELECT 1; END; SELECT 2; SELECT 3;");

        Assert.Equal(4, statements.Count);
        Assert.Equal("SELECT 1", statements[0].ExecutableSql);
        Assert.Equal("END", statements[1].ExecutableSql);
        Assert.Equal("SELECT 3", statements[3].ExecutableSql);
    }

    private static IReadOnlyList<string> Executable(string sql) =>
        [.. SqlStatementParser.ParseBatch(sql).Select(statement => statement.ExecutableSql)];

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
