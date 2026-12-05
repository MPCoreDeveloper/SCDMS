namespace Scdms.Models;

/// <summary>
/// Describes explorer metadata for a selected table.
/// </summary>
public sealed record class TableMetadata
{
    public required string Name { get; init; }

    public IReadOnlyList<TableColumnMetadata> Columns { get; init; } = [];

    /// <summary>Primary-key columns in key order; empty when the table has no declared key.</summary>
    public IReadOnlyList<string> PrimaryKeyColumns { get; init; } = [];

    /// <summary>Unique constraints, each as its column names in declaration order.</summary>
    public IReadOnlyList<IReadOnlyList<string>> UniqueConstraints { get; init; } = [];

    /// <summary>
    /// Stable row locator for a keyless table (the hidden <c>_rowid</c>), or <see langword="null"/>
    /// when the table has a declared primary key or no locator.
    /// </summary>
    public string? RowIdColumn { get; init; }

    public IReadOnlyList<string> Indexes { get; init; } = [];

    public IReadOnlyList<string> Triggers { get; init; } = [];

    /// <summary>
    /// CREATE TABLE statement reconstructed from live metadata. Constraints are included when the
    /// active engine exposes them; the inspector marks rows that could not be represented exactly.
    /// </summary>
    public string Ddl { get; init; } = string.Empty;
}

/// <summary>
/// Describes column metadata for a selected table.
/// </summary>
public sealed record class TableColumnMetadata
{
    public required string Name { get; init; }

    public required string DataType { get; init; }

    public bool IsNullable { get; init; } = true;

    public bool IsHidden { get; init; }

    public bool IsPrimaryKey { get; init; }

    public bool IsUnique { get; init; }

    public bool IsAutoIncrement { get; init; }

    public string? DefaultValue { get; init; }

    public string? DefaultExpression { get; init; }
}
