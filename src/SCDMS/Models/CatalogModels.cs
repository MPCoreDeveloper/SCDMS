namespace Scdms.Models;

/// <summary>Lightweight searchable object returned by Open Anything.</summary>
public sealed record class CatalogObjectInfo
{
    public string Kind { get; init; } = "table";

    public required string Name { get; init; }

    public string? Detail { get; init; }
}

/// <summary>Inspector payload for one table.</summary>
public sealed record class CatalogTableDetails
{
    public required string Name { get; init; }

    public IReadOnlyList<CatalogColumnInfo> Columns { get; init; } = [];

    public IReadOnlyList<string> PrimaryKeyColumns { get; init; } = [];

    public IReadOnlyList<IReadOnlyList<string>> UniqueConstraints { get; init; } = [];

    public string? RowIdColumn { get; init; }

    public IReadOnlyList<string> Indexes { get; init; } = [];

    public IReadOnlyList<string> Triggers { get; init; } = [];

    public required string Ddl { get; init; }

    public bool DdlIsApproximate { get; init; } = true;
}

public sealed record class CatalogColumnInfo
{
    public required string Name { get; init; }

    public required string DataType { get; init; }

    public bool IsNullable { get; init; }

    public bool IsHidden { get; init; }

    public bool IsPrimaryKey { get; init; }

    public bool IsUnique { get; init; }

    public bool IsAutoIncrement { get; init; }

    public string? DefaultValue { get; init; }

    public string? DefaultExpression { get; init; }
}
