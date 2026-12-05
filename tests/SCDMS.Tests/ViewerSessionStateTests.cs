using Scdms.Models;

namespace SCDMS.Tests;

public sealed class ViewerSessionStateTests
{
    [Fact]
    public void DisplayTarget_UsesServerEndpointAndNeverExposesPassword()
    {
        ViewerSessionState session = new()
        {
            Name = "production",
            ConnectionMode = ViewerConnectionMode.Server,
            ServerHost = "db.example.com",
            ServerPort = 5001,
            ServerDatabase = "catalog",
            Password = "do-not-display" // NOSONAR(S2068): test-only fixture value
        };

        Assert.Equal("db.example.com:5001/catalog", session.DisplayTarget);
        Assert.True(session.ServerUseSsl);
        Assert.False(session.ServerPreferHttp3);
        Assert.DoesNotContain("do-not-display", session.DisplayTarget, StringComparison.Ordinal);
    }

    [Fact]
    public void ServerTransport_DefaultsToHttp2ForTcpOnlyContainers()
    {
        Assert.False(new ScdmsOptions().DefaultServerPreferHttp3);
        Assert.False(new ConnectionRequest().ServerPreferHttp3);
        Assert.False(new ConnectionProfile
        {
            Name = "server",
            ConnectionMode = ViewerConnectionMode.Server
        }.ServerPreferHttp3);
        Assert.False(new ViewerSessionState
        {
            Name = "server",
            ConnectionMode = ViewerConnectionMode.Server,
            Password = "secret" // NOSONAR(S2068): test-only fixture value
        }.ServerPreferHttp3);
    }

    [Fact]
    public void DisplayTarget_UsesLocalPathForDirectoryDatabase()
    {
        ViewerSessionState session = new()
        {
            Name = "local",
            ConnectionMode = ViewerConnectionMode.Local,
            LocalDatabasePath = @"C:\data\catalog", // NOSONAR(S1075): test-only fixture
            Password = "secret" // NOSONAR(S2068): test-only fixture value
        };

        Assert.Equal(@"C:\data\catalog", session.DisplayTarget);
    }

    [Fact]
    public void DisplayTarget_UsesEmptyStringWhenLocalPathIsMissing()
    {
        ViewerSessionState session = new()
        {
            Name = "local",
            ConnectionMode = ViewerConnectionMode.Local,
            LocalDatabasePath = null,
            Password = "secret" // NOSONAR(S2068): test-only fixture value
        };

        Assert.Equal(string.Empty, session.DisplayTarget);
    }
}
