using System.Globalization;
using System.Text;
using Scdms.Models;

namespace Scdms.Services;

/// <summary>
/// Pure SQL script generation for the export: table DDL, indexes, views and INSERT statements in a
/// chosen dialect, built from the metadata contract so primary keys, unique constraints, CHECK
/// expressions, foreign keys, defaults and auto-increment columns travel with the script.
/// </summary>
public static class SqlScriptWriter
{
    /// <summary>
    /// Orders tables so a table's foreign-key targets come first; tables inside a cycle (or whose
    /// target is outside the set) keep the alphabetical catalog order.
    /// </summary>
    /// <param name="tables">The table metadata to order.</param>
    /// <returns>The tables in creation order.</returns>
    public static IReadOnlyList<TableMetadata> OrderTablesByDependencies(IReadOnlyList<TableMetadata> tables)
    {
        ArgumentNullException.ThrowIfNull(tables);
        var byName = tables.ToDictionary(table => table.Name, StringComparer.OrdinalIgnoreCase);
        var remaining = tables.OrderBy(table => table.Name, StringComparer.OrdinalIgnoreCase).ToList();
        var emitted = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var ordered = new List<TableMetadata>(tables.Count);
        while (remaining.Count > 0)
        {
            TableMetadata next = remaining.FirstOrDefault(table =>
                    ReferencedTables(table, byName).All(emitted.Contains))
                ?? remaining[0];
            ordered.Add(next);
            emitted.Add(next.Name);
            remaining.Remove(next);
        }

        return ordered;
    }

    /// <summary>Gets the table names a table's foreign keys reference inside the exported set.</summary>
    /// <param name="table">The table metadata.</param>
    /// <param name="byName">The tables in the export.</param>
    /// <returns>Distinct referenced table names.</returns>
    public static IEnumerable<string> ReferencedTables(
        TableMetadata table,
        IReadOnlyDictionary<string, TableMetadata> byName)
    {
        ArgumentNullException.ThrowIfNull(table);
        ArgumentNullException.ThrowIfNull(byName);
        return table.Constraints
            .Where(constraint => string.Equals(constraint.Kind, "FOREIGN KEY", StringComparison.OrdinalIgnoreCase))
            .Select(constraint => constraint.ReferencedTable)
            .Where(name => !string.IsNullOrWhiteSpace(name)
                && byName.ContainsKey(name!)
                && !string.Equals(name, table.Name, StringComparison.OrdinalIgnoreCase))
            .Select(name => name!)
            .Distinct(StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>Gets the visible columns of a table in metadata order.</summary>
    /// <param name="table">The table metadata.</param>
    /// <returns>The columns a script can declare.</returns>
    public static IReadOnlyList<TableColumnMetadata> VisibleColumns(TableMetadata table)
    {
        ArgumentNullException.ThrowIfNull(table);
        return [.. table.Columns.Where(static column => !column.IsHidden)];
    }

    /// <summary>
    /// Gets the columns an <c>INSERT</c> may write: the visible columns minus the computed
    /// (<c>GENERATED ALWAYS AS (expr)</c>) columns, whose value the database derives itself.
    /// </summary>
    /// <param name="table">The table metadata.</param>
    /// <returns>The insertable columns in metadata order.</returns>
    public static IReadOnlyList<TableColumnMetadata> InsertableColumns(TableMetadata table)
    {
        ArgumentNullException.ThrowIfNull(table);
        return [.. table.Columns.Where(static column =>
            !column.IsHidden
            && !(column.IsGenerated && !string.IsNullOrWhiteSpace(column.GenerationExpression)))];
    }

    /// <summary>Builds the <c>CREATE TABLE</c> statement for one table in the chosen dialect.</summary>
    /// <param name="table">The table metadata.</param>
    /// <param name="dialect">The export dialect.</param>
    /// <returns>The statement, or an empty string when the table declares no visible column.</returns>
    public static string BuildCreateTable(TableMetadata table, SqlExportDialect dialect)
    {
        ArgumentNullException.ThrowIfNull(table);
        ArgumentNullException.ThrowIfNull(dialect);

        IReadOnlyList<TableColumnMetadata> columns = VisibleColumns(table);
        if (columns.Count == 0)
        {
            return string.Empty;
        }

        var visibleNames = new HashSet<string>(
            columns.Select(column => column.Name),
            StringComparer.OrdinalIgnoreCase);
        List<string> primaryKey = [.. table.PrimaryKeyColumns
            .Where(visibleNames.Contains)
            .Distinct(StringComparer.OrdinalIgnoreCase)];
        TableConstraintMetadata? namedPrimaryKey = table.Constraints.FirstOrDefault(constraint =>
            string.Equals(constraint.Kind, "PRIMARY KEY", StringComparison.OrdinalIgnoreCase)
            && constraint.IsDeclaredName
            && !string.IsNullOrWhiteSpace(constraint.Name));
        if (primaryKey.Count == 0 && namedPrimaryKey is { Columns.Count: > 0 })
        {
            primaryKey = [.. namedPrimaryKey.Columns.Where(visibleNames.Contains)];
        }

        string? inlineKey = primaryKey.Count == 1 && namedPrimaryKey is null ? primaryKey[0] : null;
        var clauses = new List<string>(columns.Count + 6);

        foreach (TableColumnMetadata column in columns)
        {
            if (column.IsGenerated && !string.IsNullOrWhiteSpace(column.GenerationExpression))
            {
                clauses.Add(BuildGeneratedColumnLine(column, dialect));
                continue;
            }

            var line = new StringBuilder("    ");
            bool isKeyColumn = primaryKey.Contains(column.Name, StringComparer.OrdinalIgnoreCase);
            bool isIdentity = column.IsIdentity && column.IsAutoIncrement;
            long identityStart = column.IdentityStart ?? 1;
            long identityIncrement = column.IdentityIncrement ?? 1;
            line.Append(dialect.QuoteIdentifier(column.Name))
                .Append(' ')
                .Append(isIdentity
                    ? dialect.IdentityTypeClause(column.DataType, identityStart, identityIncrement)
                    : dialect.TypeClause(column.DataType, column.IsAutoIncrement));
            if (!column.IsNullable || isKeyColumn)
            {
                line.Append(" NOT NULL");
            }

            if (column.IsAutoIncrement)
            {
                line.Append(dialect.IdentityAfterNull(isAutoIncrement: true));
            }

            if (inlineKey is not null && string.Equals(inlineKey, column.Name, StringComparison.OrdinalIgnoreCase))
            {
                line.Append(" PRIMARY KEY");
                if (!isIdentity)
                {
                    line.Append(dialect.IdentityAfterPrimaryKey(column.IsAutoIncrement));
                }
            }

            // SharpCoreDB spells an identity key as GENERATED {ALWAYS|BY DEFAULT} AS IDENTITY (...) after
            // the key, as its own round-trip script does (2.3.17, issue #874).
            if (isIdentity && dialect.Id == SqlExportDialect.Ansi)
            {
                string generation = string.Equals(column.IdentityGeneration, "ALWAYS", StringComparison.OrdinalIgnoreCase)
                    ? "ALWAYS"
                    : "BY DEFAULT";
                line.Append(" GENERATED ").Append(generation).Append(" AS IDENTITY (START WITH ")
                    .Append(identityStart.ToString(CultureInfo.InvariantCulture))
                    .Append(" INCREMENT BY ")
                    .Append(identityIncrement.ToString(CultureInfo.InvariantCulture))
                    .Append(')');
            }

            AppendDefault(line, column, dialect);
            clauses.Add(line.ToString());
        }

        if (primaryKey.Count > 1 || (primaryKey.Count > 0 && namedPrimaryKey is not null))
        {
            string prefix = namedPrimaryKey is null ? string.Empty : BuildConstraintPrefix(namedPrimaryKey.Name, dialect);
            clauses.Add($"    {prefix}PRIMARY KEY ({JoinIdentifiers(primaryKey, dialect)})");
        }

        foreach ((IReadOnlyList<string> uniqueColumns, string? name) in UniqueConstraintColumns(table, columns, visibleNames))
        {
            string prefix = name is null ? string.Empty : BuildConstraintPrefix(name, dialect);
            clauses.Add($"    {prefix}UNIQUE ({JoinIdentifiers(uniqueColumns, dialect)})");
        }

        foreach ((string check, string? name) in CheckExpressions(table))
        {
            string prefix = name is null ? string.Empty : BuildConstraintPrefix(name, dialect);
            clauses.Add($"    {prefix}CHECK ({dialect.Expression(check)})");
        }

        foreach (string foreignKey in ForeignKeyClauses(table, dialect, visibleNames))
        {
            clauses.Add(foreignKey);
        }

        var builder = new StringBuilder("CREATE TABLE ")
            .Append(dialect.QuoteQualifiedName(table.Name))
            .Append(" (\n");
        for (var index = 0; index < clauses.Count; index++)
        {
            builder.Append(clauses[index]).Append(index == clauses.Count - 1 ? "\n" : ",\n");
        }

        builder.Append(')');
        long? mysqlAutoIncrementStart = dialect.Id == SqlExportDialect.MySql ? FirstIdentityStart(columns) : null;
        if (mysqlAutoIncrementStart is { } autoIncrementStart)
        {
            builder.Append("\nAUTO_INCREMENT = ").Append(autoIncrementStart.ToString(CultureInfo.InvariantCulture));
        }

        builder.Append(';');
        return builder.ToString();
    }

    private static long? FirstIdentityStart(IReadOnlyList<TableColumnMetadata> columns)
    {
        foreach (TableColumnMetadata column in columns)
        {
            if (column.IsIdentity && column.IsAutoIncrement && (column.IdentityStart ?? 1) != 1)
            {
                return column.IdentityStart ?? 1;
            }
        }

        return null;
    }

    private static string BuildConstraintPrefix(string name, SqlExportDialect dialect) =>
        $"CONSTRAINT {dialect.QuoteIdentifier(name)} ";

    private static void AppendDefault(StringBuilder line, TableColumnMetadata column, SqlExportDialect dialect)
    {
        if (!string.IsNullOrWhiteSpace(column.DefaultExpression))
        {
            // An expression the engine evaluates per row (CURRENT_TIMESTAMP, …) is written verbatim.
            line.Append(" DEFAULT ").Append(dialect.Expression(column.DefaultExpression));
            return;
        }

        if (column.DefaultValue is not null)
        {
            line.Append(" DEFAULT ").Append(dialect.FormatDefaultValue(column.DefaultValue, column.DataType));
        }
    }

    /// <summary>
    /// Formats one computed column. SharpCoreDB, PostgreSQL and MySQL take the column's type before
    /// <c>GENERATED ALWAYS AS (…)</c>; a T-SQL computed column has no declared type and spells a stored
    /// one <c>PERSISTED</c>.
    /// </summary>
    private static string BuildGeneratedColumnLine(TableColumnMetadata column, SqlExportDialect dialect)
    {
        string name = dialect.QuoteIdentifier(column.Name);
        string expression = dialect.Expression(column.GenerationExpression!);
        string storage = string.IsNullOrWhiteSpace(column.GeneratedStorage)
            ? string.Empty
            : " " + column.GeneratedStorage.Trim().ToUpperInvariant();

        if (dialect.Id == SqlExportDialect.Tsql)
        {
            string persisted = string.Equals(storage, " VIRTUAL", StringComparison.Ordinal)
                ? string.Empty
                : " PERSISTED";
            return $"    {name} AS ({expression}){persisted}";
        }

        if (storage.Length == 0 && dialect.Id == SqlExportDialect.PostgreSql)
        {
            // PostgreSQL only accepts VIRTUAL from version 18; STORED is the portable spelling.
            storage = " STORED";
        }

        string typeClause = dialect.TypeClause(column.DataType, isAutoIncrement: false);
        return $"    {name} {typeClause} GENERATED ALWAYS AS ({expression}){storage}";
    }

    private static IEnumerable<(IReadOnlyList<string> Columns, string? Name)> UniqueConstraintColumns(
        TableMetadata table,
        IReadOnlyList<TableColumnMetadata> columns,
        HashSet<string> visibleNames)
    {
        var declaredNames = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (TableConstraintMetadata constraint in table.Constraints)
        {
            if (!string.Equals(constraint.Kind, "UNIQUE", StringComparison.OrdinalIgnoreCase)
                || !constraint.IsDeclaredName
                || string.IsNullOrWhiteSpace(constraint.Name))
            {
                continue;
            }

            List<string> resolvedConstraint = [.. constraint.Columns.Where(visibleNames.Contains)];
            if (resolvedConstraint.Count > 0)
            {
                declaredNames.TryAdd(string.Join("\u0001", resolvedConstraint), constraint.Name);
            }
        }

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var uniqueSets = new List<(IReadOnlyList<string> Columns, string? Name)>();
        foreach (IReadOnlyList<string> unique in table.UniqueConstraints)
        {
            List<string> resolved = [.. unique.Where(visibleNames.Contains)];
            if (resolved.Count > 0)
            {
                string key = string.Join("\u0001", resolved);
                if (seen.Add(key))
                {
                    uniqueSets.Add((resolved, declaredNames.GetValueOrDefault(key)));
                }
            }
        }

        // A single-column UNIQUE flag is the same constraint in a different shape; only add it when
        // the constraint list did not already describe it.
        foreach (TableColumnMetadata column in columns.Where(static column => column.IsUnique))
        {
            if (seen.Add(column.Name))
            {
                uniqueSets.Add(([column.Name], declaredNames.GetValueOrDefault(column.Name)));
            }
        }

        return uniqueSets;
    }

    private static string JoinIdentifiers(IReadOnlyList<string> identifiers, SqlExportDialect dialect) =>
        string.Join(", ", identifiers.Select(dialect.QuoteIdentifier));

    private static IEnumerable<(string Expression, string? Name)> CheckExpressions(TableMetadata table)
    {
        foreach (TableConstraintMetadata constraint in table.Constraints)
        {
            if (!string.Equals(constraint.Kind, "CHECK", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            string expression = NormalizeCheckExpression(constraint.Expression);
            if (expression.Length > 0)
            {
                string? name = constraint.IsDeclaredName && !string.IsNullOrWhiteSpace(constraint.Name)
                    ? constraint.Name
                    : null;
                yield return (expression, name);
            }
        }
    }

    /// <summary>Reduces a reported CHECK to the text between its parentheses, mirroring the engine's own generator.</summary>
    /// <param name="expression">The CHECK expression from metadata.</param>
    /// <returns>The bare expression.</returns>
    public static string NormalizeCheckExpression(string? expression)
    {
        string text = expression?.Trim() ?? string.Empty;
        if (text.StartsWith("CHECK", StringComparison.OrdinalIgnoreCase))
        {
            text = text["CHECK".Length..].Trim();
        }

        while (WrapsSingleParenthesizedExpression(text))
        {
            text = text[1..^1].Trim();
        }

        return text;
    }

    private static bool WrapsSingleParenthesizedExpression(string text)
    {
        if (text.Length < 2 || text[0] != '(' || text[^1] != ')')
        {
            return false;
        }

        int depth = 0;
        var index = 0;
        while (index < text.Length)
        {
            char character = text[index];
            if (character == '\'')
            {
                index++;
                while (index < text.Length)
                {
                    if (text[index] == '\'')
                    {
                        if (index + 1 < text.Length && text[index + 1] == '\'')
                        {
                            index += 2;
                            continue;
                        }

                        break;
                    }

                    index++;
                }
            }
            else if (character == '(')
            {
                depth++;
            }
            else if (character == ')')
            {
                depth--;
                if (depth == 0)
                {
                    return index == text.Length - 1;
                }
            }

            index++;
        }

        return false;
    }

    private static IEnumerable<string> ForeignKeyClauses(
        TableMetadata table,
        SqlExportDialect dialect,
        HashSet<string> visibleNames)
    {
        foreach (TableConstraintMetadata constraint in table.Constraints)
        {
            if (!string.Equals(constraint.Kind, "FOREIGN KEY", StringComparison.OrdinalIgnoreCase)
                || string.IsNullOrWhiteSpace(constraint.ReferencedTable))
            {
                continue;
            }

            List<string> columns = [.. constraint.Columns.Where(visibleNames.Contains)];
            if (columns.Count == 0)
            {
                continue;
            }

            string constraintPrefix = constraint.IsDeclaredName && !string.IsNullOrWhiteSpace(constraint.Name)
                ? BuildConstraintPrefix(constraint.Name, dialect)
                : string.Empty;
            var line = new StringBuilder("    ")
                .Append(constraintPrefix)
                .Append("FOREIGN KEY (")
                .Append(JoinIdentifiers(columns, dialect))
                .Append(") REFERENCES ")
                .Append(dialect.QuoteQualifiedName(constraint.ReferencedTable));
            List<string> referencedColumns = [.. constraint.ReferencedColumns.Where(static name => !string.IsNullOrWhiteSpace(name))];
            if (referencedColumns.Count > 0)
            {
                line.Append('(').Append(JoinIdentifiers(referencedColumns, dialect)).Append(')');
            }

            AppendAction(line, "ON DELETE", constraint.OnDelete);
            AppendAction(line, "ON UPDATE", constraint.OnUpdate);
            yield return line.ToString();
        }
    }

    private static void AppendAction(StringBuilder line, string keyword, string? action)
    {
        string normalized = (action ?? string.Empty).Trim().Replace("_", " ", StringComparison.Ordinal).ToUpperInvariant();
        if (normalized.Length == 0 || normalized is "NOACTION" or "NO ACTION")
        {
            return;
        }

        if (normalized is "SETNULL")
        {
            normalized = "SET NULL";
        }

        line.Append(' ').Append(keyword).Append(' ').Append(normalized);
    }

    /// <summary>
    /// Builds the <c>CREATE INDEX</c> statements for a table. The primary-key index is skipped (the
    /// key is already part of the table), and an index without a usable definition is skipped.
    /// </summary>
    /// <param name="table">The table metadata.</param>
    /// <param name="dialect">The export dialect.</param>
    /// <returns>One statement per declared index.</returns>
    public static IReadOnlyList<string> BuildIndexStatements(TableMetadata table, SqlExportDialect dialect)
    {
        ArgumentNullException.ThrowIfNull(table);
        ArgumentNullException.ThrowIfNull(dialect);

        var visibleNames = new HashSet<string>(
            VisibleColumns(table).Select(column => column.Name),
            StringComparer.OrdinalIgnoreCase);
        var statements = new List<string>();
        foreach (TableIndexMetadata index in table.IndexDefinitions)
        {
            if (index.IsPrimary)
            {
                continue;
            }

            string name = SqlExportDialect.UnquoteReportedName(index.Name);
            List<string> columns = [.. index.Columns
                .Select(static column => SqlExportDialect.UnquoteReportedName(column))
                .Where(visibleNames.Contains)
                .Distinct(StringComparer.OrdinalIgnoreCase)];
            if (name.Length == 0 || columns.Count == 0)
            {
                continue;
            }

            var statement = new StringBuilder("CREATE ");
            if (index.IsUnique)
            {
                statement.Append("UNIQUE ");
            }

            statement.Append("INDEX ").Append(dialect.QuoteIdentifier(name))
                .Append(" ON ").Append(dialect.QuoteQualifiedName(table.Name))
                .Append(" (").Append(JoinIdentifiers(columns, dialect)).Append(");");
            statements.Add(statement.ToString());
        }

        return statements;
    }

    /// <summary>
    /// Builds the <c>CREATE VIEW</c> statement for one view. Materialized views are emitted as
    /// materialized only for ANSI and PostgreSQL; T-SQL and MySQL get a plain view with a comment.
    /// </summary>
    /// <param name="view">The view metadata.</param>
    /// <param name="dialect">The export dialect.</param>
    /// <returns>The statement and an optional note, or both <see langword="null"/> when no definition is exposed.</returns>
    public static (string? Statement, string? Note) BuildViewStatement(TableMetadata view, SqlExportDialect dialect)
    {
        ArgumentNullException.ThrowIfNull(view);
        ArgumentNullException.ThrowIfNull(dialect);

        string definition = (view.Definition ?? string.Empty).Trim().TrimEnd(';').Trim();
        if (definition.Length == 0)
        {
            return (
                null,
                $"-- View {dialect.QuoteQualifiedName(view.Name)}: the active connection does not expose its defining SELECT; recreate it from a query tab.");
        }

        bool materialized = view.IsMaterialized;
        string? note = null;
        if (materialized && dialect.Id is not (SqlExportDialect.Ansi or SqlExportDialect.PostgreSql))
        {
            materialized = false;
            note = $"-- View {dialect.QuoteQualifiedName(view.Name)} is a SharpCoreDB materialized view; {dialect.DisplayName} has no materialized views, so it is created as a plain view.";
        }

        string statement = $"CREATE {(materialized ? "MATERIALIZED " : string.Empty)}VIEW "
            + $"{dialect.QuoteQualifiedName(view.Name)} AS {definition};";
        return (statement, note);
    }

    /// <summary>
    /// Builds the <c>CREATE SEQUENCE</c> statement for one sequence (SharpCoreDB 2.3.17, issue #874).
    /// ANSI, PostgreSQL and T-SQL share the standard spelling; MySQL has no sequences, so it gets a
    /// comment instead. The last handed-out value travels as a trailing comment, so the declared
    /// definition stays what the script recreates.
    /// </summary>
    /// <param name="sequence">The sequence metadata.</param>
    /// <param name="dialect">The export dialect.</param>
    /// <returns>The statement (or <see langword="null"/> with a note when the dialect cannot express it).</returns>
    public static (string? Statement, string? Note) BuildSequenceStatement(
        SequenceMetadata sequence,
        SqlExportDialect dialect)
    {
        ArgumentNullException.ThrowIfNull(sequence);
        ArgumentNullException.ThrowIfNull(dialect);

        if (dialect.Id == SqlExportDialect.MySql)
        {
            return (
                null,
                $"-- Sequence {dialect.QuoteQualifiedName(sequence.Name)} is SharpCoreDB-specific; MySQL has no sequences.");
        }

        string statement = $"CREATE SEQUENCE {dialect.QuoteQualifiedName(sequence.Name)} START WITH "
            + $"{sequence.StartWith.ToString(CultureInfo.InvariantCulture)} INCREMENT BY "
            + $"{sequence.IncrementBy.ToString(CultureInfo.InvariantCulture)};";
        if (sequence.CurrentValue is { } currentValue)
        {
            statement += $" -- last value {currentValue.ToString(CultureInfo.InvariantCulture)}";
        }

        return (statement, null);
    }

    private static readonly string[] BuiltInSchemas = ["public", "information_schema", "pg_catalog"];

    /// <summary>
    /// Gets whether a schema is one the engine reports but an export script never creates
    /// (<c>public</c>, <c>information_schema</c> and <c>pg_catalog</c>).
    /// </summary>
    /// <param name="schema">The schema name.</param>
    /// <returns><see langword="true"/> for a built-in schema.</returns>
    public static bool IsBuiltInSchema(string schema) =>
        BuiltInSchemas.Contains(schema, StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Builds the <c>CREATE SCHEMA</c> statement for one schema (SharpCoreDB 2.3.17, issue #874). ANSI,
    /// PostgreSQL and T-SQL share the standard spelling; MySQL treats a schema as a database, so it gets
    /// a comment instead.
    /// </summary>
    /// <param name="schema">The schema name.</param>
    /// <param name="dialect">The export dialect.</param>
    /// <returns>The statement, or <see langword="null"/> with a note when the dialect has no schema DDL.</returns>
    public static (string? Statement, string? Note) BuildSchemaStatement(string schema, SqlExportDialect dialect)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(schema);
        ArgumentNullException.ThrowIfNull(dialect);
        if (dialect.Id == SqlExportDialect.MySql)
        {
            return (
                null,
                $"-- Schema {dialect.QuoteIdentifier(schema)}: MySQL treats a schema as a database; create and select it before importing.");
        }

        return ($"CREATE SCHEMA {dialect.QuoteIdentifier(schema)};", null);
    }

    /// <summary>Builds one <c>INSERT</c> statement for a row.</summary>
    /// <param name="tableName">The table.</param>
    /// <param name="columns">The column list, in SELECT order.</param>
    /// <param name="values">The row values, parallel to <paramref name="columns"/>.</param>
    /// <param name="dialect">The export dialect.</param>
    /// <returns>The statement.</returns>
    public static string BuildInsertStatement(
        string tableName,
        IReadOnlyList<TableColumnMetadata> columns,
        IReadOnlyList<object?> values,
        SqlExportDialect dialect)
    {
        ArgumentNullException.ThrowIfNull(tableName);
        ArgumentNullException.ThrowIfNull(columns);
        ArgumentNullException.ThrowIfNull(values);
        ArgumentNullException.ThrowIfNull(dialect);

        var builder = new StringBuilder("INSERT INTO ")
            .Append(dialect.QuoteQualifiedName(tableName))
            .Append(" (")
            .Append(string.Join(", ", columns.Select(column => dialect.QuoteIdentifier(column.Name))))
            .Append(')');
        // SharpCoreDB 2.3.17 enforces PostgreSQL's rule for an explicit key of an ALWAYS identity column,
        // so the ANSI restore script needs the overriding clause; T-SQL uses SET IDENTITY_INSERT and
        // PostgreSQL is exported as BY DEFAULT.
        if (dialect.Id == SqlExportDialect.Ansi
            && columns.Any(static column => column.IsIdentity && column.IsAutoIncrement
                && string.Equals(column.IdentityGeneration, "ALWAYS", StringComparison.OrdinalIgnoreCase)))
        {
            builder.Append(" OVERRIDING SYSTEM VALUE");
        }

        builder.Append(" VALUES (");
        for (var index = 0; index < columns.Count; index++)
        {
            if (index > 0)
            {
                builder.Append(", ");
            }

            object? value = index < values.Count ? values[index] : null;
            builder.Append(dialect.FormatValue(value, columns[index].DataType));
        }

        builder.Append(");");
        return builder.ToString();
    }

    /// <summary>
    /// Builds the <c>SELECT</c> that reads one table's rows for the export against SharpCoreDB
    /// (always double-quoted identifiers, ordered by the primary key or the first visible column).
    /// </summary>
    /// <param name="table">The table metadata.</param>
    /// <returns>The SELECT statement.</returns>
    public static string BuildSelectSql(TableMetadata table)
    {
        ArgumentNullException.ThrowIfNull(table);
        IReadOnlyList<TableColumnMetadata> columns = InsertableColumns(table);
        if (columns.Count == 0)
        {
            return string.Empty;
        }

        var visibleNames = new HashSet<string>(
            columns.Select(column => column.Name),
            StringComparer.OrdinalIgnoreCase);
        List<string> orderColumns = [.. table.PrimaryKeyColumns.Where(visibleNames.Contains)];
        if (orderColumns.Count == 0)
        {
            orderColumns.Add(columns[0].Name);
        }

        return "SELECT "
            + string.Join(", ", columns.Select(column => QuoteSourceIdentifier(column.Name)))
            + " FROM " + QuoteQualifiedSourceIdentifier(table.Name)
            + " ORDER BY " + string.Join(", ", orderColumns.Select(QuoteSourceIdentifier));
    }

    /// <summary>Gets whether the table has an auto-increment column that needs identity-insert handling.</summary>
    /// <param name="table">The table metadata.</param>
    /// <returns><see langword="true"/> when a visible auto-increment column exists.</returns>
    public static bool HasAutoIncrementColumn(TableMetadata table)
    {
        ArgumentNullException.ThrowIfNull(table);
        return VisibleColumns(table).Any(static column => column.IsAutoIncrement);
    }

    private static string QuoteSourceIdentifier(string identifier) =>
        string.Concat("\"", identifier.Replace("\"", "\"\"", StringComparison.Ordinal), "\"");

    /// <summary>Quotes a schema-qualified source name part by part for a SharpCoreDB SELECT (2.3.17).</summary>
    private static string QuoteQualifiedSourceIdentifier(string name)
    {
        int dot = name.IndexOf('.');
        return dot > 0 && dot < name.Length - 1
            ? QuoteSourceIdentifier(name[..dot]) + "." + QuoteSourceIdentifier(name[(dot + 1)..])
            : QuoteSourceIdentifier(name);
    }
}