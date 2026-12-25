using System.Reflection;
using ModelContextProtocol.Server;
using Scdms.Mcp;

namespace Scdms.Tests;

/// <summary>
/// Guards the public MCP surface advertised to agents: the resource URIs (including the table template)
/// and the prompt names. Renaming or removing one is a breaking change for connected clients.
/// </summary>
public sealed class McpSurfaceTests
{
    [Fact]
    public void Resources_ExposeExpectedUris()
    {
        string[] uris = [.. typeof(McpResources)
            .GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static)
            .Select(method => method.GetCustomAttribute<McpServerResourceAttribute>()?.UriTemplate)
            .OfType<string>()
            .OrderBy(uri => uri, StringComparer.Ordinal)];

        Assert.Equal(
            [
                "scdms://connection",
                "scdms://database/accounts",
                "scdms://database/backups",
                "scdms://history",
                "scdms://queries/saved",
                "scdms://queries/saved/{id}",
                "scdms://schema",
                "scdms://schema/{table}/indexes",
                "scdms://table/{name}"
            ],
            uris);
    }

    [Fact]
    public void Prompts_ExposeExpectedNames()
    {
        string[] names = [.. typeof(McpPrompts)
            .GetMethods(BindingFlags.Public | BindingFlags.Static)
            .Select(method => method.GetCustomAttribute<McpServerPromptAttribute>()?.Name)
            .OfType<string>()
            .OrderBy(name => name, StringComparer.Ordinal)];

        Assert.Equal(
            [
                "diagnose_slow_query",
                "draft_migration",
                "explain_query",
                "explore_database",
                "generate_entity",
                "review_query_safety"
            ],
            names);
    }

    [Fact]
    public void Tools_ExposeExpectedNames()
    {
        string[] names = [.. typeof(ScdmsMcpTools)
            .GetMethods(BindingFlags.Public | BindingFlags.Instance)
            .Select(method => method.GetCustomAttribute<McpServerToolAttribute>()?.Name)
            .OfType<string>()
            .OrderBy(name => name, StringComparer.Ordinal)];

        Assert.Equal(
            [
                "create_backup",
                "delete_saved_query",
                "describe_schema",
                "execute_readonly_query",
                "execute_write_query",
                "export_result",
                "get_active_database",
                "list_backups",
                "list_connections",
                "list_database_users",
                "list_procedures",
                "list_schemas",
                "list_sequences",
                "list_tables",
                "restore_backup",
                "run_saved_query",
                "save_query",
                "validate_sql"
            ],
            names);
    }

    [Fact]
    public void Templates_AreAdvertisedAsResourceTemplates()
    {
        string[] templates = [.. typeof(McpResources)
            .GetMethods(BindingFlags.Public | BindingFlags.Instance)
            .Select(method => method.GetCustomAttribute<McpServerResourceAttribute>()?.UriTemplate)
            .OfType<string>()
            .Where(uri => uri.Contains('{', StringComparison.Ordinal))
            .OrderBy(uri => uri, StringComparer.Ordinal)];

        Assert.Equal(["scdms://queries/saved/{id}", "scdms://schema/{table}/indexes", "scdms://table/{name}"], templates);
    }
}
