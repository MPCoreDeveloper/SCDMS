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
            Password = "do-not-display"
        };

        Assert.Equal("db.example.com:5001/catalog", session.DisplayTarget);
        Assert.True(session.ServerUseSsl);
        Assert.True(session.ServerPreferHttp3);
        Assert.DoesNotContain("do-not-display", session.DisplayTarget, StringComparison.Ordinal);
    }

    [Fact]
    public void DisplayTarget_UsesLocalPathForDirectoryDatabase()
    {
        ViewerSessionState session = new()
        {
            Name = "local",
            ConnectionMode = ViewerConnectionMode.Local,
            LocalDatabasePath = @"C:\data\catalog",
            Password = "secret"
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
            Password = "secret"
        };

        Assert.Equal(string.Empty, session.DisplayTarget);
    }
}
