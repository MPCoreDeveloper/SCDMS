using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Scdms.Models;
using Scdms.Services;

namespace Scdms.Tests;

public sealed class ConnectionRegistryTests
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    [Fact]
    public void Registry_AddsReplacesActivatesAndRemovesConnections()
    {
        RecordingSession session = new();
        ConnectionRegistry registry = CreateRegistry(session);
        ViewerSessionState first = CreateSession("first", @"C:\data\first.db"); // NOSONAR(S1075): test-only fixture
        ViewerSessionState second = CreateSession("second", @"C:\data\second.db"); // NOSONAR(S1075): test-only fixture

        RegisteredConnection one = registry.Upsert(first);
        RegisteredConnection two = registry.Upsert(second, activate: false);

        Assert.Equal(one.Id, registry.ActiveConnectionId);
        Assert.Equal(2, registry.GetAll().Count);
        Assert.Equal("first", registry.GetActiveSession()?.Name);
        Assert.Null(registry.Get(Guid.NewGuid()));
        Assert.False(registry.Activate(Guid.NewGuid()));

        Assert.True(registry.Activate(two.Id));
        Assert.Equal("second", registry.GetActiveSession()?.Name);

        RegisteredConnection replaced = registry.Upsert(first with { Name = "first-updated" }, one.Id);
        Assert.Equal(one.Id, replaced.Id);
        Assert.Equal("first-updated", registry.Get(one.Id)?.Session.Name);
        Assert.Equal(2, registry.GetAll().Count);

        Assert.True(registry.Remove(two.Id));
        Assert.Equal(one.Id, registry.ActiveConnectionId);
        Assert.True(registry.Remove(one.Id));
        Assert.Null(registry.ActiveConnectionId);
        Assert.Empty(registry.GetAll());
    }

    [Fact]
    public void Registry_FirstInactiveUpsertStillBecomesActiveAndClearRemovesEverything()
    {
        RecordingSession session = new();
        ConnectionRegistry registry = CreateRegistry(session);
        session.SetString("Scdms.ActiveConnection", "legacy"); // NOSONAR(S1192): test-only fixture

        RegisteredConnection only = registry.Upsert(CreateSession("only", @"C:\data\only.db"), activate: false); // NOSONAR(S1075): test-only fixture

        Assert.Equal(only.Id, registry.ActiveConnectionId);
        registry.Clear();
        Assert.Null(registry.ActiveConnectionId);
        Assert.Empty(registry.GetAll());
        Assert.Null(session.GetString("Scdms.ActiveConnection"));
    }

    [Fact]
    public void Registry_RemoveActiveSelectsMostRecentlyUsedRemainingConnection()
    {
        RecordingSession session = new();
        ConnectionRegistry registry = CreateRegistry(session);
        RegisteredConnection one = registry.Upsert(CreateSession("one", @"C:\data\one.db")); // NOSONAR(S1075): test-only fixture
        RegisteredConnection two = registry.Upsert(CreateSession("two", @"C:\data\two.db"), activate: false); // NOSONAR(S1075): test-only fixture
        _ = registry.Upsert(CreateSession("three", @"C:\data\three.db"), activate: false); // NOSONAR(S1075): test-only fixture
        Assert.True(registry.Activate(two.Id));
        Assert.True(registry.Activate(one.Id));

        Assert.True(registry.Remove(one.Id));

        Assert.Equal(two.Id, registry.ActiveConnectionId);
    }

    [Fact]
    public void Registry_RemoveNonActiveKeepsCurrentActiveConnection()
    {
        RecordingSession session = new();
        ConnectionRegistry registry = CreateRegistry(session);
        RegisteredConnection one = registry.Upsert(CreateSession("one", @"C:\data\one.db")); // NOSONAR(S1075): test-only fixture
        RegisteredConnection two = registry.Upsert(CreateSession("two", @"C:\data\two.db"), activate: false); // NOSONAR(S1075): test-only fixture
        _ = registry.Upsert(CreateSession("three", @"C:\data\three.db"), activate: false); // NOSONAR(S1075): test-only fixture

        Assert.True(registry.Remove(two.Id));

        Assert.Equal(one.Id, registry.ActiveConnectionId);
    }

    [Fact]
    public void Registry_RejectsNullSessionAndClearRemovesLateLegacyState()
    {
        RecordingSession session = new();
        ConnectionRegistry registry = CreateRegistry(session);
        Assert.Throws<ArgumentNullException>(() => registry.Upsert(null!));

        _ = registry.Upsert(CreateSession("one", @"C:\data\one.db")); // NOSONAR(S1075): test-only fixture
        session.SetString("Scdms.ActiveConnection", "late-legacy");
        registry.Clear();

        Assert.Null(session.GetString("Scdms.ActiveConnection"));
    }

    [Fact]
    public void Registry_DuplicateIdsKeepNewestEntry()
    {
        RecordingSession session = new();
        DateTimeOffset now = DateTimeOffset.UtcNow;
        Guid duplicateId = Guid.NewGuid();
        string payload = JsonSerializer.Serialize(new
        {
            activeConnectionId = duplicateId,
            connections = new object[]
            {
                new { id = duplicateId, session = CreateSession("old", @"C:\data\old.db"), lastUsedUtc = now.AddMinutes(-5) }, // NOSONAR(S1075): test-only fixture
                new { id = duplicateId, session = CreateSession("new", @"C:\data\new.db"), lastUsedUtc = now } // NOSONAR(S1075): test-only fixture
            }
        }, JsonOptions);
        session.SetString("Scdms.ConnectionRegistry", payload); // NOSONAR(S1192): test-only fixture
        ConnectionRegistry registry = CreateRegistry(session);

        RegisteredConnection entry = Assert.Single(registry.GetAll());
        Assert.Equal("new", entry.Session.Name);
    }

    [Fact]
    public void Registry_MigratesLegacySingleConnectionSession()
    {
        RecordingSession session = new();
        ViewerSessionState legacy = CreateSession("legacy", @"C:\data\legacy.db"); // NOSONAR(S1075): test-only fixture
        session.SetString("Scdms.ActiveConnection", JsonSerializer.Serialize(legacy, JsonOptions));
        ConnectionRegistry registry = CreateRegistry(session);

        ViewerSessionState? active = registry.GetActiveSession();

        Assert.NotNull(active);
        Assert.Equal("legacy", active.Name);
        Assert.Null(session.GetString("Scdms.ActiveConnection"));
        Assert.Single(registry.GetAll());
        Assert.Equal("legacy", CreateRegistry(session).GetActiveSession()?.Name);
    }

    [Fact]
    public void Registry_DiscardsMalformedStateAndLegacyJson()
    {
        RecordingSession session = new();
        session.SetString("Scdms.ConnectionRegistry", "{not-json");
        session.SetString("Scdms.ActiveConnection", "{also-not-json");
        ConnectionRegistry registry = CreateRegistry(session);

        Assert.Null(registry.GetActiveSession());
        Assert.Empty(registry.GetAll());
        Assert.Null(session.GetString("Scdms.ActiveConnection"));
        Assert.Null(session.GetString("Scdms.ConnectionRegistry"));
    }

    [Fact]
    public void Registry_NormalizesInvalidEntriesAndFallsBackToMostRecentActiveConnection()
    {
        RecordingSession session = new();
        DateTimeOffset now = DateTimeOffset.UtcNow;
        Guid missingActive = Guid.NewGuid();
        Guid oldId = Guid.NewGuid();
        Guid newId = Guid.NewGuid();
        string payload = JsonSerializer.Serialize(new
        {
            activeConnectionId = missingActive,
            connections = new object[]
            {
                new { id = oldId, session = CreateSession("old", @"C:\data\old.db"), lastUsedUtc = now.AddHours(-2) }, // NOSONAR(S1075): test-only fixture
                new { id = newId, session = CreateSession("new", @"C:\data\new.db"), lastUsedUtc = now }, // NOSONAR(S1075): test-only fixture
                new { id = Guid.Empty, session = CreateSession("empty", @"C:\data\empty.db"), lastUsedUtc = now }, // NOSONAR(S1075): test-only fixture
                new { id = Guid.NewGuid(), session = (ViewerSessionState?)null, lastUsedUtc = now }
            }
        }, JsonOptions);
        session.SetString("Scdms.ConnectionRegistry", payload);
        ConnectionRegistry registry = CreateRegistry(session);

        Assert.Equal("new", registry.GetActiveSession()?.Name);
        Assert.Equal(2, registry.GetAll().Count);
        Assert.Equal(newId, registry.ActiveConnectionId);
    }

    [Fact]
    public void Registry_HandlesExplicitNullConnectionList()
    {
        RecordingSession session = new();
        session.SetString(
            "Scdms.ConnectionRegistry",
            "{\"activeConnectionId\":null,\"connections\":null}");
        ConnectionRegistry registry = CreateRegistry(session);

        Assert.Null(registry.GetActiveSession());
        Assert.Empty(registry.GetAll());
    }

    [Fact]
    public void ConnectionDescriptor_DoesNotSerializePassword()
    {
        ViewerSessionState session = CreateSession("local", @"C:\data\demo.db") with { Password = "super-secret" }; // NOSONAR(S2068): test-only fixture value
        CapabilityContractBuilder builder = new();
        ConnectionDescriptor descriptor = new()
        {
            Id = Guid.NewGuid(),
            Name = session.Name,
            ConnectionMode = session.ConnectionMode,
            DisplayTarget = session.DisplayTarget,
            LocalStorageMode = session.LocalStorageMode.ToString(),
            LocalReadOnly = session.LocalReadOnly,
            IsActive = true,
            ConnectedAtUtc = session.ConnectedAtUtc,
            LastUsedUtc = session.ConnectedAtUtc,
            Capabilities = builder.Build(session)
        };

        string json = JsonSerializer.Serialize(descriptor, JsonOptions);

        Assert.DoesNotContain("super-secret", json, StringComparison.Ordinal);

        // The concept may be named in a capability reason ("…DeleteUser/ChangeUserPassword…"); what must
        // never travel is a credential, so the assertion is structural: no property is called password and
        // the session value above is absent.
        AssertNoPasswordProperty(JsonDocument.Parse(json).RootElement);
        Assert.Contains("demo.db", json, StringComparison.OrdinalIgnoreCase);
    }

    private static void AssertNoPasswordProperty(JsonElement element)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                foreach (JsonProperty property in element.EnumerateObject())
                {
                    Assert.DoesNotContain("password", property.Name, StringComparison.OrdinalIgnoreCase);
                    AssertNoPasswordProperty(property.Value);
                }

                break;

            case JsonValueKind.Array:
                foreach (JsonElement item in element.EnumerateArray())
                {
                    AssertNoPasswordProperty(item);
                }

                break;

            default:
                break;
        }
    }

    private static ConnectionRegistry CreateRegistry(RecordingSession session)
    {
        DefaultHttpContext context = new()
        {
            Session = session
        };
        HttpContextAccessor accessor = new() { HttpContext = context };
        return new ConnectionRegistry(new HttpConnectionSessionStore(accessor));
    }

    private static ViewerSessionState CreateSession(string name, string path) => new()
    {
        Name = name,
        ConnectionMode = ViewerConnectionMode.Local,
        LocalDatabasePath = path,
        Password = "secret" // NOSONAR(S2068): test-only fixture value
    };

    private sealed class RecordingSession : ISession
    {
        private readonly Dictionary<string, byte[]> _values = new(StringComparer.Ordinal);

        public bool IsAvailable => true;

        public string Id { get; } = Guid.NewGuid().ToString("N");

        public IEnumerable<string> Keys => _values.Keys;

        public void Clear() => _values.Clear();

        public Task CommitAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task LoadAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

        public void Remove(string key) => _values.Remove(key);

        public void Set(string key, byte[] value) => _values[key] = value;

        public bool TryGetValue(string key, out byte[] value) => _values.TryGetValue(key, out value!);
    }
}
