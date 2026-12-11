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
        int blockDepth = 0;
        string? previousWord = null;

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
            else if (IsWordStart(character))
            {
                int start = index;
                while (index < sql.Length && IsWordCharacter(sql[index]))
                {
                    index++;
                }

                string word = sql[start..index];
                current.Append(word);
                previousWord = TrackBlock(word, current, previousWord, ref blockDepth);
            }
            else if (character == ';' && blockDepth == 0)
            {
                FlushStatement(statements, current);
                previousWord = null;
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

    /// <summary>
    /// Tracks the <c>BEGIN … END</c> nesting of a stored procedure so an inner semicolon does not split
    /// the statement. SharpCoreDB declares a procedure as
    /// <c>CREATE PROCEDURE name @p TYPE [MODE] BEGIN … END</c> (2.3.11, issue #658) and its body is
    /// ordinary SQL with its own semicolons. Only a procedure body opens a block: elsewhere every
    /// top-level semicolon keeps separating statements, exactly as before.
    /// </summary>
    private static string TrackBlock(string word, StringBuilder statement, string? previousWord, ref int depth)
    {
        string upper = word.ToUpperInvariant();
        if (upper == "END")
        {
            if (depth > 0)
            {
                depth--;
            }

            return upper;
        }

        // `END IF`, `END LOOP`, … close a construct whose opener already counted.
        if (!IsBlockOpener(upper) || string.Equals(previousWord, "END", StringComparison.Ordinal))
        {
            return upper;
        }

        if (depth > 0 || (upper == "BEGIN" && IsRoutineStatement(statement)))
        {
            depth++;
        }

        return upper;
    }

    private static bool IsBlockOpener(string upperWord) =>
        upperWord is "BEGIN" or "CASE" or "IF" or "LOOP" or "WHILE" or "REPEAT" or "FOR";

    private static bool IsRoutineStatement(StringBuilder statement)
    {
        string text = statement.ToString();
        return text.Contains("PROCEDURE", StringComparison.OrdinalIgnoreCase)
            || text.Contains("FUNCTION", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsWordStart(char character) => char.IsLetter(character) || character == '_';

    private static bool IsWordCharacter(char character) => char.IsLetterOrDigit(character) || character == '_';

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
