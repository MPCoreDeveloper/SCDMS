namespace Scdms.Models;

/// <summary>
/// Request for the Studio table designer: one new table as typed columns plus its primary key,
/// foreign keys and indexes. The designer only creates tables; altering an existing table stays in a
/// query tab.
/// </summary>
public sealed record class TableDesignRequest
{
    public string TableName { get; init; } = string.Empty;

    public IReadOnlyList<TableDesignColumn> Columns { get; init; } = [];

    /// <summary>
    /// Primary-key columns in key order. A single column is written inline on the column, several are
    /// written as a table-level <c>PRIMARY KEY (…)</c> constraint and every key column becomes NOT NULL.
    /// </summary>
    public IReadOnlyList<string> PrimaryKeyColumns { get; init; } = [];

    public IReadOnlyList<TableDesignForeignKey> ForeignKeys { get; init; } = [];

    public IReadOnlyList<TableDesignIndex> Indexes { get; init; } = [];
}

/// <summary>One designed column. Blank rows are ignored, so an untouched editor row is never an error.</summary>
public sealed record class TableDesignColumn
{
    public string Name { get; init; } = string.Empty;

    /// <summary>
    /// Canonical SQL type name: <c>INTEGER</c>, <c>BIGINT</c>, <c>TEXT</c>, <c>REAL</c>, <c>DECIMAL</c>,
    /// <c>BOOLEAN</c>, <c>BLOB</c>, <c>DATETIME</c>, <c>GUID</c>, <c>ULID</c>, <c>ROWREF</c> or <c>VECTOR</c>.
    /// </summary>
    public string DataType { get; init; } = "TEXT";

    public bool IsNullable { get; init; } = true;

    /// <summary>An <c>AUTOINCREMENT</c> column must be the single INTEGER/BIGINT primary-key column.</summary>
    public bool IsAutoIncrement { get; init; }

    /// <summary>Adds a single-column <c>UNIQUE</c> table constraint for this column.</summary>
    public bool IsUnique { get; init; }

    /// <summary>
    /// SQL literal or expression written after <c>DEFAULT</c>, for example <c>'new'</c>, <c>0</c> or
    /// <c>CURRENT_TIMESTAMP</c>. Must be one clause: no <c>;</c>, no SQL comments and balanced
    /// quotes/parentheses.
    /// </summary>
    public string? Default { get; init; }

    /// <summary>Expression between <c>CHECK ( … )</c>, written inline on the column.</summary>
    public string? Check { get; init; }

    /// <summary>
    /// Expression between <c>GENERATED ALWAYS AS ( … )</c> for a computed column (SharpCoreDB 2.3.16).
    /// Must be one expression: no <c>;</c>, no SQL comments and balanced quotes/parentheses. A generated
    /// column cannot be a primary-key, AUTOINCREMENT or UNIQUE column and takes no DEFAULT or column CHECK.
    /// </summary>
    public string? GeneratedExpression { get; init; }

    /// <summary><c>STORED</c> or <c>VIRTUAL</c>; defaults to <c>VIRTUAL</c> when <see cref="GeneratedExpression"/> is set.</summary>
    public string? GeneratedStorage { get; init; }

    /// <summary>
    /// <c>ALWAYS</c> or <c>BY DEFAULT</c> for a <c>GENERATED … AS IDENTITY (START WITH n INCREMENT BY m)</c>
    /// key column (SharpCoreDB 2.3.17). <see langword="null"/> leaves a plain <c>AUTOINCREMENT</c> key.
    /// Requires <see cref="IsAutoIncrement"/> on the single INTEGER/BIGINT primary-key column.
    /// </summary>
    public string? IdentityGeneration { get; init; }

    /// <summary>The identity column's <c>START WITH</c> value; defaults to 1 when omitted.</summary>
    public long? IdentityStart { get; init; }

    /// <summary>The identity column's <c>INCREMENT BY</c> value; defaults to 1 when omitted and must not be 0.</summary>
    public long? IdentityIncrement { get; init; }
}

/// <summary>One designed foreign key from a column of the new table to an existing table.</summary>
public sealed record class TableDesignForeignKey
{
    public string Column { get; init; } = string.Empty;

    public string ReferencedTable { get; init; } = string.Empty;

    /// <summary>Referenced column; empty targets the referenced table's key as the engine resolves it.</summary>
    public string? ReferencedColumn { get; init; }

    /// <summary><c>NO ACTION</c>, <c>CASCADE</c>, <c>SET NULL</c> or <c>RESTRICT</c>.</summary>
    public string OnDelete { get; init; } = "NO ACTION";

    /// <summary><c>NO ACTION</c>, <c>CASCADE</c>, <c>SET NULL</c> or <c>RESTRICT</c>.</summary>
    public string OnUpdate { get; init; } = "NO ACTION";
}

/// <summary>One designed index on the new table.</summary>
public sealed record class TableDesignIndex
{
    public string Name { get; init; } = string.Empty;

    /// <summary>Indexed columns in declaration order; every name must be one of the designed columns.</summary>
    public IReadOnlyList<string> Columns { get; init; } = [];

    public bool IsUnique { get; init; }
}

/// <summary>
/// Result of validating and scripting a table design. <see cref="Sql"/> is the best-effort script
/// (empty when there is nothing to script); <see cref="Errors"/> lists everything that blocks creation.
/// </summary>
public sealed record class TableDesignPreview
{
    public string TableName { get; init; } = string.Empty;

    public IReadOnlyList<string> Statements { get; init; } = [];

    public string Sql { get; init; } = string.Empty;

    public IReadOnlyList<string> Errors { get; init; } = [];

    public bool IsValid => Errors.Count == 0 && Statements.Count > 0;
}

/// <summary>Result of creating a designed table through the shared execution pipeline.</summary>
public sealed record class TableDesignOutcome
{
    public bool Success { get; init; }

    public string TableName { get; init; } = string.Empty;

    /// <summary>Validation errors; empty when the design was valid and execution was attempted.</summary>
    public IReadOnlyList<string> Errors { get; init; } = [];

    public int ExecutedStatements { get; init; }

    public long DurationMs { get; init; }

    /// <summary>The engine or validation failure, or <see langword="null"/> on success.</summary>
    public string? Error { get; init; }
}