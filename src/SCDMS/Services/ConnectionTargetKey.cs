using Scdms.Models;

namespace Scdms.Services;

/// <summary>
/// Builds the stable, credential-free workspace scope key for a connection.
/// </summary>
public static class ConnectionTargetKey
{
    public static string? Build(ViewerSessionState? session)
    {
        if (session is null)
        {
            return null;
        }

        return session.ConnectionMode switch
        {
            ViewerConnectionMode.Server =>
                $"server:{session.ServerHost}:{session.ServerPort}/{session.ServerDatabase}".ToLowerInvariant(),
            ViewerConnectionMode.Local when !string.IsNullOrWhiteSpace(session.LocalDatabasePath) =>
                $"local:{session.LocalDatabasePath}",
            _ => null
        };
    }
}
