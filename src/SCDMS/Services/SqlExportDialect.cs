using System.Globalization;
using System.Text;

namespace Scdms.Services;

/// <summary>
/// One SQL export dialect: how identifiers are quoted, SharpCoreDB column types map to the target
/// engine, how literals and values are written and where an identity column clause is placed. The
/// dialect is a pure formatter, so every mapping is unit-testable without a database.
/// </summary>
public sealed class SqlExportDialect
{
    public const string Ansi = "ansi";
    public const string Tsql = "tsql";
    public const string PostgreSql = "postgresql";
    public const string MySql = "mysql";

    private static readonly string[] Supported = [Ansi, Tsql, PostgreSql, MySql];

    private SqlExportDialect(string id) => Id = id;

    /// <summary>Gets the dialect id used in requests and file names.</summary>
    public string Id { get; }

    /// <summary>Gets the human-readable dialect name written into the script header.</summary>
    public string DisplayName => Id switch
    {
        Tsql => "T-SQL (SQL Server)",
        PostgreSql => "PostgreSQL",
        MySql => "MySQL",
        _ => "ANSI SQL (SharpCoreDB)"
    };

    /// <summary>Gets whether statements are followed by a client batch separator (<c>GO</c>).</summary>
    public bool UsesBatchSeparator => Id == Tsql;

    /// <summary>Gets the batch separator line, or an empty string when the dialect has none.</summary>
    public string BatchSeparator => UsesBatchSeparator ? "GO" : string.Empty;

    /// <summary>Gets the supported dialect ids.</summary>
    public static IReadOnlyList<string> SupportedIds => Supported;

    /// <summary>Parses a dialect id (case-insensitive), or throws with the supported list.</summary>
    /// <param name="value">Dialect id from a request or a file name.</param>
    /// <returns>The dialect.</returns>
    public static SqlExportDialect Parse(string? value)
    {
        string id = (value ?? string.Empty).Trim().ToLowerInvariant();
        return id switch
        {
            Ansi => new SqlExportDialect(Ansi),
            Tsql => new SqlExportDialect(Tsql),
            PostgreSql => new SqlExportDialect(PostgreSql),
            MySql => new SqlExportDialect(MySql),
            _ => throw new ArgumentException(
                $"Unsupported SQL dialect '{value}'. Use {string.Join(", ", Supported)}.")
        };
    }

    /// <summary>Quotes an identifier the way this dialect expects.</summary>
    /// <param name="identifier">The unquoted identifier.</param>
    /// <returns>The quoted identifier.</returns>
    public string QuoteIdentifier(string identifier)
    {
        ArgumentNullException.ThrowIfNull(identifier);
        return Id switch
        {
            Tsql => "[" + identifier.Replace("]", "]]", StringComparison.Ordinal) + "]",
            MySql => "`" + identifier.Replace("`", "``", StringComparison.Ordinal) + "`",
            _ => "\"" + identifier.Replace("\"", "\"\"", StringComparison.Ordinal) + "\""
        };
    }

    /// <summary>
    /// Quotes a possibly schema-qualified name part by part, so <c>sales.orders</c> becomes
    /// <c>"sales"."orders"</c> instead of one quoted identifier holding a dot (SharpCoreDB 2.3.17
    /// reads <c>sales.orders</c> as schema <c>sales</c> + table <c>orders</c>, issue #874).
    /// </summary>
    /// <param name="name">The canonical name, possibly schema-qualified.</param>
    /// <returns>The quoted, dotted name.</returns>
    public string QuoteQualifiedName(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        return string.Join('.', name.Split('.').Select(QuoteIdentifier));
    }

    /// <summary>
    /// Unquotes a name the engine reported with surrounding double quotes (SharpCoreDB 2.3.15 and
    /// older quote declared index names and columns in the local <c>information_schema.indexes</c>
    /// view; 2.3.16 strips them, #778), so it can be re-quoted for the export dialect.
    /// </summary>
    /// <param name="name">The name as reported.</param>
    /// <returns>The bare identifier.</returns>
    public static string UnquoteReportedName(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        string trimmed = name.Trim();
        if (trimmed.Length >= 2 && trimmed[0] == '"' && trimmed[^1] == '"')
        {
            return trimmed[1..^1].Replace("\"\"", "\"", StringComparison.Ordinal);
        }

        return trimmed;
    }

    /// <summary>Maps a SharpCoreDB column type name to the dialect's SQL type.</summary>
    /// <param name="sharpCoreDbType">SQL or CLR-style type name from the metadata contract.</param>
    /// <returns>The target type name.</returns>
    public string MapType(string? sharpCoreDbType)
    {
        string family = TypeFamily(sharpCoreDbType);
        return Id switch
        {
            Tsql => family switch
            {
                "bigint" => "BIGINT",
                "text" => "NVARCHAR(MAX)",
                "real" => "FLOAT",
                "decimal" => "DECIMAL(18,6)",
                "boolean" => "BIT",
                "blob" => "VARBINARY(MAX)",
                "datetime" => "DATETIME2",
                "guid" => "UNIQUEIDENTIFIER",
                "ulid" => "CHAR(26)",
                "rowref" => "NVARCHAR(64)",
                "vector" => "NVARCHAR(MAX)",
                _ => "INT"
            },
            PostgreSql => family switch
            {
                "bigint" => "bigint",
                "text" => "text",
                "real" => "real",
                "decimal" => "numeric",
                "boolean" => "boolean",
                "blob" => "bytea",
                "datetime" => "timestamp",
                "guid" => "uuid",
                "ulid" => "char(26)",
                "rowref" => "text",
                "vector" => "real[]",
                _ => "integer"
            },
            MySql => family switch
            {
                "bigint" => "BIGINT",
                "text" => "LONGTEXT",
                "real" => "DOUBLE",
                "decimal" => "DECIMAL(18,6)",
                "boolean" => "TINYINT(1)",
                "blob" => "LONGBLOB",
                "datetime" => "DATETIME",
                "guid" => "CHAR(36)",
                "ulid" => "CHAR(26)",
                "rowref" => "VARCHAR(64)",
                "vector" => "LONGTEXT",
                _ => "INT"
            },
            _ => family switch
            {
                "bigint" => "BIGINT",
                "text" => "TEXT",
                "real" => "REAL",
                "decimal" => "DECIMAL",
                "boolean" => "BOOLEAN",
                "blob" => "BLOB",
                "datetime" => "DATETIME",
                "guid" => "GUID",
                "ulid" => "ULID",
                "rowref" => "ROWREF",
                "vector" => "VECTOR",
                _ => "INTEGER"
            }
        };
    }

    /// <summary>Gets the type clause, including an identity suffix where the dialect places it after the type.</summary>
    /// <param name="sharpCoreDbType">SharpCoreDB column type.</param>
    /// <param name="isAutoIncrement">Whether the column is the engine's AUTOINCREMENT key.</param>
    /// <returns>The type clause for a column definition.</returns>
    public string TypeClause(string? sharpCoreDbType, bool isAutoIncrement)
    {
        string mapped = MapType(sharpCoreDbType);
        if (!isAutoIncrement)
        {
            return mapped;
        }

        return Id switch
        {
            Tsql => mapped + " IDENTITY(1,1)",
            PostgreSql => mapped + " GENERATED BY DEFAULT AS IDENTITY",
            _ => mapped
        };
    }

    /// <summary>
    /// Gets the type clause for an identity column with declared seed and increment (SharpCoreDB
    /// 2.3.17, issue #874). T-SQL spells <c>IDENTITY(seed, step)</c>; PostgreSQL keeps
    /// <c>BY DEFAULT</c> so exported rows can be inserted, with the declared <c>START WITH</c> and
    /// <c>INCREMENT BY</c> options; MySQL and SharpCoreDB carry the generation clause outside the type.
    /// </summary>
    /// <param name="sharpCoreDbType">SharpCoreDB column type.</param>
    /// <param name="start">The declared <c>START WITH</c> value.</param>
    /// <param name="increment">The declared <c>INCREMENT BY</c> value.</param>
    /// <returns>The type clause for an identity column definition.</returns>
    public string IdentityTypeClause(string? sharpCoreDbType, long start, long increment)
    {
        string mapped = MapType(sharpCoreDbType);
        return Id switch
        {
            Tsql => mapped + " IDENTITY("
                + start.ToString(CultureInfo.InvariantCulture) + ","
                + increment.ToString(CultureInfo.InvariantCulture) + ")",
            PostgreSql => mapped + " GENERATED BY DEFAULT AS IDENTITY (START WITH "
                + start.ToString(CultureInfo.InvariantCulture) + " INCREMENT BY "
                + increment.ToString(CultureInfo.InvariantCulture) + ")",
            _ => mapped
        };
    }

    /// <summary>Gets the identity clause written after <c>NOT NULL</c> (MySQL places AUTO_INCREMENT there).</summary>
    /// <param name="isAutoIncrement">Whether the column is the engine's AUTOINCREMENT key.</param>
    /// <returns>The clause, or an empty string.</returns>
    public string IdentityAfterNull(bool isAutoIncrement) =>
        isAutoIncrement && Id == MySql ? " AUTO_INCREMENT" : string.Empty;

    /// <summary>Gets the identity clause written after an inline <c>PRIMARY KEY</c> (SharpCoreDB syntax).</summary>
    /// <param name="isAutoIncrement">Whether the column is the engine's AUTOINCREMENT key.</param>
    /// <returns>The clause, or an empty string.</returns>
    public string IdentityAfterPrimaryKey(bool isAutoIncrement) =>
        isAutoIncrement && Id == Ansi ? " AUTOINCREMENT" : string.Empty;

    /// <summary>Normalizes a SharpCoreDB type name into a small canonical family.</summary>
    /// <param name="sharpCoreDbType">SQL or CLR-style type name.</param>
    /// <returns>One of bigint, text, real, decimal, boolean, blob, datetime, guid, ulid, rowref, vector or integer.</returns>
    public static string TypeFamily(string? sharpCoreDbType)
    {
        string type = (sharpCoreDbType ?? string.Empty).Trim().ToUpperInvariant();
        if (type.Length == 0)
        {
            return "text";
        }

        if (type.StartsWith("BIGINT", StringComparison.Ordinal)
            || type.StartsWith("INT8", StringComparison.Ordinal)
            || type == "LONG")
        {
            return "bigint";
        }

        if (type.StartsWith("INT", StringComparison.Ordinal)
            || type.StartsWith("SMALLINT", StringComparison.Ordinal)
            || type.StartsWith("TINYINT", StringComparison.Ordinal)
            || type.StartsWith("MEDIUMINT", StringComparison.Ordinal))
        {
            return "integer";
        }

        if (type.StartsWith("REAL", StringComparison.Ordinal)
            || type.StartsWith("DOUBLE", StringComparison.Ordinal)
            || type.StartsWith("FLOAT", StringComparison.Ordinal))
        {
            return "real";
        }

        if (type.StartsWith("DECIMAL", StringComparison.Ordinal)
            || type.StartsWith("NUMERIC", StringComparison.Ordinal)
            || type.StartsWith("NUMBER", StringComparison.Ordinal))
        {
            return "decimal";
        }

        if (type.StartsWith("BOOL", StringComparison.Ordinal))
        {
            return "boolean";
        }

        if (type.StartsWith("BLOB", StringComparison.Ordinal)
            || type.StartsWith("BYTEA", StringComparison.Ordinal)
            || type.StartsWith("BINARY", StringComparison.Ordinal)
            || type.StartsWith("VARBINARY", StringComparison.Ordinal))
        {
            return "blob";
        }

        if (type.StartsWith("DATETIME", StringComparison.Ordinal)
            || type.StartsWith("DATE", StringComparison.Ordinal)
            || type.StartsWith("TIME", StringComparison.Ordinal)
            || type.StartsWith("TIMESTAMP", StringComparison.Ordinal))
        {
            return "datetime";
        }

        if (type.StartsWith("GUID", StringComparison.Ordinal) || type.StartsWith("UUID", StringComparison.Ordinal))
        {
            return "guid";
        }

        if (type.StartsWith("ULID", StringComparison.Ordinal))
        {
            return "ulid";
        }

        if (type.StartsWith("ROWREF", StringComparison.Ordinal))
        {
            return "rowref";
        }

        if (type.StartsWith("VECTOR", StringComparison.Ordinal))
        {
            return "vector";
        }

        return "text";
    }

    /// <summary>Quotes a string literal for this dialect (T-SQL uses an <c>N</c> prefix for Unicode).</summary>
    /// <param name="value">The raw string.</param>
    /// <returns>The quoted literal.</returns>
    public string QuoteStringLiteral(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        string escaped = value.Replace("'", "''", StringComparison.Ordinal);
        return Id == Tsql ? $"N'{escaped}'" : $"'{escaped}'";
    }

    /// <summary>Formats a boolean literal for this dialect.</summary>
    /// <param name="value">The boolean value.</param>
    /// <returns><c>TRUE</c>/<c>FALSE</c> for ANSI and PostgreSQL, <c>1</c>/<c>0</c> for T-SQL and MySQL.</returns>
    public string BooleanLiteral(bool value)
    {
        if (Id is Ansi or PostgreSql)
        {
            return value ? "TRUE" : "FALSE";
        }

        return value ? "1" : "0";
    }

    /// <summary>Formats a binary literal for this dialect.</summary>
    /// <param name="value">The raw bytes.</param>
    /// <returns>The dialect's binary literal.</returns>
    public string BinaryLiteral(byte[] value)
    {
        ArgumentNullException.ThrowIfNull(value);
        string hex = Convert.ToHexString(value);
        return Id switch
        {
            Tsql => "0x" + hex,
            PostgreSql => "'\\x" + hex.ToLowerInvariant() + "'",
            _ => "X'" + hex + "'"
        };
    }

    /// <summary>
    /// Formats one row value as a SQL literal. The value comes from a typed data reader, so numbers,
    /// booleans, bytes, dates and strings keep their meaning instead of being compared as text.
    /// </summary>
    /// <param name="value">The CLR value read from the engine.</param>
    /// <param name="sharpCoreDbType">The column's SharpCoreDB type, used for ambiguous text values.</param>
    /// <returns>The SQL literal.</returns>
    public string FormatValue(object? value, string? sharpCoreDbType)
    {
        return value switch
        {
            null or DBNull => "NULL",
            bool boolean => BooleanLiteral(boolean),
            byte[] bytes => BinaryLiteral(bytes),
            sbyte or byte or short or ushort or int or uint or long or ulong or decimal =>
                Convert.ToString(value, CultureInfo.InvariantCulture) ?? "NULL",
            float single when float.IsFinite(single) => single.ToString("R", CultureInfo.InvariantCulture),
            double number when double.IsFinite(number) => number.ToString("R", CultureInfo.InvariantCulture),
            float or double => QuoteStringLiteral(Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty),
            DateTime dateTime => QuoteStringLiteral(dateTime.ToString("O", CultureInfo.InvariantCulture)),
            DateTimeOffset offset => QuoteStringLiteral(offset.ToString("O", CultureInfo.InvariantCulture)),
            DateOnly date => QuoteStringLiteral(date.ToString("O", CultureInfo.InvariantCulture)),
            TimeOnly time => QuoteStringLiteral(time.ToString("O", CultureInfo.InvariantCulture)),
            Guid guid => QuoteStringLiteral(guid.ToString("D")),
            string text when TypeFamily(sharpCoreDbType) == "boolean" && bool.TryParse(text, out bool parsed) =>
                BooleanLiteral(parsed),
            string text => QuoteStringLiteral(text),
            _ => QuoteStringLiteral(Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty)
        };
    }

    /// <summary>
    /// Formats a column's default value (reported as text by the metadata contract) for a
    /// <c>DEFAULT</c> clause: numeric defaults stay numeric, boolean defaults become the dialect's
    /// boolean literal and everything else is quoted as a string.
    /// </summary>
    /// <param name="defaultValue">Default value text from metadata.</param>
    /// <param name="sharpCoreDbType">The column's SharpCoreDB type.</param>
    /// <returns>The formatted default literal.</returns>
    public string FormatDefaultValue(string defaultValue, string? sharpCoreDbType)
    {
        ArgumentNullException.ThrowIfNull(defaultValue);
        string family = TypeFamily(sharpCoreDbType);
        if (family == "boolean")
        {
            if (defaultValue is "1" or "true" or "TRUE")
            {
                return BooleanLiteral(true);
            }

            if (defaultValue is "0" or "false" or "FALSE")
            {
                return BooleanLiteral(false);
            }
        }

        if (family is "integer" or "bigint" or "real" or "decimal"
            && decimal.TryParse(defaultValue, NumberStyles.Number, CultureInfo.InvariantCulture, out _))
        {
            return defaultValue;
        }

        return QuoteStringLiteral(defaultValue);
    }

    /// <summary>
    /// Re-quotes double-quoted identifiers inside a CHECK expression for this dialect, leaving string
    /// literals untouched. An expression without double-quoted identifiers comes back unchanged.
    /// </summary>
    /// <param name="expression">The engine's CHECK expression.</param>
    /// <returns>The expression with this dialect's identifier quoting.</returns>
    public string Expression(string expression)
    {
        ArgumentNullException.ThrowIfNull(expression);
        if (Id is Ansi or PostgreSql)
        {
            return expression;
        }

        var builder = new StringBuilder(expression.Length);
        var index = 0;
        while (index < expression.Length)
        {
            char character = expression[index];
            if (character == '\'')
            {
                // Copy a string literal verbatim, respecting the doubled-quote escape.
                builder.Append(character);
                index++;
                while (index < expression.Length)
                {
                    builder.Append(expression[index]);
                    if (expression[index] == '\'')
                    {
                        if (index + 1 < expression.Length && expression[index + 1] == '\'')
                        {
                            builder.Append(expression[index + 1]);
                            index += 2;
                            continue;
                        }

                        index++;
                        break;
                    }

                    index++;
                }

                continue;
            }

            if (character == '"')
            {
                var inner = new StringBuilder();
                index++;
                while (index < expression.Length)
                {
                    if (expression[index] == '"')
                    {
                        if (index + 1 < expression.Length && expression[index + 1] == '"')
                        {
                            inner.Append('"');
                            index += 2;
                            continue;
                        }

                        index++;
                        break;
                    }

                    inner.Append(expression[index]);
                    index++;
                }

                builder.Append(QuoteIdentifier(inner.ToString()));
                continue;
            }

            builder.Append(character);
            index++;
        }

        return builder.ToString();
    }
}