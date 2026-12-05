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
}
