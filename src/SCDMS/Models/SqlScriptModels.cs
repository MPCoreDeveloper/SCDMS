namespace Scdms.Models;

/// <summary>Request for a whole-database SQL script export.</summary>
public sealed record class SqlScriptExportRequest
{
    /// <summary><c>ansi</c>, <c>tsql</c>, <c>postgresql</c> or <c>mysql</c>.</summary>
    public string Dialect { get; init; } = "ansi";

    public bool IncludeSchema { get; init; } = true;

    public bool IncludeData { get; init; } = true;
}

/// <summary>A SQL script spooled to disk and ready to stream to the browser.</summary>
public sealed record class SpooledSqlExport
{
    public required string FilePath { get; init; }

    public required string ContentType { get; init; }

    public required string FileName { get; init; }

    /// <summary>Export dialect id: <c>ansi</c>, <c>tsql</c>, <c>postgresql</c> or <c>mysql</c>.</summary>
    public required string Dialect { get; init; }

    public long Bytes { get; init; }

    /// <summary>Rows written as INSERT statements.</summary>
    public int Rows { get; init; }

    public int Tables { get; init; }

    public int Views { get; init; }

    public int Procedures { get; init; }

    /// <summary>Sequences written as <c>CREATE SEQUENCE</c> (SharpCoreDB 2.3.17, issue #874).</summary>
    public int Sequences { get; init; }

    /// <summary>Non-built-in schemas written as <c>CREATE SCHEMA</c> (SharpCoreDB 2.3.17, issue #874).</summary>
    public int Schemas { get; init; }

    public int Indexes { get; init; }
}

/// <summary>Request to run a SQL script file against the active connection.</summary>
public sealed record class SqlImportRequest
{
    /// <summary>Original file name, used in messages only.</summary>
    public string FileName { get; init; } = string.Empty;

    public string Sql { get; init; } = string.Empty;

    /// <summary>True when the user confirmed a Safe Mode destructive-import prompt.</summary>
    public bool ConfirmDestructive { get; init; }
}

/// <summary>
/// Result of a SQL script import. Statements run in order on one dedicated connection and the import
/// stops at the first failure; <see cref="ExecutedStatements"/> then reports how many ran before it.
/// </summary>
public sealed record class SqlImportResult
{
    public bool Success { get; init; }

    public string? Error { get; init; }

    public int TotalStatements { get; init; }

    public int ExecutedStatements { get; init; }

    /// <summary>Total rows affected by the executed statements.</summary>
    public long AffectedRows { get; init; }

    public long DurationMs { get; init; }

    /// <summary>1-based index of the failing statement, or 0 when every statement succeeded.</summary>
    public int FailedStatementIndex { get; init; }

    /// <summary>Short preview of the failing statement, or <see langword="null"/>.</summary>
    public string? FailedStatementPreview { get; init; }
}