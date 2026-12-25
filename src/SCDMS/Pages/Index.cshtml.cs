using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Options;
using Scdms.Models;
using Scdms.Services;

namespace Scdms.Pages;

/// <summary>
/// Hosts the web viewer landing page and startup state.
/// </summary>
public sealed class IndexModel(
    IRecentConnectionsStore recentConnectionsStore,
    IQueryWorkspaceStore queryWorkspaceStore,
    ViewerSessionServices sessionServices,
    IMetadataService metadataService,
    IViewerQueryService viewerQueryService,
    ISampleDatabaseCatalog sampleDatabaseCatalog,
    IStudioCapabilityService capabilityService,
    DatabaseCredentialBootstrap credentials,
    IConnectionCredentialStore credentialStore,
    IOptions<ScdmsOptions> options) : PageModel
{
    private readonly IRecentConnectionsStore _recentConnectionsStore = recentConnectionsStore;
    private readonly IQueryWorkspaceStore _queryWorkspaceStore = queryWorkspaceStore;
    private readonly IViewerConnectionService _viewerConnectionService = sessionServices.ConnectionService;
    private readonly IViewerTransactionService _transactionService = sessionServices.TransactionService;
    private readonly IMetadataService _metadataService = metadataService;
    private readonly IViewerQueryService _viewerQueryService = viewerQueryService;
    private readonly ISampleDatabaseCatalog _sampleDatabaseCatalog = sampleDatabaseCatalog;
    private readonly IStudioCapabilityService _capabilityService = capabilityService;
    private readonly DatabaseCredentialBootstrap _credentials = credentials;
    private readonly IConnectionCredentialStore _credentialStore = credentialStore;
    private readonly ScdmsOptions _options = options.Value;

    private const string Localhost = "localhost";

    /// <summary>
    /// Session key marking that the user explicitly disconnected. While present, the
    /// viewer does not auto-connect to the default database on the next page load.
    /// </summary>
    private const string UserDisconnectedSessionKey = "Scdms.UserDisconnected";

    [BindProperty]
    public ConnectionRequest Connection { get; set; } = CreateDefaultConnection();

    [BindProperty]
    public QueryExecutionRequest Query { get; set; } = CreateDefaultQuery();

    [BindProperty]
    public string SaveQueryName { get; set; } = string.Empty;

    [BindProperty]
    public string ImportWorkspaceJson { get; set; } = string.Empty;

    [BindProperty]
    public string NewTableName { get; set; } = string.Empty;

    [BindProperty]
    public string NewTableColumnsDefinition { get; set; } = "Id INTEGER PRIMARY KEY AUTOINCREMENT, Name TEXT NULL";

    [BindProperty]
    public string ImportCsvContent { get; set; } = string.Empty;

    [BindProperty]
    public string ImportCsvTableName { get; set; } = string.Empty;

    [BindProperty]
    public string NewDatabaseName { get; set; } = string.Empty;

    [BindProperty]
    public string NewDatabasePath { get; set; } = string.Empty;

    [BindProperty]
    public string NewDatabasePassword { get; set; } = string.Empty;

    [BindProperty]
    public DatabaseStorageMode NewDatabaseStorageMode { get; set; } = DatabaseStorageMode.Directory;

    /// <summary>
    /// Gets or sets a value indicating whether the password of the connection form is stored in the
    /// OS-protected credential vault (ADR-0006).
    /// </summary>
    [BindProperty]
    public bool RememberPassword { get; set; } = true;

    [BindProperty(SupportsGet = true)]
    public string? SelectedTable { get; set; }

    [TempData]
    public string? StatusMessage { get; set; }

    [TempData]
    public string? ErrorMessage { get; set; }

    public IReadOnlyList<SqlSafetyViolation> SafeModeViolations { get; private set; } = [];

    public IReadOnlyList<ConnectionProfile> RecentConnections { get; private set; } = [];

    public IReadOnlyList<SavedQueryItem> SavedQueries { get; private set; } = [];

    public IReadOnlyList<QueryHistoryItem> QueryHistory { get; private set; } = [];

    public IReadOnlyList<SampleDatabaseInfo> AvailableSamples { get; private set; } = [];

    /// <summary>
    /// Gets the generated passwords the user has not confirmed yet (ADR-0006). Rendered once, then
    /// marked revealed through <c>OnPostDismissRevealAsync</c>.
    /// </summary>
    public IReadOnlyList<PendingCredentialReveal> PendingReveals { get; private set; } = [];

    /// <summary>
    /// Gets the credential-free metadata of every password the vault stores (ADR-0006), so the studio
    /// can list and forget them.
    /// </summary>
    public IReadOnlyList<StoredCredential> StoredCredentials { get; private set; } = [];

    /// <summary>
    /// Gets a value indicating whether a stored credential still uses the legacy well-known default
    /// password, in which case the studio keeps warning to rotate it.
    /// </summary>
    public bool IsWellKnownDefaultPasswordInUse { get; private set; }

    public string DefaultDatabasePath { get; private set; } = string.Empty;

    public IReadOnlyList<string> Tables { get; private set; } = [];

    public ViewerSessionState? ActiveSession { get; private set; }

    public ViewerTransactionState? ActiveTransaction { get; private set; }

    public TableMetadata? SelectedTableMetadata { get; private set; }

    public QueryExecutionResult? QueryResult { get; private set; }

    public string EndpointDisplay
    {
        get
        {
            // 0.0.0.0 / :: / * are not usable in a browser address bar — show localhost instead.
            var displayAddress = _options.BindAddress.Trim() switch
            {
                "0.0.0.0" or "::" or "*" => Localhost,
                _ => _options.BindAddress
            };

            var scheme = _options.EnableHttps ? "https" : "http";
            var port = _options.EnableHttps ? _options.HttpsPort : _options.HttpPort;
            return $"{scheme}://{displayAddress}:{port}";
        }
    }

    /// <summary>
    /// Gets a value indicating whether the built-in databases still use the well-known default
    /// password ("scdb"). Only then does the UI display the password hint, so a customized
    /// password is never rendered into the page.
    /// </summary>
    public int QueryTimeoutSeconds => _options.QueryTimeoutSeconds;

    public int ResultRowLimit => _options.ResultRowLimit;

    /// <summary>
    /// Gets a value indicating whether a database session is active. The session is hydrated
    /// lazily from the ASP.NET session store, so POST handlers can check this before
    /// <see cref="LoadPageStateAsync"/> has run.
    /// </summary>
    public bool IsConnected => (ActiveSession ??= _viewerConnectionService.GetCurrentSession()) is not null;

    public bool HasQueryResult => QueryResult is not null;

    public bool IsTransactionActive => ActiveTransaction is not null;

    public bool IsTransactionFeatureAvailable => _capabilityService.GetCurrent().Features
        .FirstOrDefault(feature => feature.Id == "sql.transactions")?.IsOffered == true;

    public string? ActiveTargetKey => BuildTargetKey(
        ActiveSession?.ConnectionMode,
        ActiveSession?.LocalDatabasePath,
        ActiveSession?.ServerHost,
        ActiveSession?.ServerPort,
        ActiveSession?.ServerDatabase);

    public string ActiveTargetDisplay => ActiveSession?.DisplayTarget ?? "Global";

    /// <summary>
    /// Loads local viewer startup data.
    /// </summary>
    /// <returns>A task that completes when page data is prepared.</returns>
    public async Task<IActionResult?> OnGetAsync([FromQuery] string? returnUrl = null)
    {
        await LoadPageStateAsync(HttpContext.RequestAborted).ConfigureAwait(false);

        // SSMS-like behavior: automatically connect to the configured default — the local
        // "scdb" database on desktop, or the configured SharpCoreDB gRPC server in
        // container/server deployments — unless the user explicitly disconnected earlier in
        // this browser session.
        if (!IsConnected && !WasUserDisconnected)
        {
            if (_options.HasDefaultServer)
            {
                if (_options.DefaultServerAutoConnect)
                {
                    await ConnectToDefaultServerAsync(HttpContext.RequestAborted).ConfigureAwait(false);
                }
            }
            else
            {
                await ConnectToDefaultDatabaseAsync(HttpContext.RequestAborted).ConfigureAwait(false);
            }
        }

        if (IsConnected && !string.IsNullOrWhiteSpace(returnUrl) && Url.IsLocalUrl(returnUrl))
        {
            return LocalRedirect(returnUrl);
        }

        return null;
    }

    /// <summary>
    /// Connects the current browser session to a local SharpCoreDB database or network server.
    /// </summary>
    /// <returns>The viewer page result.</returns>
    public async Task<IActionResult> OnPostConnectAsync()
    {
        ValidateConnectionForm();

        if (!ModelState.IsValid)
        {
            await LoadPageStateAsync(HttpContext.RequestAborted, preserveFormValues: true).ConfigureAwait(false);
            return Page();
        }

        try
        {
            await _transactionService.ClearAsync(HttpContext.RequestAborted).ConfigureAwait(false);
            var session = await _viewerConnectionService.ConnectAsync(Connection, HttpContext.RequestAborted).ConfigureAwait(false);
            await SaveRecentConnectionAsync(session, HttpContext.RequestAborted).ConfigureAwait(false);
            await RememberPasswordAsync(session, Connection.Password).ConfigureAwait(false);
            ClearUserDisconnectedFlag();
            StatusMessage = $"Connected to {session.DisplayTarget}.";
            Query = CreateDefaultQuery();
            return RedirectToPage();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            ErrorMessage = ex.Message;
            await LoadPageStateAsync(HttpContext.RequestAborted, preserveFormValues: true).ConfigureAwait(false);
            return Page();
        }
    }

    /// <summary>
    /// Stores or forgets the password of the connection that was just opened (ADR-0006).
    /// </summary>
    /// <param name="session">Session that was opened.</param>
    /// <param name="password">Password that was used.</param>
    /// <returns>A task that completes when the vault is updated.</returns>
    private async Task RememberPasswordAsync(ViewerSessionState session, string password)
    {
        string? targetKey = ConnectionTargetKey.Build(session);
        if (targetKey is null)
        {
            return;
        }

        if (RememberPassword && !string.IsNullOrEmpty(password))
        {
            await _credentials
                .RecordAsync(targetKey, session.Name, password, CredentialSource.User, HttpContext.RequestAborted)
                .ConfigureAwait(false);
            return;
        }

        await _credentialStore.ForgetAsync(targetKey, HttpContext.RequestAborted).ConfigureAwait(false);
    }

    /// <summary>
    /// Marks a generated password as seen by the user, so the one-time reveal banner disappears.
    /// </summary>
    /// <param name="targetKey">Credential-free connection identity.</param>
    /// <returns>The viewer page result.</returns>
    public async Task<IActionResult> OnPostDismissRevealAsync(string targetKey)
    {
        if (!string.IsNullOrWhiteSpace(targetKey))
        {
            await _credentialStore.MarkRevealedAsync(targetKey, HttpContext.RequestAborted).ConfigureAwait(false);
        }

        return RedirectToPage();
    }

    /// <summary>
    /// Removes a stored password. The database and the password it is encrypted with are untouched.
    /// </summary>
    /// <param name="targetKey">Credential-free connection identity.</param>
    /// <returns>The viewer page result.</returns>
    public async Task<IActionResult> OnPostForgetPasswordAsync(string targetKey)
    {
        if (!string.IsNullOrWhiteSpace(targetKey))
        {
            await _credentialStore.ForgetAsync(targetKey, HttpContext.RequestAborted).ConfigureAwait(false);
            StatusMessage = "The stored password was removed. The database itself is untouched.";
        }

        return RedirectToPage();
    }

    /// <summary>
    /// Creates (if needed) and connects to a built-in sample database (Contoso, AdventureWorks).
    /// </summary>
    /// <param name="sampleName">Sample database name.</param>
    /// <returns>The viewer page result.</returns>
    public async Task<IActionResult> OnPostEnsureSampleAsync(string sampleName)
    {
        ClearConnectionModelState();

        try
        {
            var sample = _sampleDatabaseCatalog.ListSamples()
                .FirstOrDefault(item => string.Equals(item.Name, sampleName, StringComparison.OrdinalIgnoreCase));
            if (sample is null)
            {
                ErrorMessage = $"Unknown sample database '{sampleName}'.";
                await LoadPageStateAsync(HttpContext.RequestAborted, preserveFormValues: true).ConfigureAwait(false);
                return Page();
            }

            DatabaseCredential credential = await _credentials
                .EnsureSampleAsync(sample.Name, HttpContext.RequestAborted)
                .ConfigureAwait(false);
            if (!credential.IsKnown)
            {
                ErrorMessage = $"The credential vault has no password for '{sample.DisplayName}'. Connect to it manually and store the master password.";
                await LoadPageStateAsync(HttpContext.RequestAborted, preserveFormValues: true).ConfigureAwait(false);
                return Page();
            }

            await _sampleDatabaseCatalog.EnsureSampleAsync(sample.Name, credential.Password!, HttpContext.RequestAborted).ConfigureAwait(false);

            var path = _sampleDatabaseCatalog.GetSampleDatabasePath(sample.Name);
            Connection = new ConnectionRequest
            {
                Name = sample.DisplayName,
                ConnectionMode = ViewerConnectionMode.Local,
                LocalDatabasePath = path,
                LocalStorageMode = sample.StorageMode,
                LocalReadOnly = false,
                Password = credential.Password ?? string.Empty
            };

            await _transactionService.ClearAsync(HttpContext.RequestAborted).ConfigureAwait(false);
            var session = await _viewerConnectionService.ConnectAsync(Connection, HttpContext.RequestAborted).ConfigureAwait(false);
            await SaveRecentConnectionAsync(session, HttpContext.RequestAborted).ConfigureAwait(false);
            ClearUserDisconnectedFlag();
            StatusMessage = $"Sample database '{sample.DisplayName}' created and connected.";
            Query = CreateDefaultQuery();
            return RedirectToPage();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            ErrorMessage = ex.Message;
            await LoadPageStateAsync(HttpContext.RequestAborted, preserveFormValues: true).ConfigureAwait(false);
            return Page();
        }
    }

    /// <summary>
    /// Toggles Safe Mode for the active connection.
    /// </summary>
    /// <returns>The viewer page result.</returns>
    public async Task<IActionResult> OnPostToggleSafeModeAsync()
    {
        ViewerSessionState? session = _viewerConnectionService.GetCurrentSession();
        if (session is null || _viewerConnectionService.ActiveConnectionId is not Guid id)
        {
            ErrorMessage = "No active database connection is available.";
            return RedirectToPage();
        }

        await _viewerConnectionService
            .SetSafeModeAsync(id, !session.SafeModeEnabled, HttpContext.RequestAborted)
            .ConfigureAwait(false);
        StatusMessage = session.SafeModeEnabled
            ? "Safe Mode disabled for the active connection."
            : "Safe Mode enabled for the active connection.";
        return RedirectToPage();
    }

    /// <summary>
    /// Disconnects the current browser session from the active database.
    /// </summary>
    /// <returns>The viewer page result.</returns>
    public async Task<IActionResult> OnPostDisconnectAsync()
    {
        await _transactionService.ClearAsync(HttpContext.RequestAborted).ConfigureAwait(false);
        await _viewerConnectionService.DisconnectAsync(HttpContext.RequestAborted).ConfigureAwait(false);
        SetUserDisconnectedFlag();
        ViewerSessionState? next = _viewerConnectionService.GetCurrentSession();
        StatusMessage = next is null
            ? "Disconnected from the active database."
            : $"Disconnected. Active connection is now {next.Name}.";
        return RedirectToPage();
    }

    /// <summary>
    /// Creates a new empty local database and connects the current browser session to it.
    /// </summary>
    /// <returns>The viewer page result.</returns>
    public async Task<IActionResult> OnPostCreateDatabaseAsync()
    {
        ClearConnectionModelState();

        if (string.IsNullOrWhiteSpace(NewDatabasePath))
        {
            ErrorMessage = "Enter a path for the new database.";
            await LoadPageStateAsync(HttpContext.RequestAborted, preserveFormValues: true).ConfigureAwait(false);
            return Page();
        }

        if (string.IsNullOrWhiteSpace(NewDatabasePassword))
        {
            ErrorMessage = "Enter a password for the new database.";
            await LoadPageStateAsync(HttpContext.RequestAborted, preserveFormValues: true).ConfigureAwait(false);
            return Page();
        }

        try
        {
            var trimmedPath = NewDatabasePath.Trim();
            var fullPath = Path.IsPathRooted(trimmedPath)
                ? Path.GetFullPath(trimmedPath)
                : Path.GetFullPath(Path.Combine(_sampleDatabaseCatalog.GetDataRootDirectory(), trimmedPath));

            Directory.CreateDirectory(fullPath);

            var displayName = string.IsNullOrWhiteSpace(NewDatabaseName)
                ? Path.GetFileName(fullPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)) ?? "database"
                : NewDatabaseName.Trim();

            Connection = new ConnectionRequest
            {
                Name = displayName,
                ConnectionMode = ViewerConnectionMode.Local,
                LocalDatabasePath = fullPath,
                LocalStorageMode = NewDatabaseStorageMode,
                LocalReadOnly = false,
                Password = NewDatabasePassword
            };

            await _transactionService.ClearAsync(HttpContext.RequestAborted).ConfigureAwait(false);
            var session = await _viewerConnectionService.ConnectAsync(Connection, HttpContext.RequestAborted).ConfigureAwait(false);
            await SaveRecentConnectionAsync(session, HttpContext.RequestAborted).ConfigureAwait(false);
            // A database the user just created with this password: keep it in the vault so the studio can
            // reconnect without asking again (ADR-0006).
            await _credentials
                .RecordAsync($"local:{fullPath}", session.Name, NewDatabasePassword, CredentialSource.User, HttpContext.RequestAborted)
                .ConfigureAwait(false);
            ClearUserDisconnectedFlag();
            Query = CreateDefaultQuery();
            StatusMessage = $"Database '{session.Name}' created and connected.";
            return RedirectToPage();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            ErrorMessage = ex.Message;
            await LoadPageStateAsync(HttpContext.RequestAborted, preserveFormValues: true).ConfigureAwait(false);
            return Page();
        }
    }

    /// <summary>
    /// Starts a transaction for the active session.
    /// </summary>
    /// <returns>The viewer page result.</returns>
    public async Task<IActionResult> OnPostBeginTransactionAsync()
    {
        ClearConnectionModelState();

        if (!IsConnected)
        {
            ErrorMessage = "Connect to a database before starting a transaction.";
            await LoadPageStateAsync(HttpContext.RequestAborted, preserveFormValues: true, keepQueryResult: true).ConfigureAwait(false);
            return Page();
        }

        try
        {
            var state = await _transactionService.BeginAsync(User?.Identity?.Name, HttpContext.RequestAborted).ConfigureAwait(false);
            StatusMessage = $"Transaction started ({state.ConnectionMode}).";
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            ErrorMessage = ex.Message;
        }

        await LoadPageStateAsync(HttpContext.RequestAborted, preserveFormValues: true, keepQueryResult: true).ConfigureAwait(false);
        return Page();
    }

    /// <summary>
    /// Commits the active transaction.
    /// </summary>
    /// <returns>The viewer page result.</returns>
    public async Task<IActionResult> OnPostCommitTransactionAsync()
    {
        ClearConnectionModelState();

        try
        {
            await _transactionService.CommitAsync(HttpContext.RequestAborted).ConfigureAwait(false);
            StatusMessage = "Transaction committed.";
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            ErrorMessage = ex.Message;
        }

        await LoadPageStateAsync(HttpContext.RequestAborted, preserveFormValues: true, keepQueryResult: true).ConfigureAwait(false);
        return Page();
    }

    /// <summary>
    /// Rolls back the active transaction.
    /// </summary>
    /// <returns>The viewer page result.</returns>
    public async Task<IActionResult> OnPostRollbackTransactionAsync()
    {
        ClearConnectionModelState();

        try
        {
            await _transactionService.RollbackAsync(HttpContext.RequestAborted).ConfigureAwait(false);
            StatusMessage = "Transaction rolled back.";
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            ErrorMessage = ex.Message;
        }

        await LoadPageStateAsync(HttpContext.RequestAborted, preserveFormValues: true, keepQueryResult: true).ConfigureAwait(false);
        return Page();
    }

    /// <summary>
    /// Saves the current SQL editor content as a reusable query template.
    /// </summary>
    /// <returns>The viewer page result.</returns>
    public async Task<IActionResult> OnPostSaveQueryAsync()
    {
        ClearConnectionModelState();

        if (string.IsNullOrWhiteSpace(Query.Sql))
        {
            ErrorMessage = "Enter SQL before saving a query.";
            await LoadPageStateAsync(HttpContext.RequestAborted, preserveFormValues: true, keepQueryResult: true).ConfigureAwait(false);
            return Page();
        }

        var queryName = string.IsNullOrWhiteSpace(SaveQueryName)
            ? BuildDefaultQueryName(Query.Sql)
            : SaveQueryName.Trim();

        var workspace = await _queryWorkspaceStore.LoadAsync(HttpContext.RequestAborted).ConfigureAwait(false);
        var targetKey = ActiveTargetKey;
        var targetDisplay = IsConnected ? ActiveTargetDisplay : "Global";
        var mode = ActiveSession?.ConnectionMode ?? Connection.ConnectionMode;

        var remaining = workspace.SavedQueries
            .Where(saved => !IsSameSavedQuerySlot(saved, queryName, mode, targetKey))
            .ToList();

        remaining.Add(new SavedQueryItem
        {
            Id = Guid.NewGuid(),
            Name = queryName,
            Sql = Query.Sql,
            ParametersJson = Query.ParametersJson,
            ConnectionMode = mode,
            TargetKey = targetKey,
            TargetDisplay = targetDisplay,
            CreatedAtUtc = DateTimeOffset.UtcNow,
            LastUsedUtc = DateTimeOffset.UtcNow
        });

        await _queryWorkspaceStore.SaveAsync(new QueryWorkspaceState
        {
            SavedQueries = remaining,
            History = workspace.History
        }, HttpContext.RequestAborted).ConfigureAwait(false);

        SaveQueryName = string.Empty;
        StatusMessage = $"Saved query '{queryName}'.";
        await LoadPageStateAsync(HttpContext.RequestAborted, preserveFormValues: true, keepQueryResult: true).ConfigureAwait(false);
        return Page();
    }

    /// <summary>
    /// Loads a saved query into the SQL editor.
    /// </summary>
    /// <param name="queryId">Saved query identifier.</param>
    /// <returns>The viewer page result.</returns>
    public async Task<IActionResult> OnPostLoadSavedQueryAsync(Guid queryId)
    {
        ClearConnectionModelState();

        var workspace = await _queryWorkspaceStore.LoadAsync(HttpContext.RequestAborted).ConfigureAwait(false);
        var savedQuery = workspace.SavedQueries.FirstOrDefault(item => item.Id == queryId);
        if (savedQuery is null)
        {
            ErrorMessage = "The selected saved query was not found.";
            await LoadPageStateAsync(HttpContext.RequestAborted, preserveFormValues: true, keepQueryResult: true).ConfigureAwait(false);
            return Page();
        }

        Query = new QueryExecutionRequest
        {
            Sql = savedQuery.Sql,
            ParametersJson = savedQuery.ParametersJson
        };

        var updatedSaved = workspace.SavedQueries
            .Select(item => item.Id == queryId ? item with { LastUsedUtc = DateTimeOffset.UtcNow } : item)
            .ToArray();

        await _queryWorkspaceStore.SaveAsync(new QueryWorkspaceState
        {
            SavedQueries = updatedSaved,
            History = workspace.History
        }, HttpContext.RequestAborted).ConfigureAwait(false);

        StatusMessage = $"Loaded saved query '{savedQuery.Name}'.";
        await LoadPageStateAsync(HttpContext.RequestAborted, preserveFormValues: true, keepQueryResult: true).ConfigureAwait(false);
        return Page();
    }

    /// <summary>
    /// Removes a saved query from the query library.
    /// </summary>
    /// <param name="queryId">Saved query identifier.</param>
    /// <returns>The viewer page result.</returns>
    public async Task<IActionResult> OnPostDeleteSavedQueryAsync(Guid queryId)
    {
        ClearConnectionModelState();

        var workspace = await _queryWorkspaceStore.LoadAsync(HttpContext.RequestAborted).ConfigureAwait(false);
        var removed = workspace.SavedQueries.FirstOrDefault(item => item.Id == queryId);

        await _queryWorkspaceStore.SaveAsync(new QueryWorkspaceState
        {
            SavedQueries = workspace.SavedQueries.Where(item => item.Id != queryId).ToArray(),
            History = workspace.History
        }, HttpContext.RequestAborted).ConfigureAwait(false);

        StatusMessage = removed is null ? "Saved query removed." : $"Deleted saved query '{removed.Name}'.";
        await LoadPageStateAsync(HttpContext.RequestAborted, preserveFormValues: true, keepQueryResult: true).ConfigureAwait(false);
        return Page();
    }

    /// <summary>
    /// Clears all query execution history entries.
    /// </summary>
    /// <returns>The viewer page result.</returns>
    public async Task<IActionResult> OnPostClearHistoryAsync()
    {
        ClearConnectionModelState();

        var workspace = await _queryWorkspaceStore.LoadAsync(HttpContext.RequestAborted).ConfigureAwait(false);
        await _queryWorkspaceStore.SaveAsync(new QueryWorkspaceState
        {
            SavedQueries = workspace.SavedQueries,
            History = []
        }, HttpContext.RequestAborted).ConfigureAwait(false);

        StatusMessage = "Query history cleared.";
        await LoadPageStateAsync(HttpContext.RequestAborted, preserveFormValues: true, keepQueryResult: true).ConfigureAwait(false);
        return Page();
    }

    /// <summary>
    /// Exports the query workspace as JSON into the import/export textbox.
    /// </summary>
    /// <returns>The viewer page result.</returns>
    public async Task<IActionResult> OnPostExportWorkspaceAsync()
    {
        ClearConnectionModelState();

        ImportWorkspaceJson = await _queryWorkspaceStore.ExportAsync(HttpContext.RequestAborted).ConfigureAwait(false);
        StatusMessage = "Workspace exported to JSON payload.";

        await LoadPageStateAsync(HttpContext.RequestAborted, preserveFormValues: true, keepQueryResult: true).ConfigureAwait(false);
        return Page();
    }

    /// <summary>
    /// Imports the query workspace from JSON.
    /// </summary>
    /// <returns>The viewer page result.</returns>
    public async Task<IActionResult> OnPostImportWorkspaceAsync()
    {
        ClearConnectionModelState();

        if (string.IsNullOrWhiteSpace(ImportWorkspaceJson))
        {
            ErrorMessage = "Paste workspace JSON before importing.";
            await LoadPageStateAsync(HttpContext.RequestAborted, preserveFormValues: true, keepQueryResult: true).ConfigureAwait(false);
            return Page();
        }

        try
        {
            await _queryWorkspaceStore.ImportAsync(ImportWorkspaceJson, HttpContext.RequestAborted).ConfigureAwait(false);
            StatusMessage = "Workspace imported successfully.";
            await LoadPageStateAsync(HttpContext.RequestAborted, preserveFormValues: true, keepQueryResult: true).ConfigureAwait(false);
            return Page();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            ErrorMessage = ex.Message;
            await LoadPageStateAsync(HttpContext.RequestAborted, preserveFormValues: true, keepQueryResult: true).ConfigureAwait(false);
            return Page();
        }
    }

    /// <summary>
    /// Loads a saved recent connection profile into the connection form.
    /// </summary>
    /// <param name="name">Profile name key.</param>
    /// <param name="target">Profile target key.</param>
    /// <returns>The viewer page result.</returns>
    public async Task<IActionResult> OnPostLoadProfileAsync(string name, string target)
    {
        ClearConnectionModelState();

        RecentConnections = await _recentConnectionsStore.LoadAsync(HttpContext.RequestAborted).ConfigureAwait(false);
        var profile = RecentConnections.FirstOrDefault(profile =>
            string.Equals(profile.Name, name, StringComparison.Ordinal)
            && string.Equals(profile.DisplayTarget, target, StringComparison.Ordinal));

        if (profile is null)
        {
            ErrorMessage = "The selected recent connection was not found.";
            await LoadPageStateAsync(HttpContext.RequestAborted).ConfigureAwait(false);
            return Page();
        }

        Connection = new ConnectionRequest
        {
            Name = profile.Name,
            ConnectionMode = profile.ConnectionMode,
            LocalDatabasePath = profile.LocalDatabasePath ?? string.Empty,
            LocalStorageMode = profile.LocalStorageMode,
            LocalSqlDialect = profile.LocalSqlDialect,
            LocalSqliteRowIdMode = profile.LocalSqliteRowIdMode,
            LocalConcurrencyMode = profile.LocalConcurrencyMode,
            LocalReadOnly = profile.LocalReadOnly,
            SafeModeEnabled = profile.SafeModeEnabled,
            ServerHost = profile.ServerHost ?? Localhost,
            ServerPort = profile.ServerPort,
            ServerUseSsl = profile.ServerUseSsl,
            ServerPreferHttp3 = profile.ServerPreferHttp3,
            ServerDatabase = profile.ServerDatabase ?? "master",
            ServerUsername = profile.ServerUsername ?? "anonymous"
        };

        await LoadPageStateAsync(HttpContext.RequestAborted, preserveFormValues: true, keepQueryResult: true).ConfigureAwait(false);
        StatusMessage = $"Loaded recent profile '{profile.Name}'. Enter the password to connect.";
        return Page();
    }

    /// <summary>
    /// Executes SQL from the editor against the active database session.
    /// </summary>
    /// <returns>The viewer page result.</returns>
    public async Task<IActionResult> OnPostExecuteQueryAsync()
    {
        ClearConnectionModelState();

        if (!IsConnected)
        {
            ErrorMessage = "Connect to a database before executing SQL.";
            await LoadPageStateAsync(HttpContext.RequestAborted, preserveFormValues: true).ConfigureAwait(false);
            return Page();
        }

        if (string.IsNullOrWhiteSpace(Query.Sql))
        {
            ErrorMessage = "Enter at least one SQL statement.";
            await LoadPageStateAsync(HttpContext.RequestAborted, preserveFormValues: true).ConfigureAwait(false);
            return Page();
        }

        try
        {
            QueryResult = await _viewerQueryService.ExecuteAsync(Query, HttpContext.RequestAborted).ConfigureAwait(false);
            StatusMessage = QueryResult.Summary;
            await AppendHistoryAsync(success: true, statusMessage: QueryResult.Summary, HttpContext.RequestAborted).ConfigureAwait(false);
            await LoadPageStateAsync(HttpContext.RequestAborted, preserveFormValues: true, keepQueryResult: true).ConfigureAwait(false);

            if (QueryResult.SchemaChanged)
            {
                StatusMessage = $"{QueryResult.Summary} Schema metadata reloaded.";
            }
        }
        catch (SafeModeViolationException ex)
        {
            SafeModeViolations = ex.Violations;
            ErrorMessage = $"{ex.Message} Review the findings and confirm to continue.";
            await LoadPageStateAsync(HttpContext.RequestAborted, preserveFormValues: true).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            ErrorMessage = ex.Message;
            await AppendHistoryAsync(success: false, statusMessage: ex.Message, HttpContext.RequestAborted).ConfigureAwait(false);
            await LoadPageStateAsync(HttpContext.RequestAborted, preserveFormValues: true).ConfigureAwait(false);
        }

        return Page();
    }

    /// <summary>
    /// Loads a preview query for the selected table into the SQL editor.
    /// </summary>
    /// <returns>The viewer page result.</returns>
    public async Task<IActionResult> OnPostPreviewTableAsync()
    {
        ClearConnectionModelState();

        if (string.IsNullOrWhiteSpace(SelectedTable))
        {
            ErrorMessage = "Select a table before loading a preview query.";
            await LoadPageStateAsync(HttpContext.RequestAborted, preserveFormValues: true, keepQueryResult: true).ConfigureAwait(false);
            return Page();
        }

        Query.Sql = $"SELECT * FROM \"{SelectedTable.Replace("\"", "\"\"", StringComparison.Ordinal)}\" LIMIT {_options.ResultRowLimit};";
        await LoadPageStateAsync(HttpContext.RequestAborted, preserveFormValues: true, keepQueryResult: true).ConfigureAwait(false);
        StatusMessage = $"Loaded preview query for table '{SelectedTable}'.";
        return Page();
    }

    /// <summary>
    /// Scripts the approximate DDL for the selected table into the SQL editor.
    /// </summary>
    /// <returns>The viewer page result.</returns>
    public async Task<IActionResult> OnPostScriptTableAsync()
    {
        ClearConnectionModelState();

        if (!IsConnected)
        {
            ErrorMessage = "Connect to a database before scripting a table.";
            await LoadPageStateAsync(HttpContext.RequestAborted, preserveFormValues: true).ConfigureAwait(false);
            return Page();
        }

        if (string.IsNullOrWhiteSpace(SelectedTable))
        {
            ErrorMessage = "Select a table before scripting DDL.";
            await LoadPageStateAsync(HttpContext.RequestAborted, preserveFormValues: true, keepQueryResult: true).ConfigureAwait(false);
            return Page();
        }

        try
        {
            var metadata = await _metadataService.GetTableMetadataAsync(SelectedTable, HttpContext.RequestAborted).ConfigureAwait(false);
            if (metadata is null || string.IsNullOrWhiteSpace(metadata.Ddl))
            {
                ErrorMessage = $"No DDL could be reconstructed for table '{SelectedTable}'.";
            }
            else
            {
                Query.Sql = metadata.Ddl;
                StatusMessage = $"Scripted approximate DDL for table '{SelectedTable}' into the editor.";
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            ErrorMessage = ex.Message;
        }

        await LoadPageStateAsync(HttpContext.RequestAborted, preserveFormValues: true, keepQueryResult: true).ConfigureAwait(false);
        return Page();
    }

    /// <summary>
    /// Creates a new table using the SSMS-style visual table designer.
    /// </summary>
    /// <returns>The viewer page result.</returns>
    public async Task<IActionResult> OnPostCreateTableAsync()
    {
        ClearConnectionModelState();

        if (!IsConnected)
        {
            ErrorMessage = "Connect to a database before creating a table.";
            await LoadPageStateAsync(HttpContext.RequestAborted, preserveFormValues: true, keepQueryResult: true).ConfigureAwait(false);
            return Page();
        }

        if (string.IsNullOrWhiteSpace(NewTableName))
        {
            ErrorMessage = "Enter a table name.";
            await LoadPageStateAsync(HttpContext.RequestAborted, preserveFormValues: true, keepQueryResult: true).ConfigureAwait(false);
            return Page();
        }

        if (string.IsNullOrWhiteSpace(NewTableColumnsDefinition))
        {
            ErrorMessage = "Define at least one column.";
            await LoadPageStateAsync(HttpContext.RequestAborted, preserveFormValues: true, keepQueryResult: true).ConfigureAwait(false);
            return Page();
        }

        try
        {
            var escapedName = NewTableName.Trim().Replace("\"", "\"\"", StringComparison.Ordinal);
            var createSql = $"CREATE TABLE IF NOT EXISTS \"{escapedName}\" ({NewTableColumnsDefinition.Trim()});";
            Query = new QueryExecutionRequest { Sql = createSql, ParametersJson = string.Empty };
            await _viewerQueryService.ExecuteAsync(Query, HttpContext.RequestAborted).ConfigureAwait(false);
            SelectedTable = NewTableName.Trim();
            StatusMessage = $"Table '{NewTableName.Trim()}' created.";
            await LoadPageStateAsync(HttpContext.RequestAborted, preserveFormValues: true, keepQueryResult: true).ConfigureAwait(false);
            return Page();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            ErrorMessage = ex.Message;
            await LoadPageStateAsync(HttpContext.RequestAborted, preserveFormValues: true, keepQueryResult: true).ConfigureAwait(false);
            return Page();
        }
    }

    /// <summary>
    /// Imports CSV content into a new table with inferred column types.
    /// </summary>
    /// <returns>The viewer page result.</returns>
    public async Task<IActionResult> OnPostImportCsvAsync()
    {
        ClearConnectionModelState();

        if (!IsConnected)
        {
            ErrorMessage = "Connect to a database before importing CSV.";
            await LoadPageStateAsync(HttpContext.RequestAborted, preserveFormValues: true, keepQueryResult: true).ConfigureAwait(false);
            return Page();
        }

        if (string.IsNullOrWhiteSpace(ImportCsvTableName))
        {
            ErrorMessage = "Enter a target table name.";
            await LoadPageStateAsync(HttpContext.RequestAborted, preserveFormValues: true, keepQueryResult: true).ConfigureAwait(false);
            return Page();
        }

        if (string.IsNullOrWhiteSpace(ImportCsvContent))
        {
            ErrorMessage = "Paste CSV content before importing.";
            await LoadPageStateAsync(HttpContext.RequestAborted, preserveFormValues: true, keepQueryResult: true).ConfigureAwait(false);
            return Page();
        }

        try
        {
            var (createSql, insertSqls) = CsvImportBuilder.BuildSql(ImportCsvTableName.Trim(), ImportCsvContent);
            var builder = new System.Text.StringBuilder();
            builder.AppendLine(createSql);
            foreach (var insertSql in insertSqls)
            {
                builder.AppendLine(insertSql);
            }

            Query = new QueryExecutionRequest { Sql = builder.ToString(), ParametersJson = string.Empty };
            await _viewerQueryService.ExecuteAsync(Query, HttpContext.RequestAborted).ConfigureAwait(false);
            SelectedTable = ImportCsvTableName.Trim();
            ImportCsvContent = string.Empty;
            StatusMessage = $"Imported CSV into table '{ImportCsvTableName.Trim()}' ({insertSqls.Count} rows).";
            await LoadPageStateAsync(HttpContext.RequestAborted, preserveFormValues: true, keepQueryResult: true).ConfigureAwait(false);
            return Page();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            ErrorMessage = ex.Message;
            await LoadPageStateAsync(HttpContext.RequestAborted, preserveFormValues: true, keepQueryResult: true).ConfigureAwait(false);
            return Page();
        }
    }

    private async Task LoadPageStateAsync(CancellationToken cancellationToken, bool preserveFormValues = false, bool keepQueryResult = false)
    {
        if (!keepQueryResult)
        {
            QueryResult = null;
        }

        RecentConnections = await _recentConnectionsStore.LoadAsync(cancellationToken).ConfigureAwait(false);
        var workspace = await _queryWorkspaceStore.LoadAsync(cancellationToken).ConfigureAwait(false);

        AvailableSamples = _sampleDatabaseCatalog.ListSamples();
        DefaultDatabasePath = _sampleDatabaseCatalog.GetDefaultDatabasePath();

        IReadOnlyList<StoredCredential> storedCredentials = await _credentialStore.ListAsync(cancellationToken).ConfigureAwait(false);
        StoredCredentials = storedCredentials;
        PendingReveals = await _credentialStore.GetPendingRevealsAsync(cancellationToken).ConfigureAwait(false);
        IsWellKnownDefaultPasswordInUse = storedCredentials.Any(credential =>
            credential.Source == CredentialSource.MigratedLegacyDefault);

        ActiveSession = _viewerConnectionService.GetCurrentSession();
        ActiveTransaction = _transactionService.GetActiveTransaction();

        var targetKey = ActiveTargetKey;
        SavedQueries = workspace.SavedQueries
            .Where(item => IsVisibleForTarget(item.TargetKey, targetKey))
            .OrderBy(static item => item.Name, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        QueryHistory = workspace.History
            .Where(item => IsVisibleForTarget(item.TargetKey, targetKey))
            .OrderByDescending(static item => item.ExecutedAtUtc)
            .ToArray();

        if (ActiveSession is null)
        {
            if (!preserveFormValues)
            {
                Connection = CreateInitialConnection();
                Query = CreateDefaultQuery();
                ImportWorkspaceJson = string.Empty;
            }

            Tables = [];
            SelectedTableMetadata = null;
            SetLayoutViewData();
            return;
        }

        if (!preserveFormValues)
        {
            Connection = new ConnectionRequest
            {
                Name = ActiveSession.Name,
                ConnectionMode = ActiveSession.ConnectionMode,
                LocalDatabasePath = ActiveSession.LocalDatabasePath ?? string.Empty,
                LocalStorageMode = ActiveSession.LocalStorageMode,
                LocalSqlDialect = ActiveSession.LocalSqlDialect,
                LocalSqliteRowIdMode = ActiveSession.LocalSqliteRowIdMode,
                LocalConcurrencyMode = ActiveSession.LocalConcurrencyMode,
                LocalReadOnly = ActiveSession.LocalReadOnly,
                ServerHost = ActiveSession.ServerHost ?? Localhost,
                ServerPort = ActiveSession.ServerPort,
                ServerUseSsl = ActiveSession.ServerUseSsl,
                ServerPreferHttp3 = ActiveSession.ServerPreferHttp3,
                ServerDatabase = ActiveSession.ServerDatabase ?? "master",
                ServerUsername = ActiveSession.ServerUsername ?? "anonymous"
            };
            Query = CreateDefaultQuery();
        }

        try
        {
            Tables = await _metadataService.GetTableNamesAsync(cancellationToken).ConfigureAwait(false);
            if (Tables.Count == 0)
            {
                SelectedTable = null;
                SelectedTableMetadata = null;
                SetLayoutViewData();
                return;
            }

            if (string.IsNullOrWhiteSpace(SelectedTable) || !Tables.Contains(SelectedTable, StringComparer.OrdinalIgnoreCase))
            {
                SelectedTable = Tables[0];
            }

            SelectedTableMetadata = string.IsNullOrWhiteSpace(SelectedTable)
                ? null
                : await _metadataService.GetTableMetadataAsync(SelectedTable, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            ErrorMessage ??= ex.Message;
            Tables = [];
            SelectedTableMetadata = null;
        }

        SetLayoutViewData();
    }

    /// <summary>
    /// Populates ViewData keys consumed by _Layout.cshtml chrome (menu bar, toolbar, status bar).
    /// Must be called after all model properties are set.
    /// </summary>
    private void SetLayoutViewData()
    {
        ViewData["Title"] = "Query";
        ViewData["IsConnected"] = IsConnected;
        ViewData["ActiveTarget"] = IsConnected ? ActiveTargetDisplay : null;
        ViewData["IsTransactionActive"] = IsTransactionActive;
        ViewData["EndpointDisplay"] = EndpointDisplay;

        if (QueryResult?.Rows is not null)
        {
            ViewData["RowCount"] = QueryResult.Rows.Count;
        }

        if (QueryResult is not null)
        {
            ViewData["ElapsedMs"] = QueryResult.ExecutionTimeMs;
        }

        if (!string.IsNullOrWhiteSpace(StatusMessage))
        {
            ViewData["StatusMessage"] = StatusMessage;
        }
    }

    private async Task SaveRecentConnectionAsync(ViewerSessionState session, CancellationToken cancellationToken)
    {
        var profiles = (await _recentConnectionsStore.LoadAsync(cancellationToken).ConfigureAwait(false))
            .Where(profile =>
                !string.Equals(profile.Name, session.Name, StringComparison.Ordinal)
                || !string.Equals(profile.DisplayTarget, session.DisplayTarget, StringComparison.Ordinal))
            .ToList();

        profiles.Insert(0, new ConnectionProfile
        {
            Name = session.Name,
            ConnectionMode = session.ConnectionMode,
            LocalDatabasePath = session.LocalDatabasePath,
            LocalStorageMode = session.LocalStorageMode,
            LocalSqlDialect = session.LocalSqlDialect,
            LocalSqliteRowIdMode = session.LocalSqliteRowIdMode,
            LocalConcurrencyMode = session.LocalConcurrencyMode,
            LocalReadOnly = session.LocalReadOnly,
            SafeModeEnabled = session.SafeModeEnabled,
            ServerHost = session.ServerHost,
            ServerPort = session.ServerPort,
            ServerUseSsl = session.ServerUseSsl,
            ServerPreferHttp3 = session.ServerPreferHttp3,
            ServerDatabase = session.ServerDatabase,
            ServerUsername = session.ServerUsername,
            LastUsedUtc = DateTimeOffset.UtcNow
        });

        await _recentConnectionsStore.SaveAsync(profiles, cancellationToken).ConfigureAwait(false);
    }

    private async Task AppendHistoryAsync(bool success, string statusMessage, CancellationToken cancellationToken)
    {
        var workspace = await _queryWorkspaceStore.LoadAsync(cancellationToken).ConfigureAwait(false);
        var preview = Query.Sql.Length <= 180
            ? Query.Sql
            : Query.Sql[..180] + "...";

        var mode = ActiveSession?.ConnectionMode ?? Connection.ConnectionMode;
        var targetKey = ActiveTargetKey;
        var targetDisplay = IsConnected ? ActiveTargetDisplay : "Global";

        var history = workspace.History.ToList();
        history.Insert(0, new QueryHistoryItem
        {
            Id = Guid.NewGuid(),
            SqlPreview = preview,
            ParametersJson = Query.ParametersJson,
            ConnectionMode = mode,
            TargetKey = targetKey,
            TargetDisplay = targetDisplay,
            Succeeded = success,
            StatusMessage = statusMessage,
            ExecutedAtUtc = DateTimeOffset.UtcNow
        });

        await _queryWorkspaceStore.SaveAsync(new QueryWorkspaceState
        {
            SavedQueries = workspace.SavedQueries,
            History = history
        }, cancellationToken).ConfigureAwait(false);
    }

    private static string BuildDefaultQueryName(string sql)
    {
        var trimmed = sql.Trim();
        if (trimmed.Length <= 40)
        {
            return trimmed;
        }

        return trimmed[..40] + "...";
    }

    private static bool IsSameSavedQuerySlot(SavedQueryItem item, string queryName, ViewerConnectionMode mode, string? targetKey)
    {
        return string.Equals(item.Name, queryName, StringComparison.OrdinalIgnoreCase)
            && item.ConnectionMode == mode
            && string.Equals(item.TargetKey ?? string.Empty, targetKey ?? string.Empty, StringComparison.Ordinal);
    }

    private static bool IsVisibleForTarget(string? itemTargetKey, string? activeTargetKey)
    {
        if (string.IsNullOrWhiteSpace(itemTargetKey))
        {
            return true;
        }

        if (string.IsNullOrWhiteSpace(activeTargetKey))
        {
            return false;
        }

        return string.Equals(itemTargetKey, activeTargetKey, StringComparison.Ordinal);
    }

    private static string? BuildTargetKey(
        ViewerConnectionMode? mode,
        string? localDatabasePath,
        string? serverHost,
        int? serverPort,
        string? serverDatabase)
    {
        if (mode is null)
        {
            return null;
        }

        return mode switch
        {
            ViewerConnectionMode.Server => $"server:{serverHost}:{serverPort}/{serverDatabase}".ToLowerInvariant(),
            ViewerConnectionMode.Local => string.IsNullOrWhiteSpace(localDatabasePath)
                ? null
                : $"local:{localDatabasePath}",
            _ => null
        };
    }

    private void ValidateConnectionForm()
    {
        ClearConnectionModelState();

        if (Connection.ConnectionMode == ViewerConnectionMode.Server)
        {
            if (string.IsNullOrWhiteSpace(Connection.ServerHost))
            {
                ModelState.AddModelError($"{nameof(Connection)}.{nameof(Connection.ServerHost)}", "Server host is required.");
            }

            if (string.IsNullOrWhiteSpace(Connection.ServerDatabase))
            {
                ModelState.AddModelError($"{nameof(Connection)}.{nameof(Connection.ServerDatabase)}", "Server database is required.");
            }

            if (string.IsNullOrWhiteSpace(Connection.ServerUsername))
            {
                ModelState.AddModelError($"{nameof(Connection)}.{nameof(Connection.ServerUsername)}", "Server username is required.");
            }

            if (Connection.ServerPort is < 1 or > 65535)
            {
                ModelState.AddModelError($"{nameof(Connection)}.{nameof(Connection.ServerPort)}", "Server port must be between 1 and 65535.");
            }
        }
        else
        {
            if (string.IsNullOrWhiteSpace(Connection.LocalDatabasePath))
            {
                ModelState.AddModelError($"{nameof(Connection)}.{nameof(Connection.LocalDatabasePath)}", "Database path is required.");
            }

            if (string.IsNullOrWhiteSpace(Connection.Password))
            {
                ModelState.AddModelError($"{nameof(Connection)}.{nameof(Connection.Password)}", "Password is required.");
            }
        }
    }

    private void ClearConnectionModelState()
    {
        foreach (var key in ModelState.Keys.Where(static key => key.StartsWith(nameof(Connection), StringComparison.Ordinal)).ToArray())
        {
            ModelState.Remove(key);
        }
    }

    private static QueryExecutionRequest CreateDefaultQuery() => new()
    {
        Sql = "SELECT name FROM sqlite_master WHERE type='table' ORDER BY name;",
        ParametersJson = string.Empty
    };

    private static ConnectionRequest CreateDefaultConnection() => new()
    {
        ConnectionMode = ViewerConnectionMode.Local,
        LocalStorageMode = DatabaseStorageMode.Directory,
        ServerHost = Localhost,
        ServerPort = 5001,
        ServerUseSsl = true,
        ServerPreferHttp3 = false,
        ServerDatabase = "master",
        ServerUsername = "anonymous"
    };

    private bool WasUserDisconnected =>
        string.Equals(HttpContext.Session.GetString(UserDisconnectedSessionKey), "1", StringComparison.Ordinal);

    private void SetUserDisconnectedFlag() => HttpContext.Session.SetString(UserDisconnectedSessionKey, "1");

    private void ClearUserDisconnectedFlag() => HttpContext.Session.Remove(UserDisconnectedSessionKey);

    private async Task ConnectToDefaultDatabaseAsync(CancellationToken cancellationToken)
    {
        try
        {
            DatabaseCredential credential = await _credentials.EnsureDefaultAsync(cancellationToken).ConfigureAwait(false);
            if (!credential.IsKnown)
            {
                ErrorMessage = $"The credential vault has no password for the default database '{_options.DefaultDatabaseName}'. Enter the master password to connect.";
                await LoadPageStateAsync(cancellationToken, preserveFormValues: true).ConfigureAwait(false);
                return;
            }

            Connection = new ConnectionRequest
            {
                Name = _options.DefaultDatabaseName,
                ConnectionMode = ViewerConnectionMode.Local,
                LocalDatabasePath = _sampleDatabaseCatalog.GetDefaultDatabasePath(),
                LocalStorageMode = DatabaseStorageMode.Directory,
                LocalReadOnly = false,
                Password = credential.Password ?? string.Empty
            };

            await _transactionService.ClearAsync(cancellationToken).ConfigureAwait(false);
            var session = await _viewerConnectionService.ConnectAsync(Connection, cancellationToken).ConfigureAwait(false);
            await SaveRecentConnectionAsync(session, cancellationToken).ConfigureAwait(false);
            ClearUserDisconnectedFlag();
            Query = CreateDefaultQuery();
            StatusMessage = $"Connected to the default '{_options.DefaultDatabaseName}' database.";
            await LoadPageStateAsync(cancellationToken, preserveFormValues: true).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            ErrorMessage ??= ex.Message;
            await LoadPageStateAsync(cancellationToken, preserveFormValues: true).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Builds the initial connection-form state: when a default SharpCoreDB server is
    /// configured (container/server deployment) the server fields are prefilled; otherwise
    /// the desktop default (local database) is used.
    /// </summary>
    private ConnectionRequest CreateInitialConnection() =>
        _options.HasDefaultServer ? CreateDefaultServerConnection() : CreateDefaultConnection();

    /// <summary>
    /// Builds a connection request for the configured default SharpCoreDB gRPC server
    /// (SCDMS__DefaultServer*).
    /// </summary>
    private ConnectionRequest CreateDefaultServerConnection() => new()
    {
        Name = $"{_options.DefaultServerHost}:{_options.DefaultServerPort}/{_options.DefaultServerDatabase}",
        ConnectionMode = ViewerConnectionMode.Server,
        ServerHost = _options.DefaultServerHost,
        ServerPort = _options.DefaultServerPort,
        ServerUseSsl = _options.DefaultServerUseSsl,
        ServerPreferHttp3 = _options.DefaultServerPreferHttp3,
        ServerDatabase = _options.DefaultServerDatabase,
        ServerUsername = _options.DefaultServerUsername,
        Password = _options.DefaultServerPassword
    };

    /// <summary>
    /// Connects the current browser session to the configured default SharpCoreDB server
    /// (used in container/server deployments with SCDMS__DefaultServerAutoConnect=true).
    /// </summary>
    private async Task ConnectToDefaultServerAsync(CancellationToken cancellationToken)
    {
        if (!_options.HasDefaultServer)
        {
            return;
        }

        try
        {
            Connection = CreateDefaultServerConnection();

            await _transactionService.ClearAsync(cancellationToken).ConfigureAwait(false);
            var session = await _viewerConnectionService.ConnectAsync(Connection, cancellationToken).ConfigureAwait(false);
            await SaveRecentConnectionAsync(session, cancellationToken).ConfigureAwait(false);
            ClearUserDisconnectedFlag();
            Query = CreateDefaultQuery();
            StatusMessage = $"Connected to the default server '{session.DisplayTarget}'.";
            await LoadPageStateAsync(cancellationToken, preserveFormValues: true).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Keep the connection form prefilled so the user can retry or adjust the details.
            Connection = CreateDefaultServerConnection();
            ErrorMessage ??= ex.Message;
            await LoadPageStateAsync(cancellationToken, preserveFormValues: true).ConfigureAwait(false);
        }
    }
}