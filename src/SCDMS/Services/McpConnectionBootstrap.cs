using Scdms.Models;

namespace Scdms.Services;

/// <summary>
/// Builds the single database connection the built-in MCP server exposes, from configuration.
/// Server mode is used when <see cref="ScdmsOptions.DefaultServerHost"/> is set; otherwise the
/// default local directory database is used.
/// </summary>
public static class McpConnectionBootstrap
{
    public static ViewerSessionState BuildSession(ScdmsOptions options, McpOptions mcp, string? localPassword = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(mcp);

        if (options.HasDefaultServer)
        {
            return new ViewerSessionState
            {
                Name = $"{options.DefaultServerHost}:{options.DefaultServerPort}/{options.DefaultServerDatabase}",
                ConnectionMode = ViewerConnectionMode.Server,
                ServerHost = options.DefaultServerHost.Trim(),
                ServerPort = options.DefaultServerPort,
                ServerDatabase = options.DefaultServerDatabase,
                ServerUsername = options.DefaultServerUsername,
                ServerUseSsl = options.DefaultServerUseSsl,
                ServerPreferHttp3 = options.DefaultServerPreferHttp3,
                SafeModeEnabled = true,
                Password = options.DefaultServerPassword,
                ConnectedAtUtc = DateTimeOffset.UtcNow
            };
        }

        return new ViewerSessionState
        {
            Name = options.DefaultDatabaseName,
            ConnectionMode = ViewerConnectionMode.Local,
            LocalDatabasePath = ResolveLocalPath(options),
            LocalStorageMode = DatabaseStorageMode.Directory,
            LocalReadOnly = mcp.ReadOnly,
            SafeModeEnabled = true,
            // ADR-0006: the caller resolves this from the credential vault; SCDMS has no default password.
            Password = localPassword ?? string.Empty,
            ConnectedAtUtc = DateTimeOffset.UtcNow
        };
    }

    public static string ResolveLocalPath(ScdmsOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        return string.IsNullOrWhiteSpace(options.DefaultDatabasePath)
            ? Path.Combine(ScdmsPaths.DefaultDataDirectory, options.DefaultDatabaseName)
            : Path.GetFullPath(options.DefaultDatabasePath);
    }

    /// <summary>
    /// True when the MCP connection targets the built-in default local database, which may need to be
    /// created on first launch (mirrors the web studio's first-run behaviour).
    /// </summary>
    public static bool UsesDefaultLocalDatabase(ScdmsOptions options) =>
        !options.HasDefaultServer && string.IsNullOrWhiteSpace(options.DefaultDatabasePath);
}
