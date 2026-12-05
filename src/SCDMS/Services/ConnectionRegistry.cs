using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Scdms.Models;

namespace Scdms.Services;

/// <summary>
/// Stores open connections in the ASP.NET session. The registry migrates the legacy
/// single-connection session key on first use so existing browser sessions survive deployment.
/// </summary>
public sealed class ConnectionRegistry(IHttpContextAccessor httpContextAccessor) : IConnectionRegistry
{
    private const string RegistrySessionKey = "Scdms.ConnectionRegistry";
    private const string LegacySessionKey = "Scdms.ActiveConnection";
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private readonly IHttpContextAccessor _httpContextAccessor = httpContextAccessor;

    public Guid? ActiveConnectionId => Load().ActiveConnectionId;

    public IReadOnlyList<RegisteredConnection> GetAll() => [.. Load().Connections];

    public RegisteredConnection? Get(Guid id) =>
        Load().Connections.FirstOrDefault(connection => connection.Id == id);

    public ViewerSessionState? GetActiveSession()
    {
        RegistryState state = Load();
        if (state.ActiveConnectionId is not Guid activeId)
        {
            return null;
        }

        return state.Connections.FirstOrDefault(connection => connection.Id == activeId)?.Session;
    }

    public RegisteredConnection Upsert(
        ViewerSessionState session,
        Guid? existingId = null,
        bool activate = true)
    {
        ArgumentNullException.ThrowIfNull(session);

        RegistryState state = Load();
        DateTimeOffset now = DateTimeOffset.UtcNow;
        int existingIndex = existingId is Guid id
            ? state.Connections.FindIndex(connection => connection.Id == id)
            : -1;
        RegisteredConnection record = new()
        {
            Id = existingIndex >= 0 ? state.Connections[existingIndex].Id : Guid.NewGuid(),
            Session = session,
            LastUsedUtc = now
        };

        if (existingIndex >= 0)
        {
            state.Connections[existingIndex] = record;
        }
        else
        {
            state.Connections.Add(record);
        }

        if (activate || state.ActiveConnectionId is null)
        {
            state.ActiveConnectionId = record.Id;
        }

        Save(state);
        return record;
    }

    public bool Activate(Guid id)
    {
        RegistryState state = Load();
        int index = state.Connections.FindIndex(connection => connection.Id == id);
        if (index < 0)
        {
            return false;
        }

        state.Connections[index] = state.Connections[index] with { LastUsedUtc = DateTimeOffset.UtcNow };
        state.ActiveConnectionId = id;
        Save(state);
        return true;
    }

    public bool Remove(Guid id)
    {
        RegistryState state = Load();
        int removed = state.Connections.RemoveAll(connection => connection.Id == id);
        if (removed == 0)
        {
            return false;
        }

        if (state.ActiveConnectionId == id)
        {
            state.ActiveConnectionId = state.Connections
                .OrderByDescending(connection => connection.LastUsedUtc)
                .Select(connection => (Guid?)connection.Id)
                .FirstOrDefault();
        }

        Save(state);
        return true;
    }

    public void Clear()
    {
        ISession session = GetSession();
        session.Remove(RegistrySessionKey);
        session.Remove(LegacySessionKey);
    }

    private RegistryState Load()
    {
        ISession session = GetSession();
        string? serialized = session.GetString(RegistrySessionKey);
        if (!string.IsNullOrWhiteSpace(serialized))
        {
            try
            {
                RegistryState? parsed = JsonSerializer.Deserialize<RegistryState>(serialized, JsonOptions);
                if (parsed is not null)
                {
                    return Normalize(parsed);
                }
            }
            catch (JsonException)
            {
                session.Remove(RegistrySessionKey);
            }
        }

        RegistryState migrated = MigrateLegacySession(session);
        if (migrated.Connections.Count > 0)
        {
            Save(migrated);
        }

        return migrated;
    }

    private static RegistryState MigrateLegacySession(ISession session)
    {
        string? legacy = session.GetString(LegacySessionKey);
        if (string.IsNullOrWhiteSpace(legacy))
        {
            return new RegistryState();
        }

        try
        {
            ViewerSessionState? state = JsonSerializer.Deserialize<ViewerSessionState>(legacy, JsonOptions);
            if (state is null)
            {
                return new RegistryState();
            }

            RegisteredConnection connection = new()
            {
                Id = Guid.NewGuid(),
                Session = state,
                LastUsedUtc = state.ConnectedAtUtc
            };
            session.Remove(LegacySessionKey);
            return new RegistryState
            {
                ActiveConnectionId = connection.Id,
                Connections = [connection]
            };
        }
        catch (JsonException)
        {
            session.Remove(LegacySessionKey);
            return new RegistryState();
        }
    }

    private static RegistryState Normalize(RegistryState state)
    {
        state.Connections ??= [];
        state.Connections = state.Connections
            .Where(connection => connection.Id != Guid.Empty && connection.Session is not null)
            .GroupBy(connection => connection.Id)
            .Select(group => group.OrderByDescending(connection => connection.LastUsedUtc).First())
            .OrderBy(connection => connection.LastUsedUtc)
            .ToList();

        if (state.ActiveConnectionId is Guid activeId
            && state.Connections.Any(connection => connection.Id == activeId))
        {
            return state;
        }

        state.ActiveConnectionId = state.Connections
            .OrderByDescending(connection => connection.LastUsedUtc)
            .Select(connection => (Guid?)connection.Id)
            .FirstOrDefault();
        return state;
    }

    private void Save(RegistryState state) =>
        GetSession().SetString(RegistrySessionKey, JsonSerializer.Serialize(state, JsonOptions));

    private ISession GetSession() => _httpContextAccessor.HttpContext?.Session
        ?? throw new InvalidOperationException("The current HTTP session is not available.");

    private sealed class RegistryState
    {
        public Guid? ActiveConnectionId { get; set; }

        public List<RegisteredConnection> Connections { get; set; } = [];
    }
}
