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

    /// <summary>Column used for the stable preview order.</summary>
    public required string OrderBy { get; init; }

    public bool Descending { get; init; }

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

    public bool IsEditable { get; init; } = true;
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
