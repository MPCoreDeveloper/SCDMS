using System.Net;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.HttpOverrides;
using SafeWebCore.Extensions;
using SharpCoreDB;
using ModelContextProtocol.AspNetCore;
using ModelContextProtocol.Server;
using Scdms.Mcp;
using Scdms.Models;
using Scdms.Services;

namespace Scdms;

/// <summary>
/// Host (Kestrel), DI and middleware configuration helpers. Kept in a dedicated type so the
/// top-level statements in Program.cs stay within the S3776 cognitive-complexity budget.
/// </summary>
internal static class ScdmsStartup
{
    /// <summary>
    /// Configures the Kestrel listener. Desktop mode serves HTTPS with a locally generated
    /// self-signed localhost certificate; container mode (SCDMS__EnableHttps=false) serves
    /// plain HTTP on <see cref="ScdmsOptions.HttpPort"/> behind a TLS-terminating proxy.
    /// </summary>
    public static void ConfigureKestrel(WebApplicationBuilder builder, ScdmsOptions scdmsOptions)
    {
        builder.WebHost.ConfigureKestrel(kestrel =>
        {
            if (IPAddress.TryParse(scdmsOptions.BindAddress, out var bindAddress))
            {
                if (scdmsOptions.EnableHttps)
                {
                    var localhostCertificate = LocalhostCertificateProvider.GetOrCreateCertificate();
                    kestrel.Listen(bindAddress, scdmsOptions.HttpsPort, listen => listen.UseHttps(localhostCertificate));
                }
                else
                {
                    kestrel.Listen(bindAddress, scdmsOptions.HttpPort);
                }

                return;
            }

            if (scdmsOptions.EnableHttps)
            {
                var localhostCertificate = LocalhostCertificateProvider.GetOrCreateCertificate();
                kestrel.ListenLocalhost(scdmsOptions.HttpsPort, listen => listen.UseHttps(localhostCertificate));
            }
            else
            {
                kestrel.ListenLocalhost(scdmsOptions.HttpPort);
            }
        });
    }

    /// <summary>
    /// Registers SCDMS services, session state, DataProtection (keys persisted under the
    /// SCDMS data root so they survive container restarts) and optional forwarded-headers
    /// support for reverse-proxy deployments.
    /// </summary>
    public static void ConfigureServices(WebApplicationBuilder builder, ScdmsOptions scdmsOptions)
    {
        builder.Services.Configure<ScdmsOptions>(builder.Configuration.GetSection(ScdmsOptions.SectionName));
        builder.Services.AddHttpContextAccessor();

        // Credential vault + the shared Data Protection key ring (ADR-0006). Keys live under the SCDMS
        // data root so they survive container restarts and are shared with the MCP host.
        builder.Services.AddScdmsCredentialVault();

        // Reverse-proxy deployments (container + TLS-terminating proxy) need SCDMS to trust
        // X-Forwarded-For/X-Forwarded-Proto so redirects, CSP and scheme checks stay correct.
        // Opt in explicitly with SCDMS__UseForwardedHeaders=true; headers are otherwise ignored.
        if (scdmsOptions.UseForwardedHeaders)
        {
            builder.Services.Configure<ForwardedHeadersOptions>(options =>
            {
                options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
                options.KnownIPNetworks.Clear();
                options.KnownProxies.Clear();
            });
        }

        builder.Services.AddDistributedMemoryCache();
        builder.Services.AddSession(options =>
        {
            options.Cookie.Name = ".SCDMS.Session";
            options.Cookie.HttpOnly = true;
            options.Cookie.IsEssential = true;
            // Desktop mode always serves HTTPS (Secure cookie). In HTTP/container mode the cookie
            // follows the request scheme, which becomes https when the reverse proxy is trusted
            // (SCDMS__UseForwardedHeaders=true + X-Forwarded-Proto).
            options.Cookie.SecurePolicy = scdmsOptions.EnableHttps ? CookieSecurePolicy.Always : CookieSecurePolicy.SameAsRequest;
            options.Cookie.SameSite = SameSiteMode.Lax;
            options.IdleTimeout = TimeSpan.FromMinutes(20);
        });

        const string CspSelf = "'self'";

        builder.Services.AddNetSecureHeadersStrictAPlus(options =>
        {
            options.Csp = options.Csp with
            {
                StyleSrc = CspSelf,
                StyleSrcElem = CspSelf,
                ImgSrc = $"{CspSelf} data:",
                FontSrc = CspSelf,
                ConnectSrc = CspSelf,
                // Trusted Types blocks innerHTML/document.write DOM manipulation used by our vanilla JS.
                // Disable both directives; we enforce XSS safety through strict CSP nonce + strict-dynamic instead.
                RequireTrustedTypesFor = string.Empty,
                TrustedTypes = string.Empty
            };
        });
        builder.Services.AddSharpCoreDB();
        builder.Services.AddSingleton<TransactionContextStore>();
        builder.Services.AddSingleton<IRecentConnectionsStore, RecentConnectionsStore>();
        builder.Services.AddSingleton<IQueryWorkspaceStore, QueryWorkspaceStore>();
builder.Services.AddSingleton<IExecutionHistoryRecorder, ExecutionHistoryRecorder>();
        builder.Services.AddSingleton<ISampleDatabaseCatalog, SampleDatabaseCatalog>();
        builder.Services.AddScoped<IViewerConnectionService, ViewerConnectionService>();
        builder.Services.AddSingleton<HttpConnectionSessionStore>();
        builder.Services.AddSingleton<InMemoryConnectionSessionStore>();
        builder.Services.AddSingleton<IConnectionSessionStore, AmbientConnectionSessionStore>();
        builder.Services.Configure<McpOptions>(builder.Configuration.GetSection(McpOptions.SectionName));
        builder.Services.AddScoped<IConnectionRegistry, ConnectionRegistry>();
        builder.Services.AddScoped<IViewerTransactionService, ViewerTransactionService>();
        builder.Services.AddScoped<ViewerSessionServices>();
        builder.Services.AddScoped<IMetadataService, MetadataService>();
builder.Services.AddScoped<ICatalogService, CatalogService>();
        builder.Services.AddScoped<IViewerQueryService, ViewerQueryService>();
        builder.Services.AddScoped<ITableDataService, TableDataService>();
        builder.Services.AddScoped<ITableDataEditService, TableDataEditService>();
        builder.Services.AddScoped<ITableDesignerService, TableDesignerService>();
        builder.Services.AddScoped<ISqlScriptExportService, SqlScriptExportService>();
        builder.Services.AddScoped<ISqlScriptImportService, SqlScriptImportService>();
        builder.Services.AddScoped<IDatabaseAccountService, DatabaseAccountService>();
        builder.Services.AddScoped<IDatabaseStorageConversionService, DatabaseStorageConversionService>();
        builder.Services.AddScoped<IDatabaseBackupService, DatabaseBackupService>();
        builder.Services.AddSingleton<CapabilityContractBuilder>();
        builder.Services.AddScoped<IStudioCapabilityService, StudioCapabilityService>();
builder.Services.AddScoped<IStudioConnectionService, StudioConnectionService>();
        builder.Services.AddSingleton<IExecutionCoordinator, ExecutionCoordinator>();
builder.Services.AddSingleton<IQueryExportService, QueryExportService>();
        builder.Services.AddHttpClient();
        builder.Services.AddTransient<IUpdateCheckService>(services =>
            new GitHubUpdateCheckService(
                services.GetRequiredService<IHttpClientFactory>().CreateClient(nameof(GitHubUpdateCheckService)),
                services.GetRequiredService<Microsoft.Extensions.Options.IOptions<ScdmsOptions>>().Value));
        builder.Services.AddRazorPages();
        // Built-in MCP server (tools). The HTTP endpoint is only mapped when SCDMS:Mcp:EnableHttp=true.
        builder.Services.AddMcpServer()
            .WithHttpTransport(options => options.SessionMode = HttpServerSessionMode.Stateless)
            .WithTools<ScdmsMcpTools>()
            .WithResources<McpResources>()
            .WithPrompts<McpPrompts>();
    }

    /// <summary>
    /// Builds the request pipeline. HSTS and automatic HTTPS redirection only apply when SCDMS
    /// itself serves HTTPS; in container/HTTP mode the reverse proxy terminates TLS.
    /// </summary>
    public static void ConfigurePipeline(WebApplication app, ScdmsOptions scdmsOptions)
    {
        if (!app.Environment.IsDevelopment())
        {
            app.UseExceptionHandler("/Error");
        }

        // Reverse-proxy deployments: honor X-Forwarded-Proto/X-Forwarded-For so scheme-sensitive
        // middleware (redirects, CSP, HSTS) stays correct when TLS terminates at the proxy.
        if (scdmsOptions.UseForwardedHeaders)
        {
            app.UseForwardedHeaders();
        }

        if (scdmsOptions.EnableHttps && !app.Environment.IsDevelopment())
        {
            app.UseHsts();
        }

        if (scdmsOptions.EnableHttps)
        {
            app.UseHttpsRedirection();
        }

        app.UseNetSecureHeaders();
        app.UseStaticFiles();
        app.UseRouting();
        app.UseSession();
        app.MapRazorPages();

        // The asynchronous Studio shell is the default UI: "/" lands on /studio. The classic Razor page
        // lives at /classic (Pages/Index.cshtml) and stays reachable from the Studio header and palette.
        app.MapGet("/", () => Results.Redirect("/studio"));
        // A classic page loaded before that move still posts its forms to "/" (?handler=...). Forward
        // those requests to /classic with the method and body intact, so an open tab keeps working.
        app.MapMethods("/", ["POST", "PUT", "PATCH", "DELETE"], (HttpContext context) =>
            Results.Redirect($"/classic{context.Request.QueryString}", permanent: false, preserveMethod: true));
    }
}
