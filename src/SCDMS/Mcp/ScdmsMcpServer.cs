using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using ModelContextProtocol.AspNetCore;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using Scdms.Models;
using Scdms.Services;

namespace Scdms.Mcp;

/// <summary>
/// Wires the built-in MCP server transports: a stdio server launched with <c>--mcp</c> and an
/// optional Streamable HTTP endpoint at <c>/mcp</c> (enabled via <see cref="McpOptions.EnableHttp"/>).
/// </summary>
public static class ScdmsMcpServer
{
    /// <summary>
    /// Runs the stdio MCP server when the process is started with <c>--mcp</c>. Returns false (without
    /// side effects) when the flag is absent so the normal web host starts instead.
    /// </summary>
    public static async Task<bool> TryRunStdioAsync(string[] args)
    {
        ArgumentNullException.ThrowIfNull(args);
        if (!ContainsFlag(args, "--mcp"))
        {
            return false;
        }

        IConfiguration configuration = new ConfigurationBuilder().AddEnvironmentVariables().Build();
        ScdmsOptions scdmsOptions = configuration.GetSection(ScdmsOptions.SectionName).Get<ScdmsOptions>() ?? new ScdmsOptions();
        McpOptions mcpOptions = configuration.GetSection(McpOptions.SectionName).Get<McpOptions>() ?? new McpOptions();

        if (ContainsFlag(args, "--mcp-readwrite"))
        {
            mcpOptions.ReadOnly = false;
        }
        else if (ContainsFlag(args, "--mcp-readonly"))
        {
            mcpOptions.ReadOnly = true;
        }

        if (TryGetFlagValue(args, "--mcp-database", out string? databasePath) && !string.IsNullOrWhiteSpace(databasePath))
        {
            scdmsOptions.DefaultDatabasePath = databasePath;
            scdmsOptions.DefaultServerHost = string.Empty;
        }
        else if (TryGetFlagValue(args, "--mcp-server", out string? serverHost) && !string.IsNullOrWhiteSpace(serverHost))
        {
            scdmsOptions.DefaultServerHost = serverHost;
            scdmsOptions.DefaultDatabasePath = string.Empty;
        }

        await RunStdioAsync(scdmsOptions, mcpOptions).ConfigureAwait(false);
        return true;
    }

    /// <summary>Maps the optional HTTP MCP endpoint and seeds its connection store. No-op when disabled.</summary>
    public static async Task MapHttpAsync(WebApplication app, ScdmsOptions scdmsOptions, McpOptions mcpOptions)
    {
        ArgumentNullException.ThrowIfNull(app);
        if (!mcpOptions.EnableHttp)
        {
            return;
        }

        app.MapMcp("/mcp");

        using IServiceScope scope = app.Services.CreateScope();
        string? localPassword = null;
        if (McpConnectionBootstrap.UsesDefaultLocalDatabase(scdmsOptions))
        {
            DatabaseCredential credential = await scope.ServiceProvider
                .GetRequiredService<DatabaseCredentialBootstrap>()
                .EnsureDefaultAsync()
                .ConfigureAwait(false);
            localPassword = credential.Password;
        }

        InMemoryConnectionSessionStore store = app.Services.GetRequiredService<InMemoryConnectionSessionStore>();
        new ConnectionRegistry(store).Upsert(McpConnectionBootstrap.BuildSession(scdmsOptions, mcpOptions, localPassword));
    }

    private static async Task RunStdioAsync(ScdmsOptions scdmsOptions, McpOptions mcpOptions)
    {
        // The stdio transport owns the real stdout stream (raw file descriptor 1) for JSON-RPC. Route
        // every incidental managed Console.Out write (third-party SQL safety warnings, migrations, …)
        // to stderr so it can never corrupt the protocol.
        Console.SetOut(Console.Error);

        HostApplicationBuilder builder = Host.CreateApplicationBuilder();

        // The stdio transport owns stdout for the MCP protocol; send every log line to stderr instead.
        builder.Logging.ClearProviders();
        builder.Logging.AddConsole(options => options.LogToStandardErrorThreshold = LogLevel.Trace);

        ScdmsPaths.Initialize(scdmsOptions.DataDirectory);
        UserDataMigration.MigrateIfNeeded();

        builder.Services.AddSingleton(Options.Create(scdmsOptions));
        builder.Services.AddSingleton(Options.Create(mcpOptions));
        builder.Services.AddHttpContextAccessor();
        builder.Services.AddScdmsCore();
        builder.Services.AddSingleton<IConnectionSessionStore, InMemoryConnectionSessionStore>();
        builder.Services.AddMcpServer(options =>
            {
                // Stdio is a single stateful session, so the server can push resource-updated
                // notifications. The stateless HTTP endpoint cannot and does not advertise this.
                options.Capabilities ??= new ServerCapabilities();
                options.Capabilities.Resources ??= new ResourcesCapability();
                options.Capabilities.Resources.Subscribe = true;
            })
            .WithStdioServerTransport()
            .WithTools<ScdmsMcpTools>()
            .WithResources<McpResources>()
            .WithPrompts<McpPrompts>()
            .WithSubscribeToResourcesHandler(static (request, _) =>
            {
                request.Services!.GetRequiredService<McpResourceSubscriptionRegistry>().Subscribe(request.Params.Uri);
                return ValueTask.FromResult(new EmptyResult());
            })
            .WithUnsubscribeFromResourcesHandler(static (request, _) =>
            {
                request.Services!.GetRequiredService<McpResourceSubscriptionRegistry>().Unsubscribe(request.Params.Uri);
                return ValueTask.FromResult(new EmptyResult());
            })
            .WithSubscriptionsListenHandler(static (request, cancellationToken) =>
                McpSubscriptionsListener.HandleAsync(request, cancellationToken));

        IHost host = builder.Build();
        try
        {
            using IServiceScope scope = host.Services.CreateScope();
            string? localPassword = null;
            if (McpConnectionBootstrap.UsesDefaultLocalDatabase(scdmsOptions))
            {
                DatabaseCredential credential = await scope.ServiceProvider
                    .GetRequiredService<DatabaseCredentialBootstrap>()
                    .EnsureDefaultAsync()
                    .ConfigureAwait(false);
                localPassword = credential.Password;
            }

            scope.ServiceProvider.GetRequiredService<IConnectionRegistry>()
                .Upsert(McpConnectionBootstrap.BuildSession(scdmsOptions, mcpOptions, localPassword));
        }
        catch (Exception exception)
        {
            await Console.Error.WriteLineAsync($"SCDMS MCP: could not initialise the database connection: {exception.Message}").ConfigureAwait(false);
            throw;
        }

        await Console.Error.WriteLineAsync(
                $"SCDMS MCP ready — readOnly={mcpOptions.ReadOnly}, " +
                $"target={(scdmsOptions.HasDefaultServer ? scdmsOptions.DefaultServerHost : McpConnectionBootstrap.ResolveLocalPath(scdmsOptions))}")
            .ConfigureAwait(false);
        await host.RunAsync().ConfigureAwait(false);
    }

    private static bool ContainsFlag(string[] args, string flag) =>
        args.Any(argument => string.Equals(argument, flag, StringComparison.OrdinalIgnoreCase));

    private static bool TryGetFlagValue(string[] args, string flag, out string? value)
    {
        for (int index = 0; index < args.Length; index++)
        {
            if (string.Equals(args[index], flag, StringComparison.OrdinalIgnoreCase))
            {
                value = index + 1 < args.Length ? args[index + 1] : null;
                return true;
            }
        }

        value = null;
        return false;
    }
}
