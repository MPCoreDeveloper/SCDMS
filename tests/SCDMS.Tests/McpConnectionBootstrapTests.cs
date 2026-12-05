using Scdms.Models;
using Scdms.Services;

namespace Scdms.Tests;

public sealed class McpConnectionBootstrapTests
{
    [Fact]
    public void BuildSession_ServerMode_UsesDefaultServerSettings()
    {
        ScdmsOptions options = new()
        {
            DefaultServerHost = "db.example.com",
            DefaultServerPort = 5001,
            DefaultServerDatabase = "catalog",
            DefaultServerUsername = "writer",
            DefaultServerPassword = "server-secret", // NOSONAR(S2068): test-only fixture value
            DefaultServerUseSsl = true
        };

        ViewerSessionState session = McpConnectionBootstrap.BuildSession(options, new McpOptions());

        Assert.Equal(ViewerConnectionMode.Server, session.ConnectionMode);
        Assert.Equal("db.example.com", session.ServerHost);
        Assert.Equal(5001, session.ServerPort);
        Assert.Equal("catalog", session.ServerDatabase);
        Assert.Equal("writer", session.ServerUsername);
        Assert.True(session.SafeModeEnabled);
        Assert.Equal("db.example.com:5001/catalog", session.DisplayTarget);
        Assert.DoesNotContain("server-secret", session.DisplayTarget, StringComparison.Ordinal);
    }

    [Fact]
    public void BuildSession_LocalMode_RespectsReadOnlyAndResolvesDefaultPath()
    {
        ScdmsOptions options = new()
        {
            DefaultDatabaseName = "scdb",
            DefaultDatabasePassword = "scdb", // NOSONAR(S2068): test-only fixture value
            DefaultDatabasePath = string.Empty
        };

        ViewerSessionState session = McpConnectionBootstrap.BuildSession(options, new McpOptions { ReadOnly = true });

        Assert.Equal(ViewerConnectionMode.Local, session.ConnectionMode);
        Assert.True(session.LocalReadOnly);
        Assert.True(session.SafeModeEnabled);
        Assert.Equal(DatabaseStorageMode.Directory, session.LocalStorageMode);
        Assert.NotNull(session.LocalDatabasePath);
        Assert.EndsWith("scdb", session.LocalDatabasePath, StringComparison.Ordinal);
    }

    [Fact]
    public void BuildSession_LocalMode_ReadWriteDisablesEngineReadOnly()
    {
        ViewerSessionState session = McpConnectionBootstrap.BuildSession(
            new ScdmsOptions { DefaultDatabaseName = "data" },
            new McpOptions { ReadOnly = false });

        Assert.False(session.LocalReadOnly);
    }

    [Fact]
    public void UsesDefaultLocalDatabase_IsTrueOnlyWithoutServerOrExplicitPath()
    {
        Assert.True(McpConnectionBootstrap.UsesDefaultLocalDatabase(new ScdmsOptions()));
        Assert.False(McpConnectionBootstrap.UsesDefaultLocalDatabase(new ScdmsOptions { DefaultServerHost = "db.example.com" }));
        Assert.False(McpConnectionBootstrap.UsesDefaultLocalDatabase(
            new ScdmsOptions { DefaultDatabasePath = Path.Combine(Path.GetTempPath(), "mcp-explicit") }));
    }

    [Fact]
    public void ResolveLocalPath_UsesExplicitAbsolutePath()
    {
        string path = Path.Combine(Path.GetTempPath(), "mcp", "demo.scdb");
        Assert.Equal(
            Path.GetFullPath(path),
            McpConnectionBootstrap.ResolveLocalPath(new ScdmsOptions { DefaultDatabasePath = path }));
    }
}
