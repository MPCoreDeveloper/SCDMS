using Scdms.Models;

namespace Scdms.Services;

/// <summary>
/// Session-scoped store of all open connections. It persists full session state (including
/// credentials) only in the server-side ASP.NET session and never exposes that state directly.
/// </summary>
public interface IConnectionRegistry
{
    Guid? ActiveConnectionId { get; }

    IReadOnlyList<RegisteredConnection> GetAll();

    RegisteredConnection? Get(Guid id);

    ViewerSessionState? GetActiveSession();

    /// <summary>
    /// Adds or replaces a connection. Replacing keeps the existing id and activation semantics.
    /// </summary>
    RegisteredConnection Upsert(ViewerSessionState session, Guid? existingId = null, bool activate = true);

    bool Activate(Guid id);

    bool Remove(Guid id);

    void Clear();
}
