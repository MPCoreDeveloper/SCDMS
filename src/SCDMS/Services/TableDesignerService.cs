using System.Globalization;
using System.Text;
using Scdms.Models;

namespace Scdms.Services;

/// <summary>
/// Validates a table design and turns it into the same DDL shape SharpCoreDB's own
/// <c>GetCreateTableScript</c> round-trips (issue #574): a single-column primary key, AUTOINCREMENT,
/// DEFAULT and single-column CHECKs inline; a composite primary key, UNIQUE constraints and FOREIGN KEYs
/// as table constraints; followed by CREATE INDEX statements. The preview is read-only;
/// <see cref="CreateAsync"/> runs the generated script through the shared execution pipeline so the
/// active connection (local or gRPC) and Safe Mode stay the single source of truth.
/// </summary>
public sealed class TableDesignerService(
    IMetadataService metadataService,
    IViewerQueryService queryService) : ITableDesignerService
{
    /// <summary>Longest table, column and index name the designer accepts.</summary>
    public const int MaxIdentifierLength = 64;

    /// <summary>The SQL type names the designer offers, mapped 1:1 to the engine's DataType names.</summary>
    public static readonly IReadOnlyList<string> AllowedTypes =
    [
        "INTEGER", "BIGINT", "TEXT", "REAL", "DECIMAL", "BOOLEAN", "BLOB",
        "DATETIME", "GUID", "ULID", "ROWREF", "VECTOR"
    ];

    private static readonly string[] AllowedActions = ["NO ACTION", "CASCADE", "SET NULL", "RESTRICT"];

    private readonly IMetadataService _metadataService = metadataService;
    private readonly IViewerQueryService _queryService = queryService;

    /// <inheritdoc />
    public async Task<TableDesignPreview> PreviewAsync(
        TableDesignRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return await BuildAsync(request, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<TableDesignOutcome> CreateAsync(
        TableDesignRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        TableDesignPreview preview = await BuildAsync(request, cancellationToken).ConfigureAwait(false);
        if (!preview.IsValid)
        {
            return new TableDesignOutcome
            {
                Success = false,
                TableName = preview.TableName,
                Errors = preview.Errors,
                Error = preview.Errors.Count > 0
                    ? string.Join(" ", preview.Errors)
                    : "The table design has nothing to create."
            };
        }

        try
        {
            QueryExecutionResult result = await _queryService
                .ExecuteAsync(
                    new QueryExecutionRequest
                    {
                        Sql = preview.Sql,
                        ConfirmDestructive = false
                    },
                    cancellationToken)
                .ConfigureAwait(false);
            return new TableDesignOutcome
            {
                Success = true,
                TableName = preview.TableName,
                ExecutedStatements = Math.Max(result.StatementCount, preview.Statements.Count),
                DurationMs = result.ExecutionTimeMs
            };
        }
        catch (SafeModeViolationException)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidOperationException or TimeoutException)
        {
            // The engine refused the script (for example a CHECK expression it cannot parse): report it as a
            // failed outcome so the browser shows the reason next to the design instead of a bare 400.
            return new TableDesignOutcome
            {
                Success = false,
                TableName = preview.TableName,
                Error = exception.Message
            };
        }
    }

    private async Task<TableDesignPreview> BuildAsync(TableDesignRequest request, CancellationToken cancellationToken)
    {
        List<string> errors = [];

        // Tables and views share the namespace an index name also lives in; procedures and sequences do not.
        var existingNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (DatabaseObjectMetadata item in await _metadataService.GetObjectsAsync(cancellationToken).ConfigureAwait(false))
        {
            if (!string.Equals(item.Kind, DatabaseObjectKinds.Procedure, StringComparison.OrdinalIgnoreCase)
                && !string.Equals(item.Kind, DatabaseObjectKinds.Sequence, StringComparison.OrdinalIgnoreCase))
            {
                existingNames.Add(item.Name);
            }
        }

        string tableName = (request.TableName ?? string.Empty).Trim();
        _ = ValidateIdentifier(tableName, "Table name", errors);
        if (tableName.Length > 0 && existingNames.Contains(tableName))
        {
            errors.Add($"An object named '{tableName}' already exists; choose another table name.");
        }

        List<NormalizedColumn> columns = NormalizeColumns(request.Columns, errors, out HashSet<string> columnNames);
        List<string> primaryKey = ResolvePrimaryKey(request.PrimaryKeyColumns, columns, errors);
        ValidateAutoIncrement(columns, primaryKey, errors);
        List<NormalizedForeignKey> foreignKeys = await NormalizeForeignKeysAsync(
                request.ForeignKeys, columns, columnNames, existingNames, errors, cancellationToken)
            .ConfigureAwait(false);
        List<NormalizedIndex> indexes = NormalizeIndexes(request.Indexes, columns, existingNames, tableName, errors);

        IReadOnlyList<string> statements = [];
        string sql = tableName.Length > 0 && columns.Count > 0
            ? BuildSql(tableName, columns, primaryKey, foreignKeys, indexes, out statements)
            : string.Empty;

        return new TableDesignPreview
        {
            TableName = tableName,
            Statements = statements,
            Sql = sql,
            Errors = errors
        };
    }

    private static List<NormalizedColumn> NormalizeColumns(
        IReadOnlyList<TableDesignColumn>? requested,
        List<string> errors,
        out HashSet<string> columnNames)
    {
        var columns = new List<NormalizedColumn>();
        columnNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        IReadOnlyList<TableDesignColumn> source = requested ?? [];
        for (var index = 0; index < source.Count; index++)
        {
            TableDesignColumn? column = source[index];
            if (column is null || IsBlankColumn(column))
            {
                continue;
            }

            string number = (index + 1).ToString(CultureInfo.InvariantCulture);
            string name = (column.Name ?? string.Empty).Trim();
            if (ValidateIdentifier(name, $"Column {number} name", errors))
            {
                if (string.Equals(name, "_rowid", StringComparison.OrdinalIgnoreCase))
                {
                    errors.Add($"Column {number} is named '_rowid', which the engine reserves for its row locator.");
                }

                if (!columnNames.Add(name))
                {
                    errors.Add($"Column '{name}' is declared more than once.");
                }
            }

            string rawType = (column.DataType ?? string.Empty).Trim().ToUpperInvariant();
            string? knownType = AllowedTypes.FirstOrDefault(allowed =>
                string.Equals(allowed, rawType, StringComparison.Ordinal));
            if (knownType is null)
            {
                errors.Add(
                    $"Column '{name}' has unsupported type '{(column.DataType ?? string.Empty).Trim()}'. "
                    + $"Use one of: {string.Join(", ", AllowedTypes)}.");
            }

            string? defaultFragment = NormalizeFragment(column.Default);
            if (defaultFragment is not null && ValidateSqlFragment(defaultFragment) is { } defaultError)
            {
                errors.Add($"Column '{name}' default {defaultError}");
            }

            string? checkFragment = NormalizeFragment(column.Check);
            if (checkFragment is not null && ValidateSqlFragment(checkFragment) is { } checkError)
            {
                errors.Add($"Column '{name}' CHECK {checkError}");
            }

            string? generatedExpression = NormalizeFragment(column.GeneratedExpression);
            string? generatedStorage = null;
            if (generatedExpression is not null)
            {
                if (ValidateSqlFragment(generatedExpression) is { } generatedError)
                {
                    errors.Add($"Column '{name}' generation expression {generatedError}");
                }

                string rawStorage = (column.GeneratedStorage ?? string.Empty).Trim().ToUpperInvariant();
                if (rawStorage.Length == 0)
                {
                    generatedStorage = "VIRTUAL";
                }
                else if (rawStorage is "STORED" or "VIRTUAL")
                {
                    generatedStorage = rawStorage;
                }
                else
                {
                    errors.Add(
                        $"Column '{name}' generated storage '{(column.GeneratedStorage ?? string.Empty).Trim()}' "
                        + "is not supported. Use STORED or VIRTUAL.");
                    generatedStorage = "VIRTUAL";
                }

                if (column.IsAutoIncrement)
                {
                    errors.Add($"Column '{name}' cannot be both generated and AUTOINCREMENT.");
                }

                if (column.IsUnique)
                {
                    errors.Add($"Column '{name}' is generated and cannot carry a UNIQUE constraint.");
                }

                if (defaultFragment is not null)
                {
                    errors.Add($"Column '{name}' is generated and cannot also have a DEFAULT.");
                }

                if (checkFragment is not null)
                {
                    errors.Add($"Column '{name}' is generated and cannot also have a column CHECK.");
                }
            }

            string? identityGeneration = null;
            long? identityStart = null;
            long? identityIncrement = null;
            string rawIdentityGeneration = (column.IdentityGeneration ?? string.Empty).Trim().ToUpperInvariant();
            if (rawIdentityGeneration.Length > 0)
            {
                if (rawIdentityGeneration is "ALWAYS" or "BY DEFAULT")
                {
                    identityGeneration = rawIdentityGeneration;
                }
                else
                {
                    errors.Add(
                        $"Column '{name}' identity generation '{(column.IdentityGeneration ?? string.Empty).Trim()}' "
                        + "is not supported. Use ALWAYS or BY DEFAULT.");
                    identityGeneration = "BY DEFAULT";
                }

                if (!column.IsAutoIncrement)
                {
                    errors.Add($"Column '{name}' declares identity generation but is not marked auto-increment.");
                }

                identityStart = column.IdentityStart ?? 1;
                identityIncrement = column.IdentityIncrement ?? 1;
                if (identityIncrement == 0)
                {
                    errors.Add($"Column '{name}' identity increment cannot be 0.");
                    identityIncrement = 1;
                }
            }
            else if (column.IdentityStart is not null || column.IdentityIncrement is not null)
            {
                errors.Add(
                    $"Column '{name}' sets identity start or increment without GENERATED ... AS IDENTITY generation.");
            }

            columns.Add(new NormalizedColumn
            {
                Name = name,
                SqlType = knownType ?? (rawType.Length > 0 ? rawType : "TEXT"),
                IsNullable = column.IsNullable,
                IsAutoIncrement = column.IsAutoIncrement,
                IsUnique = column.IsUnique,
                Default = defaultFragment,
                Check = checkFragment,
                GeneratedExpression = generatedExpression,
                GeneratedStorage = generatedStorage,
                IdentityGeneration = identityGeneration,
                IdentityStart = identityStart,
                IdentityIncrement = identityIncrement
            });
        }

        if (columns.Count == 0)
        {
            errors.Add("Add at least one column.");
        }

        return columns;
    }

    private static bool ValidateIdentifier(string value, string description, List<string> errors)
    {
        if (value.Length == 0)
        {
            errors.Add($"{description} is required.");
            return false;
        }

        if (value.Length > MaxIdentifierLength)
        {
            errors.Add($"{description} '{value}' is longer than {MaxIdentifierLength} characters.");
            return false;
        }

        if (value.Any(char.IsControl))
        {
            errors.Add($"{description} contains a control character.");
            return false;
        }

        return true;
    }

    private static List<string> ResolvePrimaryKey(
        IReadOnlyList<string>? requested,
        List<NormalizedColumn> columns,
        List<string> errors)
    {
        var primaryKey = new List<string>();
        foreach (string requestedColumn in requested ?? [])
        {
            string name = (requestedColumn ?? string.Empty).Trim();
            if (name.Length == 0)
            {
                continue;
            }

            NormalizedColumn? column = columns
                .FirstOrDefault(candidate => string.Equals(candidate.Name, name, StringComparison.OrdinalIgnoreCase));
            if (column is null)
            {
                errors.Add($"Primary-key column '{name}' is not one of the columns.");
                continue;
            }

            if (column.GeneratedExpression is not null)
            {
                errors.Add(
                    $"Primary-key column '{column.Name}' is generated; generated columns cannot be part of the primary key.");
                continue;
            }

            if (!primaryKey.Contains(column.Name, StringComparer.OrdinalIgnoreCase))
            {
                primaryKey.Add(column.Name);
            }
        }

        return primaryKey;
    }

    private static void ValidateAutoIncrement(
        List<NormalizedColumn> columns,
        List<string> primaryKey,
        List<string> errors)
    {
        NormalizedColumn[] autoIncrement = [.. columns.Where(static column => column.IsAutoIncrement)];
        if (autoIncrement.Length > 1)
        {
            errors.Add("Only one column can be AUTOINCREMENT.");
        }

        foreach (NormalizedColumn column in autoIncrement)
        {
            bool isSingleKey = primaryKey.Count == 1
                && string.Equals(primaryKey[0], column.Name, StringComparison.OrdinalIgnoreCase);
            bool isInteger = column.SqlType is "INTEGER" or "BIGINT";
            if (!isSingleKey || !isInteger)
            {
                errors.Add(
                    $"Column '{column.Name}' cannot be AUTOINCREMENT: it must be the single INTEGER or "
                    + "BIGINT primary-key column.");
            }
        }
    }

    private async Task<List<NormalizedForeignKey>> NormalizeForeignKeysAsync(
        IReadOnlyList<TableDesignForeignKey>? requested,
        List<NormalizedColumn> columns,
        HashSet<string> columnNames,
        HashSet<string> existingNames,
        List<string> errors,
        CancellationToken cancellationToken)
    {
        var foreignKeys = new List<NormalizedForeignKey>();
        var targetCache = new Dictionary<string, TableMetadata?>(StringComparer.OrdinalIgnoreCase);
        IReadOnlyList<TableDesignForeignKey> source = requested ?? [];
        for (var index = 0; index < source.Count; index++)
        {
            TableDesignForeignKey? foreignKey = source[index];
            if (foreignKey is null || IsBlankForeignKey(foreignKey))
            {
                continue;
            }

            string number = (index + 1).ToString(CultureInfo.InvariantCulture);
            string column = (foreignKey.Column ?? string.Empty).Trim();
            string referencedTable = (foreignKey.ReferencedTable ?? string.Empty).Trim();
            string? referencedColumn = string.IsNullOrWhiteSpace(foreignKey.ReferencedColumn)
                ? null
                : foreignKey.ReferencedColumn.Trim();

            if (column.Length == 0)
            {
                errors.Add($"Foreign key {number} needs a column.");
            }
            else if (!columnNames.Contains(column))
            {
                errors.Add($"Foreign key column '{column}' is not one of the columns.");
            }
            else
            {
                column = columns
                    .First(candidate => string.Equals(candidate.Name, column, StringComparison.OrdinalIgnoreCase)).Name;
            }

            string onDelete = NormalizeAction(foreignKey.OnDelete, out bool deleteValid);
            if (!deleteValid)
            {
                errors.Add(
                    $"Foreign key {number} has unsupported ON DELETE action '{foreignKey.OnDelete}'. "
                    + $"Use {string.Join(", ", AllowedActions)}.");
                onDelete = "NO ACTION";
            }

            string onUpdate = NormalizeAction(foreignKey.OnUpdate, out bool updateValid);
            if (!updateValid)
            {
                errors.Add(
                    $"Foreign key {number} has unsupported ON UPDATE action '{foreignKey.OnUpdate}'. "
                    + $"Use {string.Join(", ", AllowedActions)}.");
                onUpdate = "NO ACTION";
            }

            if (referencedTable.Length == 0)
            {
                errors.Add($"Foreign key {number} needs a referenced table.");
                continue;
            }

            if (!targetCache.TryGetValue(referencedTable, out TableMetadata? target))
            {
                target = existingNames.Contains(referencedTable)
                    ? await _metadataService.GetTableMetadataAsync(referencedTable, cancellationToken).ConfigureAwait(false)
                    : null;
                targetCache[referencedTable] = target;
            }

            if (target is null)
            {
                errors.Add($"Foreign key references table '{referencedTable}', which does not exist.");
                continue;
            }

            if (target.IsView)
            {
                errors.Add(
                    $"Foreign key references '{referencedTable}', which is a view; a foreign key needs a table.");
                continue;
            }

            referencedTable = target.Name;
            if (referencedColumn is not null)
            {
                string? match = target.Columns
                    .FirstOrDefault(candidate => string.Equals(candidate.Name, referencedColumn, StringComparison.OrdinalIgnoreCase))?.Name;
                if (match is null)
                {
                    errors.Add(
                        $"Foreign key references column '{referencedColumn}', which table '{target.Name}' does not have.");
                    continue;
                }

                referencedColumn = match;
            }

            if (column.Length > 0)
            {
                foreignKeys.Add(new NormalizedForeignKey
                {
                    Column = column,
                    ReferencedTable = referencedTable,
                    ReferencedColumn = referencedColumn,
                    OnDelete = onDelete,
                    OnUpdate = onUpdate
                });
            }
        }

        return foreignKeys;
    }

    private static List<NormalizedIndex> NormalizeIndexes(
        IReadOnlyList<TableDesignIndex>? requested,
        List<NormalizedColumn> columns,
        HashSet<string> existingNames,
        string tableName,
        List<string> errors)
    {
        var indexes = new List<NormalizedIndex>();
        var indexNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        IReadOnlyList<TableDesignIndex> source = requested ?? [];
        for (var index = 0; index < source.Count; index++)
        {
            TableDesignIndex? designIndex = source[index];
            if (designIndex is null)
            {
                continue;
            }

            string name = (designIndex.Name ?? string.Empty).Trim();
            string[] requestedColumns = [.. (designIndex.Columns ?? [])
                .Select(column => (column ?? string.Empty).Trim())
                .Where(column => column.Length > 0)];
            if (name.Length == 0 && requestedColumns.Length == 0)
            {
                continue;
            }

            string number = (index + 1).ToString(CultureInfo.InvariantCulture);
            bool nameValid = ValidateIdentifier(name, $"Index {number} name", errors);
            if (nameValid)
            {
                if (!indexNames.Add(name))
                {
                    errors.Add($"Index '{name}' is declared more than once.");
                }

                if (existingNames.Contains(name))
                {
                    errors.Add($"An object named '{name}' already exists; choose another index name.");
                }

                if (tableName.Length > 0 && string.Equals(name, tableName, StringComparison.OrdinalIgnoreCase))
                {
                    errors.Add($"Index '{name}' has the same name as its table.");
                }
            }

            if (requestedColumns.Length == 0)
            {
                errors.Add($"Index '{name}' needs at least one column.");
            }

            var resolvedColumns = new List<string>();
            foreach (string requestedColumn in requestedColumns)
            {
                string? match = columns
                    .FirstOrDefault(column => string.Equals(column.Name, requestedColumn, StringComparison.OrdinalIgnoreCase))?.Name;
                if (match is null)
                {
                    errors.Add($"Index '{name}' references column '{requestedColumn}', which is not one of the columns.");
                }
                else if (resolvedColumns.Contains(match, StringComparer.OrdinalIgnoreCase))
                {
                    errors.Add($"Index '{name}' lists column '{match}' more than once.");
                }
                else
                {
                    resolvedColumns.Add(match);
                }
            }

            if (nameValid && resolvedColumns.Count > 0)
            {
                indexes.Add(new NormalizedIndex
                {
                    Name = name,
                    Columns = resolvedColumns,
                    IsUnique = designIndex.IsUnique
                });
            }
        }

        return indexes;
    }

    private static string NormalizeAction(string? action, out bool valid)
    {
        string compact = (action ?? string.Empty)
            .Trim()
            .ToUpperInvariant()
            .Replace("_", " ", StringComparison.Ordinal)
            .Replace(" ", string.Empty, StringComparison.Ordinal);
        valid = true;
        switch (compact)
        {
            case "" or "NOACTION":
                return "NO ACTION";
            case "CASCADE":
                return "CASCADE";
            case "SETNULL":
                return "SET NULL";
            case "RESTRICT":
                return "RESTRICT";
            default:
                valid = false;
                return "NO ACTION";
        }
    }

    private static string? NormalizeFragment(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static bool IsBlankColumn(TableDesignColumn column) =>
        string.IsNullOrWhiteSpace(column.Name)
        && !column.IsAutoIncrement
        && !column.IsUnique
        && string.IsNullOrWhiteSpace(column.Default)
        && string.IsNullOrWhiteSpace(column.Check);

    private static bool IsBlankForeignKey(TableDesignForeignKey foreignKey) =>
        string.IsNullOrWhiteSpace(foreignKey.Column)
        && string.IsNullOrWhiteSpace(foreignKey.ReferencedTable)
        && string.IsNullOrWhiteSpace(foreignKey.ReferencedColumn);

    /// <summary>
    /// Keeps a DEFAULT or CHECK fragment to one clause: no statement separator, no comment and balanced
    /// quotes and parentheses. The fragment is authored SQL (a literal or an expression), so this is a
    /// guardrail that turns a typo into a preview error instead of a broken script.
    /// </summary>
    private static string? ValidateSqlFragment(string fragment)
    {
        if (fragment.Any(char.IsControl))
        {
            return "contains a control character.";
        }

        if (fragment.Contains(';'))
        {
            return "cannot contain a statement separator (';').";
        }

        if (fragment.Contains("--", StringComparison.Ordinal) || fragment.Contains("/*", StringComparison.Ordinal))
        {
            return "cannot contain a SQL comment.";
        }

        int depth = 0;
        var inString = false;
        for (var index = 0; index < fragment.Length; index++)
        {
            char character = fragment[index];
            if (inString)
            {
                if (character != '\'')
                {
                    continue;
                }

                if (index + 1 < fragment.Length && fragment[index + 1] == '\'')
                {
                    index++;
                    continue;
                }

                inString = false;
                continue;
            }

            switch (character)
            {
                case '\'':
                    inString = true;
                    break;
                case '(':
                    depth++;
                    break;
                case ')':
                    depth--;
                    if (depth < 0)
                    {
                        return "has a closing parenthesis without an opening one.";
                    }

                    break;
                case '"':
                    index++;
                    while (index < fragment.Length && fragment[index] != '"')
                    {
                        index++;
                    }

                    if (index >= fragment.Length)
                    {
                        return "has an unterminated quoted identifier.";
                    }

                    break;
                default:
                    break;
            }
        }

        if (inString)
        {
            return "has an unterminated string literal.";
        }

        return depth != 0 ? "has unbalanced parentheses." : null;
    }

    private static string BuildSql(
        string tableName,
        IReadOnlyList<NormalizedColumn> columns,
        IReadOnlyList<string> primaryKey,
        IReadOnlyList<NormalizedForeignKey> foreignKeys,
        IReadOnlyList<NormalizedIndex> indexes,
        out IReadOnlyList<string> statements)
    {
        var sqlList = new List<string>(1 + indexes.Count);
        var clauses = new List<string>(columns.Count + primaryKey.Count + foreignKeys.Count);
        string? inlineKey = primaryKey.Count == 1 ? primaryKey[0] : null;

        foreach (NormalizedColumn column in columns)
        {
            if (column.GeneratedExpression is not null)
            {
                var generatedLine = new StringBuilder("    ")
                    .Append(QuoteIdentifier(column.Name))
                    .Append(' ')
                    .Append(column.SqlType)
                    .Append(" GENERATED ALWAYS AS (")
                    .Append(column.GeneratedExpression)
                    .Append(')');
                if (column.GeneratedStorage is not null)
                {
                    generatedLine.Append(' ').Append(column.GeneratedStorage);
                }

                clauses.Add(generatedLine.ToString());
                continue;
            }

            var line = new StringBuilder("    ");
            line.Append(QuoteIdentifier(column.Name)).Append(' ').Append(column.SqlType);
            bool isKeyColumn = primaryKey.Any(key =>
                string.Equals(key, column.Name, StringComparison.OrdinalIgnoreCase));
            if (!column.IsNullable || isKeyColumn)
            {
                line.Append(" NOT NULL");
            }

            if (inlineKey is not null && string.Equals(inlineKey, column.Name, StringComparison.OrdinalIgnoreCase))
            {
                line.Append(" PRIMARY KEY");
            }

            if (column.IsAutoIncrement)
            {
                if (column.IdentityGeneration is not null)
                {
                    line.Append(" GENERATED ")
                        .Append(column.IdentityGeneration)
                        .Append(" AS IDENTITY (START WITH ")
                        .Append((column.IdentityStart ?? 1).ToString(CultureInfo.InvariantCulture))
                        .Append(" INCREMENT BY ")
                        .Append((column.IdentityIncrement ?? 1).ToString(CultureInfo.InvariantCulture))
                        .Append(')');
                }
                else
                {
                    line.Append(" AUTOINCREMENT");
                }
            }

            if (column.Default is not null)
            {
                line.Append(" DEFAULT ").Append(column.Default);
            }

            if (column.Check is not null)
            {
                line.Append(" CHECK (").Append(column.Check).Append(')');
            }

            clauses.Add(line.ToString());
        }

        if (primaryKey.Count > 1)
        {
            clauses.Add($"    PRIMARY KEY ({string.Join(", ", primaryKey.Select(QuoteIdentifier))})");
        }

        foreach (NormalizedColumn uniqueColumn in columns.Where(static column => column.IsUnique))
        {
            clauses.Add($"    UNIQUE ({QuoteIdentifier(uniqueColumn.Name)})");
        }

        foreach (NormalizedForeignKey foreignKey in foreignKeys)
        {
            var line = new StringBuilder("    FOREIGN KEY (")
                .Append(QuoteIdentifier(foreignKey.Column))
                .Append(") REFERENCES ")
                .Append(QuoteIdentifier(foreignKey.ReferencedTable));
            if (foreignKey.ReferencedColumn is not null)
            {
                line.Append('(').Append(QuoteIdentifier(foreignKey.ReferencedColumn)).Append(')');
            }

            if (foreignKey.OnDelete != "NO ACTION")
            {
                line.Append(" ON DELETE ").Append(foreignKey.OnDelete);
            }

            if (foreignKey.OnUpdate != "NO ACTION")
            {
                line.Append(" ON UPDATE ").Append(foreignKey.OnUpdate);
            }

            clauses.Add(line.ToString());
        }

        var table = new StringBuilder("CREATE TABLE ").Append(QuoteIdentifier(tableName)).Append(" (\n");
        for (var index = 0; index < clauses.Count; index++)
        {
            table.Append(clauses[index]).Append(index == clauses.Count - 1 ? "\n" : ",\n");
        }

        table.Append(");");
        sqlList.Add(table.ToString());

        foreach (NormalizedIndex designIndex in indexes)
        {
            var indexSql = new StringBuilder("CREATE ");
            if (designIndex.IsUnique)
            {
                indexSql.Append("UNIQUE ");
            }

            indexSql.Append("INDEX ").Append(QuoteIdentifier(designIndex.Name))
                .Append(" ON ").Append(QuoteIdentifier(tableName))
                .Append(" (").Append(string.Join(", ", designIndex.Columns.Select(QuoteIdentifier)))
                .Append(");");
            sqlList.Add(indexSql.ToString());
        }

        statements = sqlList;
        return string.Join("\n", sqlList);
    }

    private static string QuoteIdentifier(string identifier) =>
        string.Concat("\"", identifier.Replace("\"", "\"\"", StringComparison.Ordinal), "\"");

    private sealed record class NormalizedColumn
    {
        public required string Name { get; init; }

        public required string SqlType { get; init; }

        public bool IsNullable { get; init; }

        public bool IsAutoIncrement { get; init; }

        public bool IsUnique { get; init; }

        public string? Default { get; init; }

        public string? Check { get; init; }

        public string? GeneratedExpression { get; init; }

        public string? GeneratedStorage { get; init; }

        public string? IdentityGeneration { get; init; }

        public long? IdentityStart { get; init; }

        public long? IdentityIncrement { get; init; }
    }

    private sealed record class NormalizedForeignKey
    {
        public required string Column { get; init; }

        public required string ReferencedTable { get; init; }

        public string? ReferencedColumn { get; init; }

        public required string OnDelete { get; init; }

        public required string OnUpdate { get; init; }
    }

    private sealed record class NormalizedIndex
    {
        public required string Name { get; init; }

        public required IReadOnlyList<string> Columns { get; init; }

        public bool IsUnique { get; init; }
    }
}