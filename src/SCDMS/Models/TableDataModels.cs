namespace Scdms.Models;

/// <summary>
/// Bounded page of table data for the Studio Data activity, including the row identity required
/// for staged edits.
/// </summary>
public sealed record class TableDataPage
{
    public required string Table { get; init; }

    public IReadOnlyList<TableDataColumn> Columns { get; init; } = [];

    public IReadOnlyList<IReadOnlyList<string?>> Rows { get; init; } = [];

    /// <summary>Columns used to identify one row: the primary key, or the documented row locator.</summary>
    public IReadOnlyList<string> IdentityColumns { get; init; } = [];

    /// <summary>Identity values parallel to <see cref="Rows"/>.</summary>
    public IReadOnlyList<IReadOnlyDictionary<string, string?>> RowKeys { get; init; } = [];

    /// <summary>Maximum number of rows the server was asked to return.</summary>
    public int Limit { get; init; }

    /// <summary>Number of rows skipped before the page starts (zero-based).</summary>
    public int Offset { get; init; }

    /// <summary>Column used for the stable preview order.</summary>
    public required string OrderBy { get; init; }

    public bool Descending { get; init; }

    /// <summary>The filters applied to the preview, in canonical spelling.</summary>
    public IReadOnlyList<TableDataFilter> Filters { get; init; } = [];

    /// <summary>True when a row exists after this page.</summary>
    public bool HasMore { get; init; }

    public long DurationMs { get; init; }

    /// <summary>True when SharpCoreDB or the configured row limit truncated the result.</summary>
    public bool Truncated { get; init; }

    /// <summary>
    /// Row editing is intentionally unavailable until the engine exposes a reliable row identity
    /// and SCDMS can apply a changeset atomically.
    /// </summary>
    public bool EditingSupported { get; init; }

    public string? EditingReason { get; init; }
}

/// <summary>
/// Column metadata included with a data preview.
/// </summary>
public sealed record class TableDataColumn
{
    public required string Name { get; init; }

    public required string DataType { get; init; }

    public bool IsNullable { get; init; }

    public bool IsPrimaryKey { get; init; }

    public bool IsIdentity { get; init; }

    /// <summary>
    /// True when the engine generates the column value (an <c>AUTOINCREMENT</c>/identity key). The insert
    /// editor leaves such a column out unless a value is supplied, so the engine keeps generating it.
    /// </summary>
    public bool IsAutoIncrement { get; init; }

    /// <summary>
    /// True when the column is a computed column (<c>GENERATED ALWAYS AS (expr)</c>). SharpCoreDB 2.3.17
    /// refuses an INSERT or UPDATE that writes a computed column, so the grid never stages a value for it.
    /// </summary>
    public bool IsGenerated { get; init; }

    /// <summary>
    /// <c>ALWAYS</c> or <c>BY DEFAULT</c> for an identity column (<see cref="IsAutoIncrement"/> is also
    /// true). SharpCoreDB 2.3.17 refuses an explicit value for an <c>ALWAYS</c> identity column unless the
    /// INSERT says <c>OVERRIDING SYSTEM VALUE</c>, and refuses an UPDATE that assigns it.
    /// </summary>
    public string? IdentityGeneration { get; init; }

    public bool IsEditable { get; init; } = true;
}

/// <summary>
/// One typed, parameterized filter for the bounded table preview. The browser sends only the column
/// name, an allowlisted operator and a value; SCDMS validates the column against live metadata and
/// binds the value as a parameter, so no SQL fragment ever comes from the client.
/// </summary>
public sealed record class TableDataFilter
{
    public required string Column { get; init; }

    /// <summary>
    /// <c>eq</c>, <c>ne</c>, <c>lt</c>, <c>lte</c>, <c>gt</c>, <c>gte</c>, <c>contains</c>,
    /// <c>startsWith</c>, <c>endsWith</c>, <c>isNull</c> or <c>isNotNull</c>.
    /// </summary>
    public required string Operator { get; init; }

    /// <summary>The comparison value; ignored for <c>isNull</c> and <c>isNotNull</c>.</summary>
    public string? Value { get; init; }
}

/// <summary>
/// One atomic set of staged table edits.
/// </summary>
public sealed record class TableChangesetRequest
{
    public IReadOnlyList<TableRowChange> Changes { get; init; } = [];

    /// <summary>True when the user confirmed a Safe Mode destructive-edit prompt.</summary>
    public bool ConfirmDestructive { get; init; }
}

/// <summary>
/// A single staged insert, update or delete.
/// </summary>
public sealed record class TableRowChange
{
    /// <summary><c>insert</c>, <c>update</c> or <c>delete</c>.</summary>
    public required string Kind { get; init; }

    /// <summary>Identity values from the original row. Required for update/delete.</summary>
    public IReadOnlyDictionary<string, string?> Key { get; init; } = new Dictionary<string, string?>();

    /// <summary>New values for insert/update.</summary>
    public IReadOnlyDictionary<string, string?> Values { get; init; } = new Dictionary<string, string?>();

    /// <summary>
    /// Original values of changed columns. When present, the update/delete includes them in the
    /// WHERE clause so a concurrently changed row produces a conflict instead of being overwritten.
    /// </summary>
    public IReadOnlyDictionary<string, string?> OriginalValues { get; init; } = new Dictionary<string, string?>();
}

/// <summary>
/// Result of an applied staged changeset.
/// </summary>
public sealed record class TableChangesetResult
{
    public required string Table { get; init; }

    public int Inserted { get; init; }

    public int Updated { get; init; }

    public int Deleted { get; init; }

    public int AffectedRows => Inserted + Updated + Deleted;

    public long DurationMs { get; init; }
}
