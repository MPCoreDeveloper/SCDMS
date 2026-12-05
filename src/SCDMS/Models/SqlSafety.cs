namespace Scdms.Models;

/// <summary>
/// One statement that Safe Mode considers destructive and therefore requires explicit confirmation.
/// </summary>
public sealed record class SqlSafetyViolation
{
    public required int StatementIndex { get; init; }

    public required string SqlPreview { get; init; }

    public required string Reason { get; init; }
}

/// <summary>
/// Raised before execution when Safe Mode blocks destructive SQL.
/// </summary>
public sealed class SafeModeViolationException(IReadOnlyList<SqlSafetyViolation> violations)
    : InvalidOperationException("Safe Mode blocked one or more destructive statements.")
{
    public IReadOnlyList<SqlSafetyViolation> Violations { get; } = violations;
}
