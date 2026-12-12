using System.Net;
using Scdms;
using Scdms.Mcp;
using Scdms.Models;
using Scdms.Services;

// ── Built-in MCP server (stdio) ───────────────────────────────────────────
// scdms --mcp [--mcp-readwrite] [--mcp-readonly] [--mcp-database <path>] [--mcp-server <host>]
if (await ScdmsMcpServer.TryRunStdioAsync(args).ConfigureAwait(false))
{
    return;
}

// ── CLI entry points (exit without starting the web host) ─────────────────
if (args.Contains("--version", StringComparer.OrdinalIgnoreCase))
{
    Console.WriteLine($"SCDMS {ScdmsVersion.Current}");
    return;
}

if (args.Contains("--check-update", StringComparer.OrdinalIgnoreCase) ||
    args.Contains("--update", StringComparer.OrdinalIgnoreCase))
{
    await UpdateCli.RunAsync(openReleasePage: args.Contains("--update", StringComparer.OrdinalIgnoreCase))
        .ConfigureAwait(false);
    return;
}


var builder = WebApplication.CreateBuilder(args);

var scdmsOptions = builder.Configuration.GetSection(ScdmsOptions.SectionName).Get<ScdmsOptions>() ?? new ScdmsOptions();
var mcpOptions = builder.Configuration.GetSection(McpOptions.SectionName).Get<McpOptions>() ?? new McpOptions();

// Container support: apply an optional data-root override (SCDMS__DataDirectory) before any
// store touches disk, then run the one-time migration of legacy SharpCoreDB.WebViewer data.
ScdmsPaths.Initialize(scdmsOptions.DataDirectory);
UserDataMigration.MigrateIfNeeded();

// HTTPS without requiring the .NET SDK: bind Kestrel to a locally generated,
// self-signed localhost certificate (see Services/LocalhostCertificateProvider.cs).
// In container deployments (SCDMS__EnableHttps=false) SCDMS serves plain HTTP on
// HttpPort and a reverse proxy terminates TLS, so no certificate is generated.
// Host, DI and middleware configuration lives in ScdmsStartup so the top-level
// statements stay within the S3776 cognitive-complexity budget.
ScdmsStartup.ConfigureKestrel(builder, scdmsOptions);
ScdmsStartup.ConfigureServices(builder, scdmsOptions);

var app = builder.Build();

ScdmsStartup.ConfigurePipeline(app, scdmsOptions);

// Minimal API endpoints and antiforgery middleware (see ScdmsEndpoints).
ScdmsEndpoints.Map(app);

// Optional HTTP MCP endpoint (/mcp) alongside the web studio (SCDMS:Mcp:EnableHttp=true).
await ScdmsMcpServer.MapHttpAsync(app, scdmsOptions, mcpOptions).ConfigureAwait(false);
// IMPORTANT: create the default "scdb" database on first launch — but only when no default
// SharpCoreDB server is configured (container/server mode talks to that server over gRPC and
// has no need for the local scratch database).
if (!scdmsOptions.HasDefaultServer)
{
    using var scope = app.Services.CreateScope();
    // ADR-0006: the database is created with a generated password that the credential vault keeps.
    // The studio shows it once; SCDMS never falls back to a well-known default.
    var credentials = scope.ServiceProvider.GetRequiredService<DatabaseCredentialBootstrap>();
    DatabaseCredential credential = await credentials.EnsureDefaultAsync().ConfigureAwait(false);
    Console.WriteLine(
        credential.IsKnown
            ? $"[SCDMS] Default database '{scdmsOptions.DefaultDatabaseName}' is ready (password supplied by the credential vault)."
            : $"[SCDMS] The credential vault has no password for '{scdmsOptions.DefaultDatabaseName}'. Open the studio and enter the master password.");
}

var endpointDisplay = IPAddress.TryParse(scdmsOptions.BindAddress, out var parsed) ? parsed.ToString() : scdmsOptions.BindAddress;
var endpointScheme = scdmsOptions.EnableHttps ? "https" : "http";
var endpointPort = scdmsOptions.EnableHttps ? scdmsOptions.HttpsPort : scdmsOptions.HttpPort;
Console.WriteLine($"SCDMS {ScdmsVersion.Display} — Sharp Core Database Management System");
Console.WriteLine($"Listening on {endpointScheme}://{endpointDisplay}:{endpointPort}");

await app.RunAsync().ConfigureAwait(false);

