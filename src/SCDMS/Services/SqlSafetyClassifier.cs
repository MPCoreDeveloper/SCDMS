using System.Text;
using Scdms.Models;

namespace Scdms.Services;

/// <summary>
/// Classifies SQL statements for Safe Mode using top-level keywords only. Strings, quoted
/// identifiers, comments and nested subqueries cannot spoof the destructive-statement check.
/// </summary>
public static class SqlSafetyClassifier
{
    private static readonly HashSet<string> DmlKeywords = new(StringComparer.OrdinalIgnoreCase)
    {
        "SELECT", "INSERT", "UPDATE", "DELETE", "REPLACE", "VALUES", "PRAGMA", "EXPLAIN"
    };

    public static IReadOnlyList<SqlSafetyViolation> FindDestructive(IReadOnlyList<SqlStatement> statements)
    {
        ArgumentNullException.ThrowIfNull(statements);

        List<SqlSafetyViolation> violations = [];
        for (int index = 0; index < statements.Count; index++)
        {
            string? reason = GetDestructiveReason(statements[index].ExecutableSql);
            if (reason is not null)
            {
                string sql = statements[index].Sql.Trim();
                violations.Add(new SqlSafetyViolation
                {
                    StatementIndex = index + 1,
                    SqlPreview = sql.Length <= 180 ? sql : sql[..180] + "...",
                    Reason = reason
                });
            }
        }

        return violations;
    }

    /// <summary>
    /// Returns the first SQL keyword of a statement after leading whitespace and comments. The engine
    /// receives comments verbatim since SharpCoreDB 2.3.22, so statement classifiers must look past them.
    /// </summary>
    /// <param name="sql">The statement text.</param>
    /// <returns>The upper-case leading keyword, or an empty string when the statement has none.</returns>
    public static string GetLeadingKeyword(string sql)
    {
        ArgumentNullException.ThrowIfNull(sql);

        int index = 0;
        while (index < sql.Length)
        {
            char character = sql[index];
            if (char.IsWhiteSpace(character))
            {
                index++;
                continue;
            }

            if (character == '-' && index + 1 < sql.Length && sql[index + 1] == '-')
            {
                index = SkipLineComment(sql, index);
                continue;
            }

            if (character == '/' && index + 1 < sql.Length && sql[index + 1] == '*')
            {
                index = SkipBlockComment(sql, index);
                continue;
            }

            break;
        }

        int start = index;
        while (index < sql.Length && (char.IsLetter(sql[index]) || sql[index] == '_'))
        {
            index++;
        }

        return sql[start..index].ToUpperInvariant();
    }

    /// <summary>
    /// Returns a human-readable reason when the statement is destructive, otherwise null.
    /// </summary>
    public static string? GetDestructiveReason(string sql)
    {
        ArgumentNullException.ThrowIfNull(sql);

        List<string> tokens = TokenizeTopLevel(sql);
        if (tokens.Count == 0)
        {
            return null;
        }

        string keyword = FindMainKeyword(tokens);
        if (keyword.Length == 0)
        {
            return "Safe Mode could not identify the top-level statement.";
        }

        return keyword switch
        {
            "SELECT" or "VALUES" or "EXPLAIN" => null,
            "PRAGMA" => null,
            "INSERT" or "REPLACE" or "UPSERT" or "MERGE"
                or "CREATE" or "RENAME" or "ATTACH" or "DETACH"
                or "VACUUM" or "REINDEX" or "ANALYZE"
                or "BEGIN" or "COMMIT" or "ROLLBACK" or "SAVEPOINT" or "RELEASE" => null,
            "UPDATE" or "DELETE" when !ContainsTopLevelWord(sql, "WHERE") =>
                $"{keyword} without a top-level WHERE clause can modify every row.",
            "UPDATE" or "DELETE" => null,
            "DROP" => "DROP removes a schema object.",
            "TRUNCATE" => "TRUNCATE removes all rows from a table.",
            "ALTER" => "ALTER changes the schema or table definition.",
            _ => $"Safe Mode does not recognise '{keyword}' as a non-destructive statement."
        };
    }

    private static string FindMainKeyword(List<string> tokens)
    {
        string first = tokens[0];
        if (!string.Equals(first, "WITH", StringComparison.OrdinalIgnoreCase))
        {
            return first.ToUpperInvariant();
        }

        // The first DML keyword outside the CTE parentheses is the real statement.
        for (int index = 1; index < tokens.Count; index++)
        {
            string token = tokens[index];
            if (DmlKeywords.Contains(token))
            {
                return token.ToUpperInvariant();
            }
        }

        return string.Empty;
    }

    private static bool ContainsTopLevelWord(string sql, string expected)
    {
        List<string> tokens = TokenizeTopLevel(sql);
        return tokens.Any(token => string.Equals(token, expected, StringComparison.OrdinalIgnoreCase));
    }

    private static List<string> TokenizeTopLevel(string sql)
    {
        List<string> tokens = [];
        StringBuilder current = new();
        int depth = 0;
        int index = 0;

        while (index < sql.Length)
        {
            if (TrySkipNonCode(sql, index, out int nextIndex))
            {
                index = nextIndex;
                continue;
            }

            char character = sql[index];
            if (character == '(')
            {
                FlushToken(tokens, current);
                depth++;
            }
            else if (character == ')')
            {
                FlushToken(tokens, current);
                depth = Math.Max(0, depth - 1);
            }
            else if (depth == 0 && char.IsLetterOrDigit(character))
            {
                current.Append(character);
            }
            else
            {
                FlushToken(tokens, current);
            }

            index++;
        }

        FlushToken(tokens, current);
        return tokens;
    }

    private static bool TrySkipNonCode(string sql, int index, out int nextIndex)
    {
        nextIndex = index;
        char character = sql[index];
        if (character is '\'' or '"' or '`')
        {
            nextIndex = SkipQuotedLiteral(sql, index, character);
            return true;
        }

        if (character == '-' && index + 1 < sql.Length && sql[index + 1] == '-')
        {
            nextIndex = SkipLineComment(sql, index);
            return true;
        }

        if (character == '/' && index + 1 < sql.Length && sql[index + 1] == '*')
        {
            nextIndex = SkipBlockComment(sql, index);
            return true;
        }

        return false;
    }

    private static void FlushToken(List<string> tokens, StringBuilder current)
    {
        if (current.Length > 0)
        {
            tokens.Add(current.ToString());
            current.Clear();
        }
    }

    private static int SkipQuotedLiteral(string sql, int start, char quote)
    {
        int index = start + 1;
        while (index < sql.Length)
        {
            if (sql[index] == quote)
            {
                if (index + 1 < sql.Length && sql[index + 1] == quote)
                {
                    index += 2;
                    continue;
                }

                return index + 1;
            }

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
        while (index + 1 < sql.Length)
        {
            if (sql[index] == '*' && sql[index + 1] == '/')
            {
                return index + 2;
            }

            index++;
        }

        return sql.Length;
    }
}