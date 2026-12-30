using Scdms.Models;
using Scdms.Services;

namespace SCDMS.Tests;

public sealed class SqlSafetyClassifierTests
{
    [Theory]
    [InlineData("SELECT * FROM people;")]
    [InlineData("WITH x AS (SELECT 1) SELECT * FROM x;")]
    [InlineData("EXPLAIN QUERY PLAN SELECT * FROM people;")]
    [InlineData("VALUES (1), (2);")]
    [InlineData("PRAGMA table_info('people');")]
    [InlineData("INSERT INTO people (name) VALUES ('Ada');")]
    [InlineData("CREATE TABLE people (id INTEGER);")]
    [InlineData("UPDATE people SET name='Ada' WHERE id=1;")]
    [InlineData("DELETE FROM people WHERE id=1;")]
    [InlineData("DELETE FROM people WHERE id IN (SELECT id FROM people WHERE name='x');")]
    // Statements introduced with SharpCoreDB 2.3.16 stay classified without a new keyword list.
    [InlineData("MERGE INTO people USING other ON people.id = other.id WHEN MATCHED THEN UPDATE SET name = 'x';")]
    [InlineData("REPLACE INTO people (id, name) VALUES (1, 'Ada');")]
    [InlineData("INSERT OR REPLACE INTO people (id, name) VALUES (1, 'Ada');")]
    [InlineData("SAVEPOINT sp1;")]
    [InlineData("RELEASE SAVEPOINT sp1;")]
    [InlineData("ROLLBACK TO SAVEPOINT sp1;")]
    [InlineData("CREATE SEQUENCE seq_orders START WITH 1 INCREMENT BY 1;")]
    [InlineData("CREATE SCHEMA sales;")]
    public void NonDestructiveStatements_PassSafeMode(string sql)
    {
        Assert.Null(SqlSafetyClassifier.GetDestructiveReason(sql));
    }

    [Theory]
    [InlineData("UPDATE people SET name='Ada';", "without a top-level WHERE")]
    [InlineData("DELETE FROM people;", "without a top-level WHERE")]
    [InlineData("UPDATE people SET note='WHERE';", "without a top-level WHERE")]
    [InlineData("UPDATE people SET id=(SELECT id FROM other WHERE id=1);", "without a top-level WHERE")]
    [InlineData("WITH x AS (SELECT 1) UPDATE people SET name='Ada';", "without a top-level WHERE")]
    [InlineData("DROP TABLE people;", "DROP")]
    [InlineData("DROP SEQUENCE seq_orders;", "DROP")]
    [InlineData("DROP SCHEMA sales;", "DROP")]
    [InlineData("TRUNCATE TABLE people;", "TRUNCATE")]
    [InlineData("ALTER TABLE people ADD COLUMN age INTEGER;", "ALTER")]
    [InlineData("ALTER TABLE people DROP CONSTRAINT ck_people_name;", "ALTER")]
    [InlineData("ALTER TABLE people ALTER COLUMN name SET DEFAULT 'x';", "ALTER")]
    [InlineData("DROP TABLE people; -- WHERE", "DROP")]
    [InlineData("FROBNICATE TABLE people;", "does not recognise")]
    public void DestructiveStatements_AreBlocked(string sql, string reasonFragment)
    {
        string? reason = SqlSafetyClassifier.GetDestructiveReason(sql);

        Assert.NotNull(reason);
        Assert.Contains(reasonFragment, reason, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void StringsAndQuotedIdentifiers_CannotSpoofTheClassifier()
    {
        Assert.Null(SqlSafetyClassifier.GetDestructiveReason("SELECT 'DROP TABLE people' AS text;"));
        Assert.Null(SqlSafetyClassifier.GetDestructiveReason("SELECT * FROM \"delete\" WHERE id='WHERE';"));
        Assert.Null(SqlSafetyClassifier.GetDestructiveReason("/* DROP TABLE people */ SELECT 1;"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("-- only a comment")]
    [InlineData("/* only a block comment */")]
    public void EmptyOrCommentOnlyInput_IsNotDestructive(string sql)
    {
        Assert.Null(SqlSafetyClassifier.GetDestructiveReason(sql));
    }

    [Theory]
    [InlineData("WITH x AS (SELECT 1) DELETE FROM people;", true)]
    [InlineData("WITH x AS (SELECT 1) UPDATE people SET id=1;", true)]
    [InlineData("WITH x AS (SELECT 1) INSERT INTO people(id) SELECT 1;", false)]
    [InlineData("WITH x AS (SELECT 1) REPLACE INTO people(id) VALUES(1);", false)]
    [InlineData("WITH x AS (SELECT 1) VALUES (1);", false)]
    [InlineData("WITH x AS (SELECT 1) PRAGMA table_info('x');", false)]
    [InlineData("WITH x AS (SELECT 1) EXPLAIN SELECT 1;", false)]
    public void CteStatements_AreClassifiedByTheirMainKeyword(string sql, bool destructive)
    {
        Assert.Equal(destructive, SqlSafetyClassifier.GetDestructiveReason(sql) is not null);
    }

    [Fact]
    public void UnterminatedLiteralsAndComments_DoNotCrashTheClassifier()
    {
        Assert.Null(SqlSafetyClassifier.GetDestructiveReason("SELECT 'unterminated"));
        Assert.Null(SqlSafetyClassifier.GetDestructiveReason("SELECT 1 /* unterminated"));
        Assert.Null(SqlSafetyClassifier.GetDestructiveReason("SELECT `unterminated"));
        Assert.Null(SqlSafetyClassifier.GetDestructiveReason("SELECT 'it''s valid';"));
    }

    [Fact]
    public void CteWithoutMainKeyword_IsReportedAsUnrecognised()
    {
        string? reason = SqlSafetyClassifier.GetDestructiveReason("WITH x AS (SELECT 1);");

        Assert.NotNull(reason);
        Assert.Contains("could not identify", reason, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void LongPreview_IsTruncated()
    {
        string longSql = "DROP TABLE " + new string('x', 220);
        SqlSafetyViolation violation = Assert.Single(SqlSafetyClassifier.FindDestructive(
            [new SqlStatement(longSql, longSql)]));

        Assert.True(violation.SqlPreview.Length <= 183);
        Assert.EndsWith("...", violation.SqlPreview, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("SELECT 1 -")]
    [InlineData("SELECT 1 /")]
    [InlineData("SELECT 1 *")]
    [InlineData("SELECT 1 --")]
    [InlineData("SELECT 1 /*")]
    [InlineData("-- DROP TABLE people\nSELECT 1;")]
    [InlineData("/* DROP TABLE people */ SELECT 1;")]
    public void TokenizerBoundariesAndLeadingComments_AreSafe(string sql)
    {
        Assert.Null(SqlSafetyClassifier.GetDestructiveReason(sql));
    }

    [Theory]
    [InlineData("SELECT 1;", "SELECT")]
    [InlineData("  -- heading\n/* block */ select 1;", "SELECT")]
    [InlineData("-- only a comment", "")]
    [InlineData("/* only a block comment */", "")]
    public void LeadingKeyword_SkipsWhitespaceAndComments(string sql, string expected)
    {
        Assert.Equal(expected, SqlSafetyClassifier.GetLeadingKeyword(sql));
    }

    [Fact]
    public void LeadingKeyword_RejectsNull()
    {
        Assert.Throws<ArgumentNullException>(() => SqlSafetyClassifier.GetLeadingKeyword(null!));
    }

    [Fact]
    public void Classification_IsCaseInsensitive()
    {
        Assert.NotNull(SqlSafetyClassifier.GetDestructiveReason("update people set name='Ada';"));
        Assert.Null(SqlSafetyClassifier.GetDestructiveReason("update people set name='Ada' where id=1;"));
        Assert.NotNull(SqlSafetyClassifier.GetDestructiveReason("with x as (select 1) drop table people;"));
    }

    [Fact]
    public void ExactDestructiveReasons_AreStable()
    {
        Assert.Equal("DROP removes a schema object.", SqlSafetyClassifier.GetDestructiveReason("DROP TABLE people;"));
        Assert.Equal("TRUNCATE removes all rows from a table.", SqlSafetyClassifier.GetDestructiveReason("TRUNCATE TABLE people;"));
        Assert.Equal(
            "ALTER changes the schema or table definition.",
            SqlSafetyClassifier.GetDestructiveReason("ALTER TABLE people ADD age INTEGER;"));
    }

    [Fact]
    public void PreviewBoundaryAt180Characters_IsNotTruncatedBut181Is()
    {
        string sql180 = "DROP TABLE " + new string('x', 180 - "DROP TABLE ".Length);
        string sql181 = sql180 + "x";

        Assert.Equal(sql180, Assert.Single(SqlSafetyClassifier.FindDestructive(
            [new SqlStatement(sql180, sql180)])).SqlPreview);
        Assert.EndsWith("...", Assert.Single(SqlSafetyClassifier.FindDestructive(
            [new SqlStatement(sql181, sql181)])).SqlPreview, StringComparison.Ordinal);
    }

    [Fact]
    public void FindDestructive_ReportsOneBasedIndexesAndPreviews()
    {
        IReadOnlyList<SqlStatement> statements =
        [
            new("SELECT 1;", "SELECT 1;"),
            new("UPDATE people SET name='Ada';", "UPDATE people SET name='Ada';"),
            new("DROP TABLE people;", "DROP TABLE people;")
        ];

        IReadOnlyList<SqlSafetyViolation> violations = SqlSafetyClassifier.FindDestructive(statements);

        Assert.Equal(2, violations.Count);
        Assert.Equal(2, violations[0].StatementIndex);
        Assert.Equal(3, violations[1].StatementIndex);
        Assert.Contains("UPDATE people", violations[0].SqlPreview, StringComparison.Ordinal);
        Assert.Throws<ArgumentNullException>(() => SqlSafetyClassifier.GetDestructiveReason(null!));
        Assert.Throws<ArgumentNullException>(() => SqlSafetyClassifier.FindDestructive(null!));
    }
}
