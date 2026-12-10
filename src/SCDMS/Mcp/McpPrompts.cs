using System.ComponentModel;
using ModelContextProtocol.Server;

namespace Scdms.Mcp;

/// <summary>
/// Built-in MCP prompt templates that guide an agent to use the SCDMS tools/resources correctly when
/// diagnosing queries or generating code from a live schema.
/// </summary>
[McpServerPromptType]
public sealed class McpPrompts
{
    /// <summary>
    /// The MCP SDK registers this type through <c>WithPrompts&lt;McpPrompts&gt;()</c>, so it must stay a
    /// non-static class; every prompt is a static method, so no instance is ever needed.
    /// </summary>
    private McpPrompts()
    {
    }

    [McpServerPrompt(Name = "diagnose_slow_query"), Description("Guides the assistant to diagnose a slow SharpCoreDB query using EXPLAIN and the live schema.")]
    public static string DiagnoseSlowQuery(
        [Description("The SQL to analyse; leave empty to use the most recent entry of scdms://history.")] string? sql = null)
    {
        string target = string.IsNullOrWhiteSpace(sql)
            ? "the most recent query from the `scdms://history` resource"
            : sql.Trim();
        return $"""
            Diagnose the performance of this SharpCoreDB query:
            {target}

            Follow these steps and use the SCDMS MCP tools (read-only):
            1. Read `scdms://schema` (or call `describe_schema`) to understand the tables/columns involved.
            2. Run EXPLAIN with `execute_readonly_query` (e.g. `EXPLAIN <query>`) and inspect the plan.
            3. Identify full scans, missing indexes or costly joins and explain why.
            4. Propose an optimised SQL statement and, if needed, a `CREATE INDEX` suggestion. Show a clear before/after.
            Do not run any write statements.
            """;
    }

    [McpServerPrompt(Name = "generate_entity"), Description("Guides the assistant to generate a C# record/DTO from a table schema.")]
    public static string GenerateEntity([Description("The table name to model.")] string table)
    {
        return $"""
            Generate a C# entity for the SharpCoreDB table '{table}'.

            1. Call `describe_schema` for '{table}' (or read `scdms://table/{table}`).
            2. Map types: INTEGER→long, REAL/DOUBLE/FLOAT→double, DECIMAL/NUMERIC→decimal, BOOLEAN→bool,
               DATE/TIME→DateTimeOffset, BLOB→byte[], TEXT→string. Preserve nullability with `?`.
            3. Emit a `public sealed record` with nullable reference annotations and init-only properties.
            4. Note the primary key / identity columns and any unique constraints in a short comment.
            Return only compilable C# code.
            """;
    }

    [McpServerPrompt(Name = "explain_query"), Description("Guides the assistant to explain what a SQL statement does in plain language.")]
    public static string ExplainQuery(
        [Description("The SQL to explain; leave empty to use the most recent entry of scdms://history.")] string? sql = null)
    {
        string target = string.IsNullOrWhiteSpace(sql)
            ? "the most recent query from the `scdms://history` resource"
            : sql.Trim();
        return $"""
            Explain the following SharpCoreDB SQL in plain language for a developer:
            {target}

            1. Read `scdms://schema` (or call `describe_schema`) for the tables involved.
            2. Describe the result shape, joins, filters and ordering in a short paragraph.
            3. Call out any full-scan or unintended side-effect risks.
            Do not execute write statements; if you must run it, use `execute_readonly_query`.
            """;
    }

    [McpServerPrompt(Name = "review_query_safety"), Description("Guides the assistant to classify a statement's risk and propose a safer rewrite.")]
    public static string ReviewQuerySafety(
        [Description("The SQL to review; leave empty to review the most recent entry of scdms://history.")] string? sql = null)
    {
        string target = string.IsNullOrWhiteSpace(sql)
            ? "the most recent query from the `scdms://history` resource"
            : sql.Trim();
        return $"""
            Review the safety of this SharpCoreDB statement:
            {target}

            1. Call `validate_sql` and report whether it is read-only or destructive (and why).
            2. For UPDATE/DELETE without WHERE, DROP/TRUNCATE/ALTER, explain the blast radius.
            3. Propose a safer equivalent (bounded WHERE, SELECT preview first, transaction/backup step).
            Never run the destructive statement; the review is advisory only.
            """;
    }

    [McpServerPrompt(Name = "explore_database"), Description("Guides the assistant to give a guided tour of the active database schema.")]
    public static string ExploreDatabase() => // NOSONAR(S3400): MCP prompt methods must remain methods to carry [McpServerPrompt]
        """
        Give me a guided tour of the active SCDMS database.

        1. Read `scdms://schema` (or call `list_tables`) to list the tables.
        2. For each of the first 10 tables, read `scdms://table/{name}` and summarise its purpose,
           primary key and notable columns in one line.
        3. Highlight likely relationships (matching column names/types) and any keyless tables.
        Keep it concise and suggest which table to inspect next.
        """;

    [McpServerPrompt(Name = "draft_migration"), Description("Guides the assistant to draft an ALTER/migration script for a table.")]
    public static string DraftMigration([Description("The table to migrate.")] string table) =>
        $"""
        Draft a migration for the SharpCoreDB table '{table}'.

        1. Call `describe_schema` for '{table}' (or read `scdms://table/{table}`) and capture the current DDL.
        2. Ask for the intended change if it is not obvious; do not guess destructively.
        3. Produce an explicit, reviewable SQL script (ALTER/CREATE) with a rollback note.
        4. Call `validate_sql` on the script to show the destructive/read-only classification before running it.
        """;
}
