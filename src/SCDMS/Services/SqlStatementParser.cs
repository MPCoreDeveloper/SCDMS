using System.Text;

namespace Scdms.Services;

/// <summary>
/// A SQL statement split from a batch. Both <see cref="Sql"/> and <see cref="ExecutableSql"/> keep
/// comments: SharpCoreDB 2.3.22 normalizes SQL comments (and a trailing statement terminator) itself at
/// every statement entry point, so the studio no longer strips them before execution.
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
            .Where(HasExecutableContent)
            .Select(static statement => new SqlStatement(statement, statement.Trim()))];
    }

    /// <summary>
    /// Gets whether a statement contains anything besides whitespace and comments. Comment-only
    /// fragments are dropped from a batch so they are not counted or reported as statements.
    /// </summary>
    private static bool HasExecutableContent(string sql)
    {
        int index = 0;
        while (index < sql.Length)
        {
            char character = sql[index];
            if (char.IsWhiteSpace(character))
            {
                index++;
                continue;
            }

            if (character == '-' && IsLineCommentStart(sql, index))
            {
                index = SkipLineComment(sql, index);
                continue;
            }

            if (character == '/' && IsBlockCommentStart(sql, index))
            {
                index = SkipBlockComment(sql, index);
                continue;
            }

            return true;
        }

        return false;
    }

    private static IReadOnlyList<string> SplitStatements(string sql)
    {
        var statements = new List<string>();
        var current = new StringBuilder();
        int index = 0;
        int blockDepth = 0;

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
                string wordUpper = word.ToUpperInvariant();
                if (wordUpper == "END" && blockDepth > 0)
                {
                    blockDepth--;
                    // `END IF`, `END LOOP`, … close a construct whose opener already counted, so the
                    // keyword that follows END is consumed here instead of being counted again.
                    index = AppendCloserSuffixIfPresent(current, sql, index);
                }
                else if (IsBlockOpener(wordUpper)
                    && (blockDepth > 0 || (wordUpper == "BEGIN" && IsRoutineStatement(current))))
                {
                    blockDepth++;
                }
            }
            else if (character == ';' && blockDepth == 0)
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

    /// <summary>
    /// Consumes the keyword that closes a construct together with <c>END</c> (<c>END IF</c>, <c>END LOOP</c>,
    /// <c>END WHILE</c>, <c>END REPEAT</c>, <c>END CASE</c>, <c>END FOR</c>), so it is not counted as an
    /// opener of its own. Only whitespace may sit between the two words.
    /// </summary>
    private static int AppendCloserSuffixIfPresent(StringBuilder builder, string sql, int index)
    {
        int cursor = index;
        while (cursor < sql.Length && char.IsWhiteSpace(sql[cursor]))
        {
            cursor++;
        }

        int wordStart = cursor;
        while (cursor < sql.Length && IsWordCharacter(sql[cursor]))
        {
            cursor++;
        }

        if (cursor == wordStart)
        {
            return index;
        }

        string suffix = sql[wordStart..cursor].ToUpperInvariant();
        if (suffix is not ("IF" or "LOOP" or "WHILE" or "REPEAT" or "CASE" or "FOR"))
        {
            return index;
        }

        builder.Append(sql[index..cursor]);
        return cursor;
    }

    /// <summary>
    /// The keywords that open a construct which a later <c>END</c> closes. <c>FOR</c> is deliberately not
    /// in this list: the engine's <c>FOR … IN … LOOP … END LOOP</c> is closed by the <c>LOOP</c> that
    /// follows it, so counting both would leave the depth one too high and swallow the rest of the batch.
    /// </summary>
    private static bool IsBlockOpener(string upperWord) =>
        upperWord is "BEGIN" or "CASE" or "IF" or "LOOP" or "WHILE" or "REPEAT";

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

    private static int SkipLineComment(string sql, int start)
    {
        int index = start;
        while (index < sql.Length && sql[index] != '\n')
        {
            index++;
        }

        return index;
    }

    private static int SkipBlockComment(string sql, int start)
    {
        int index = start + 2;
        while (index < sql.Length)
        {
            if (sql[index] == '*' && index + 1 < sql.Length && sql[index + 1] == '/')
            {
                return index + 2;
            }

            index++;
        }

        return index;
    }
}
