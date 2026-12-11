using Scdms.Models;
using Scdms.Services;

namespace Scdms.Tests;

public sealed class WorkspaceTests
{
    [Fact]
    public void ConnectionTargetKey_BuildsStableCredentialFreeScopes()
    {
        ViewerSessionState local = new()
        {
            Name = "local",
            ConnectionMode = ViewerConnectionMode.Local,
            LocalDatabasePath = @"C:\data\demo.db", // NOSONAR(S1075): test-only fixture
            Password = "secret" // NOSONAR(S2068): test-only fixture value
        };
        ViewerSessionState server = new()
        {
            Name = "server",
            ConnectionMode = ViewerConnectionMode.Server,
            ServerHost = "DB.Example",
            ServerPort = 5001,
            ServerDatabase = "Sales",
            Password = "secret" // NOSONAR(S2068): test-only fixture value
        };

        Assert.Equal(@"local:C:\data\demo.db", ConnectionTargetKey.Build(local));
        Assert.Equal("server:db.example:5001/sales", ConnectionTargetKey.Build(server));
        Assert.Null(ConnectionTargetKey.Build(null));
        Assert.DoesNotContain("secret", ConnectionTargetKey.Build(server), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(null, null, true)]
    [InlineData(null, "local:a", true)]
    [InlineData("local:a", "local:a", true)]
    [InlineData("local:a", "local:b", false)]
    [InlineData("local:a", null, false)]
    public void WorkspaceVisibility_ResolvesTargetScopes(
        string? itemTarget,
        string? activeTarget,
        bool expected)
    {
        Assert.Equal(expected, WorkspaceVisibility.IsVisibleForTarget(itemTarget, activeTarget));
    }

    [Fact]
    public void WorkspaceVisibility_MatchesSavedQuerySlotCaseInsensitivelyByName()
    {
        SavedQueryItem item = new()
        {
            Id = Guid.NewGuid(),
            Name = "People",
            Sql = "SELECT 1;",
            ConnectionMode = ViewerConnectionMode.Local,
            TargetKey = "local:a"
        };

        Assert.True(WorkspaceVisibility.IsSameSavedQuerySlot(item, "people", ViewerConnectionMode.Local, "local:a"));
        Assert.False(WorkspaceVisibility.IsSameSavedQuerySlot(item, "people", ViewerConnectionMode.Server, "local:a"));
        Assert.False(WorkspaceVisibility.IsSameSavedQuerySlot(item, "people", ViewerConnectionMode.Local, "local:b"));
    }

    [Fact]
    public void WorkspaceVisibility_MatchesSavedQuerySlotWithMissingTargets()
    {
        // Both sides empty is the same slot: an item without a target key belongs to a caller without an
        // active target (the `?? string.Empty` fallbacks must agree on that).
        SavedQueryItem item = new()
        {
            Id = Guid.NewGuid(),
            Name = "People",
            Sql = "SELECT 1;",
            ConnectionMode = ViewerConnectionMode.Local,
            TargetKey = null
        };

        Assert.True(WorkspaceVisibility.IsSameSavedQuerySlot(item, "people", ViewerConnectionMode.Local, null));
        Assert.False(WorkspaceVisibility.IsSameSavedQuerySlot(item, "people", ViewerConnectionMode.Local, "local:a"));
    }

    [Fact]
    public void FindVisibleSavedQuery_ReturnsNullForAnUnknownId()
    {
        QueryWorkspaceState workspace = new()
        {
            SavedQueries =
            [
                new SavedQueryItem
                {
                    Id = Guid.NewGuid(),
                    Name = "saved",
                    Sql = "SELECT 1;",
                    TargetKey = "local:a"
                }
            ]
        };

        Assert.Null(WorkspaceVisibility.FindVisibleSavedQuery(workspace, Guid.NewGuid(), "local:a"));
    }

    [Fact]
    public void FindVisibleSavedQuery_RequiresBothTheIdAndTheTarget()
    {
        Guid wantedId = Guid.NewGuid();
        Guid otherTargetId = Guid.NewGuid();
        QueryWorkspaceState workspace = new()
        {
            SavedQueries =
            [
                // First entry: visible for the active target, but not the id that was asked for.
                new SavedQueryItem { Id = otherTargetId, Name = "other", Sql = "SELECT 2;", TargetKey = "local:a" },
                new SavedQueryItem { Id = wantedId, Name = "wanted", Sql = "SELECT 1;", TargetKey = "local:a" },
                new SavedQueryItem { Id = Guid.NewGuid(), Name = "hidden", Sql = "SELECT 3;", TargetKey = "local:b" }
            ]
        };

        SavedQueryItem found = Assert.IsType<SavedQueryItem>(
            WorkspaceVisibility.FindVisibleSavedQuery(workspace, wantedId, "local:a"));
        Assert.Equal(wantedId, found.Id);
        Assert.Equal("wanted", found.Name);

        // The same id on another target stays invisible: the id alone is not enough.
        Assert.Null(WorkspaceVisibility.FindVisibleSavedQuery(workspace, workspace.SavedQueries[2].Id, "local:a"));
    }

    [Fact]
    public async Task HistoryRecorder_PersistsFullSqlWithoutBoundParameterValues()
    {
        InMemoryWorkspaceStore store = new();
        ExecutionHistoryRecorder recorder = new(store);
        string sql = "SELECT * FROM people WHERE id = @id;";
        ExecutionStartContext context = new(
            ViewerConnectionMode.Local,
            "Data Source=ignored",
            @"C:\data\demo.db",
            "owner",
            TargetKey: "local:demo");

        await recorder.RecordAsync(
            new ExecutionSnapshot
            {
                Id = Guid.NewGuid(),
                Status = ExecutionLifecycle.Succeeded,
                SubmittedAtUtc = DateTimeOffset.UtcNow,
                StatementCount = 1
            },
            sql,
            context,
            TestContext.Current.CancellationToken);

        QueryHistoryItem entry = Assert.Single(store.State.History);
        Assert.Equal(sql, entry.Sql);
        Assert.Equal(string.Empty, entry.ParametersJson);
        Assert.Equal("local:demo", entry.TargetKey);
        Assert.True(entry.Succeeded);
        Assert.DoesNotContain("hunter2", entry.ParametersJson, StringComparison.Ordinal);
    }

    [Fact]
    public async Task HistoryRecorder_IgnoresNonTerminalSnapshots()
    {
        InMemoryWorkspaceStore store = new();
        ExecutionHistoryRecorder recorder = new(store);

        await recorder.RecordAsync(
            new ExecutionSnapshot
            {
                Id = Guid.NewGuid(),
                Status = ExecutionLifecycle.Running,
                SubmittedAtUtc = DateTimeOffset.UtcNow,
                StatementCount = 1
            },
            "SELECT 1;",
            new ExecutionStartContext(
                ViewerConnectionMode.Local,
                "Data Source=ignored",
                "demo",
                "owner"),
            TestContext.Current.CancellationToken);

        Assert.Empty(store.State.History);
    }

    private sealed class InMemoryWorkspaceStore : IQueryWorkspaceStore
    {
        public QueryWorkspaceState State { get; private set; } = new();

        public Task<QueryWorkspaceState> LoadAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(State);

        public Task SaveAsync(QueryWorkspaceState state, CancellationToken cancellationToken = default)
        {
            State = state;
            return Task.CompletedTask;
        }

        public Task<string> ExportAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult("{}");

        public Task ImportAsync(string json, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;
    }
}
