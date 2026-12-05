using System.Text;

namespace Scdms.Services;

/// <summary>
/// A SQL statement split from a batch. <see cref="Sql"/> keeps comments for display;
/// <see cref="ExecutableSql"/> is what the SharpCoreDB engine receives.
/// </summary>
public sealed record class SqlStatement(string Sql, string ExecutableSql);

/// <summary>
/// Splits SQL batches on top-level semicolons while respecting quoted literals and comments.
/// </summary>
public static class SqlStatementParser
{
    public static IReadOnlyList<SqlStatement> ParseBatch(string sql)
    {
        ArgumentNullException.ThrowIfNull(sql);

        return [.. SplitStatements(sql)
            .Select(statement => new SqlStatement(statement, StripComments(statement).Trim()))
            .Where(statement => !string.IsNullOrWhiteSpace(statement.ExecutableSql))];
    }

    private static IReadOnlyList<string> SplitStatements(string sql)
    {
        var statements = new List<string>();
        var current = new StringBuilder();
        int index = 0;

        while (index < sql.Length)
        {
            char character = sql[index];
            if (character is '\'' or '"' or '`')
            {
                index = AppendQuotedLiteral(current, sql, index, character);
                index++;
            }
            else if (character == '-' && IsLineCommentStart(sql, index))
            {
                index = AppendLineComment(current, sql, index);
            }
            else if (character == '/' && IsBlockCommentStart(sql, index))
            {
                index = AppendBlockComment(current, sql, index);
            }
            else if (character == ';')
            {
                FlushStatement(statements, current);
                index++;
            }
            else
            {
                current.Append(character);
                index++;
            }
        }

        FlushStatement(statements, current);
        return statements;
    }

    private static void FlushStatement(List<string> statements, StringBuilder current)
    {
        string statement = current.ToString().Trim();
        if (statement.Length > 0)
        {
            statements.Add(statement);
        }

        current.Clear();
    }

    private static bool IsLineCommentStart(string sql, int index) =>
        index + 1 < sql.Length && sql[index + 1] == '-';

    private static bool IsBlockCommentStart(string sql, int index) =>
        index + 1 < sql.Length && sql[index + 1] == '*';

    private static int AppendQuotedLiteral(StringBuilder builder, string sql, int start, char quote)
    {
        int index = start;
        builder.Append(sql[index]);
        index++;

        while (index < sql.Length)
        {
            char character = sql[index];
            if (character == quote)
            {
                if (index + 1 < sql.Length && sql[index + 1] == quote)
                {
                    builder.Append(quote).Append(quote);
                    index += 2;
                    continue;
                }

                builder.Append(character);
                return index;
            }

            builder.Append(character);
            index++;
        }

        return index;
    }

    private static int AppendLineComment(StringBuilder builder, string sql, int start)
    {
        int index = start;
        while (index < sql.Length && sql[index] != '\n')
        {
            builder.Append(sql[index]);
            index++;
        }

        return index;
    }

    private static int AppendBlockComment(StringBuilder builder, string sql, int start)
    {
        int index = start;
        while (index < sql.Length)
        {
            if (sql[index] == '*' && index + 1 < sql.Length && sql[index + 1] == '/')
            {
                builder.Append('*').Append('/');
                return index + 2;
            }

            builder.Append(sql[index]);
            index++;
        }

        return index;
    }

    private static string StripComments(string sql)
    {
        var result = new StringBuilder(sql.Length);
        int index = 0;

        while (index < sql.Length)
        {
            char character = sql[index];
            if (character is '\'' or '"' or '`')
            {
                index = AppendQuotedLiteral(result, sql, index, character);
                index++;
            }
            else if (character == '-' && IsLineCommentStart(sql, index))
            {
                index = SkipLineComment(sql, index);
            }
            else if (character == '/' && IsBlockCommentStart(sql, index))
            {
                index = StripBlockComment(result, sql, index);
            }
            else
            {
                result.Append(character);
                index++;
            }
        }

        return result.ToString();
    }

    private static int SkipLineComment(string sql, int start)
    {
        int index = start;
        while (index < sql.Length && sql[index] != '\n')
        {
            index++;
        }

        return index;
    }

    private static int StripBlockComment(StringBuilder result, string sql, int start)
    {
        int index = start + 2;
        while (index < sql.Length)
        {
            if (sql[index] == '*' && index + 1 < sql.Length && sql[index + 1] == '/')
            {
                result.Append(' ');
                return index + 2;
            }

            index++;
        }

        return index;
    }
}
