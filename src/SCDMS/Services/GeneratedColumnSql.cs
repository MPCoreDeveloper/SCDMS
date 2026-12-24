namespace Scdms.Services;

/// <summary>One <c>GENERATED ALWAYS AS (expr)</c> column as recorded in a table's CREATE TABLE text.</summary>
/// <param name="Expression">The expression between the parentheses.</param>
/// <param name="Storage"><c>STORED</c>, <c>VIRTUAL</c>, or <see langword="null"/> when the declaration named neither.</param>
public sealed record GeneratedColumnSpec(string Expression, string? Storage);

/// <summary>
/// Reads generated-column declarations out of a table's recorded CREATE TABLE text
/// (<c>sqlite_master.sql</c>). SharpCoreDB 2.3.17 reports computed columns through <c>ColumnInfo</c> and the
/// gRPC <c>ColumnMetadata</c> (IsGenerated, GenerationExpression, GeneratedStorage); 2.3.16 and older
/// evaluated <c>GENERATED ALWAYS AS (expr) [STORED|VIRTUAL]</c> columns but carried the expression only in
/// the recorded statement — which the engine persists on both storage layouts and keeps current across
/// ALTER TABLE — so this scan stays the fallback for those engines. The scan is parenthesis-, quote- and
/// escape-aware so nested calls, commas and parentheses inside the expression stay intact.
/// </summary>
public static class GeneratedColumnSql
{
    private static readonly string[] TableConstraintStarters =
        ["CONSTRAINT", "PRIMARY", "UNIQUE", "CHECK", "FOREIGN", "KEY", "EXCLUDE"];

    /// <summary>Parses the generated columns of one CREATE TABLE statement.</summary>
    /// <param name="createTableSql">The recorded CREATE TABLE text, or <see langword="null"/>.</param>
    /// <returns>The generated columns by column name (case-insensitive); empty when there are none.</returns>
    public static IReadOnlyDictionary<string, GeneratedColumnSpec> Parse(string? createTableSql)
    {
        var result = new Dictionary<string, GeneratedColumnSpec>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(createTableSql))
        {
            return result;
        }

        string sql = createTableSql!;
        if (!TryFindFirstParenthesized(sql, out string body))
        {
            return result;
        }

        foreach (string segment in SplitTopLevel(body, ','))
        {
            if (TryParseColumn(segment, out string? name, out GeneratedColumnSpec? spec)
                && name is not null
                && spec is not null)
            {
                result[name] = spec;
            }
        }

        return result;
    }

    private static bool TryFindFirstParenthesized(string sql, out string body)
    {
        body = string.Empty;
        int open = -1;
        for (var index = 0; index < sql.Length;)
        {
            if (TrySkipQuoted(sql, index, out int afterQuote))
            {
                index = afterQuote;
                continue;
            }

            if (sql[index] == '(')
            {
                open = index;
                break;
            }

            index++;
        }

        return open >= 0 && TryReadParenthesized(sql, open, out body, out _);
    }

    private static IEnumerable<string> SplitTopLevel(string text, char separator)
    {
        var start = 0;
        var depth = 0;
        for (var index = 0; index < text.Length;)
        {
            if (TrySkipQuoted(text, index, out int afterQuote))
            {
                index = afterQuote;
                continue;
            }

            char character = text[index];
            if (character == '(')
            {
                depth++;
            }
            else if (character == ')')
            {
                depth = Math.Max(0, depth - 1);
            }
            else if (character == separator && depth == 0)
            {
                yield return text[start..index];
                start = index + 1;
            }

            index++;
        }

        yield return text[start..];
    }

    private static bool TryReadParenthesized(string text, int openIndex, out string inner, out int closeIndex)
    {
        inner = string.Empty;
        closeIndex = -1;
        var depth = 0;
        for (var index = openIndex; index < text.Length;)
        {
            if (TrySkipQuoted(text, index, out int afterQuote))
            {
                index = afterQuote;
                continue;
            }

            char character = text[index];
            if (character == '(')
            {
                depth++;
            }
            else if (character == ')')
            {
                depth--;
                if (depth == 0)
                {
                    inner = text[(openIndex + 1)..index];
                    closeIndex = index;
                    return true;
                }
            }

            index++;
        }

        return false;
    }

    private static bool TryParseColumn(
        string segment,
        out string? columnName,
        out GeneratedColumnSpec? spec)
    {
        columnName = null;
        spec = null;
        var index = 0;
        while (index < segment.Length && char.IsWhiteSpace(segment[index]))
        {
            index++;
        }

        if (index >= segment.Length)
        {
            return false;
        }

        string? name = ReadIdentifier(segment, ref index);
        if (string.IsNullOrEmpty(name))
        {
            return false;
        }

        if (TableConstraintStarters.Contains(name!, StringComparer.OrdinalIgnoreCase))
        {
            return false;
        }

        var depth = 0;
        for (var scan = index; scan < segment.Length;)
        {
            if (TrySkipQuoted(segment, scan, out int afterQuote))
            {
                scan = afterQuote;
                continue;
            }

            char character = segment[scan];
            if (character == '(')
            {
                depth++;
                scan++;
                continue;
            }

            if (character == ')')
            {
                depth = Math.Max(0, depth - 1);
                scan++;
                continue;
            }

            if (depth == 0 && IsKeywordAt(segment, scan, "AS", out int afterAs))
            {
                int open = afterAs;
                while (open < segment.Length && char.IsWhiteSpace(segment[open]))
                {
                    open++;
                }

                if (open < segment.Length
                    && segment[open] == '('
                    && TryReadParenthesized(segment, open, out string inner, out int closeIndex))
                {
                    string expression = inner.Trim();
                    if (expression.Length == 0)
                    {
                        return false;
                    }

                    columnName = name;
                    spec = new GeneratedColumnSpec(expression, ReadStorage(segment, closeIndex + 1));
                    return true;
                }

                scan = afterAs;
                continue;
            }

            scan++;
        }

        return false;
    }

    private static string? ReadIdentifier(string text, ref int index)
    {
        char first = text[index];
        if (first is '"' or '`')
        {
            char quote = first;
            var builder = new System.Text.StringBuilder();
            int scan = index + 1;
            while (scan < text.Length)
            {
                if (text[scan] == quote)
                {
                    if (scan + 1 < text.Length && text[scan + 1] == quote)
                    {
                        builder.Append(quote);
                        scan += 2;
                        continue;
                    }

                    index = scan + 1;
                    return builder.Length == 0 ? null : builder.ToString();
                }

                builder.Append(text[scan]);
                scan++;
            }

            index = text.Length;
            return builder.Length == 0 ? null : builder.ToString();
        }

        if (first == '[')
        {
            int close = text.IndexOf(']', index + 1);
            if (close < 0)
            {
                index = text.Length;
                return null;
            }

            string bracketName = text[(index + 1)..close].Trim();
            index = close + 1;
            return bracketName.Length == 0 ? null : bracketName;
        }

        if (!IsIdentifierStart(first))
        {
            return null;
        }

        int start = index;
        while (index < text.Length && IsIdentifierPart(text[index]))
        {
            index++;
        }

        return text[start..index];
    }

    private static string? ReadStorage(string text, int from)
    {
        for (var scan = from; scan < text.Length;)
        {
            if (TrySkipQuoted(text, scan, out int afterQuote))
            {
                scan = afterQuote;
                continue;
            }

            char character = text[scan];
            if (character == '(')
            {
                if (!TryReadParenthesized(text, scan, out _, out int closeIndex))
                {
                    return null;
                }

                scan = closeIndex + 1;
                continue;
            }

            if (IsIdentifierStart(character))
            {
                int start = scan;
                while (scan < text.Length && IsIdentifierPart(text[scan]))
                {
                    scan++;
                }

                string token = text[start..scan];
                if (string.Equals(token, "STORED", StringComparison.OrdinalIgnoreCase))
                {
                    return "STORED";
                }

                if (string.Equals(token, "VIRTUAL", StringComparison.OrdinalIgnoreCase))
                {
                    return "VIRTUAL";
                }

                continue;
            }

            scan++;
        }

        return null;
    }

    private static bool IsKeywordAt(string text, int index, string keyword, out int after)
    {
        after = index;
        if (index + keyword.Length > text.Length)
        {
            return false;
        }

        if (!text.AsSpan(index, keyword.Length).Equals(keyword.AsSpan(), StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (index > 0 && IsIdentifierPart(text[index - 1]))
        {
            return false;
        }

        int end = index + keyword.Length;
        if (end < text.Length && IsIdentifierPart(text[end]))
        {
            return false;
        }

        after = end;
        return true;
    }

    private static bool IsIdentifierStart(char character) =>
        char.IsLetter(character) || character is '_' or '$' or '#';

    private static bool IsIdentifierPart(char character) =>
        char.IsLetterOrDigit(character) || character is '_' or '$' or '#' or '@';

    private static bool TrySkipQuoted(string text, int index, out int next)
    {
        char first = text[index];
        if (first is '\'' or '"' or '`')
        {
            int scan = index + 1;
            while (scan < text.Length)
            {
                if (text[scan] == first)
                {
                    if (scan + 1 < text.Length && text[scan + 1] == first)
                    {
                        scan += 2;
                        continue;
                    }

                    next = scan + 1;
                    return true;
                }

                scan++;
            }

            next = text.Length;
            return true;
        }

        if (first == '[')
        {
            int close = text.IndexOf(']', index + 1);
            next = close < 0 ? text.Length : close + 1;
            return true;
        }

        next = index;
        return false;
    }
}
