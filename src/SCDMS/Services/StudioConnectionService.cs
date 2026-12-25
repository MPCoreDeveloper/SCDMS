using Scdms.Models;

namespace Scdms.Services;

/// <summary>
/// Safe façade over the session registry for Studio and API consumers.
/// </summary>
public sealed class StudioConnectionService(
    IViewerConnectionService connectionService,
    IViewerTransactionService transactionService,
    IStudioCapabilityService capabilityService) : IStudioConnectionService
{
    private readonly IViewerConnectionService _connectionService = connectionService;
    private readonly IViewerTransactionService _transactionService = transactionService;
    private readonly IStudioCapabilityService _capabilityService = capabilityService;

    public IReadOnlyList<ConnectionDescriptor> List()
    {
        Guid? activeId = _connectionService.ActiveConnectionId;
        return [.. _connectionService.GetConnections()
            .Select(connection => ToDescriptor(connection, activeId))
            .OrderByDescending(connection => connection.IsActive)
            .ThenByDescending(connection => connection.LastUsedUtc)];
    }

    public async Task<ConnectionDescriptor> ConnectAsync(
        ConnectionRequest request,
        CancellationToken cancellationToken = default)
    {
        RegisteredConnection connection = await _connectionService
            .ConnectRegisteredAsync(request, cancellationToken)
            .ConfigureAwait(false);
        await _transactionService.ClearAsync(cancellationToken).ConfigureAwait(false);
        return ToDescriptor(connection, _connectionService.ActiveConnectionId);
    }

    public async Task<bool> ActivateAsync(Guid id, CancellationToken cancellationToken = default)
    {
        if (_connectionService.GetConnections().All(connection => connection.Id != id))
        {
            return false;
        }

        await _transactionService.ClearAsync(cancellationToken).ConfigureAwait(false);
        return await _connectionService.ActivateConnectionAsync(id, cancellationToken).ConfigureAwait(false);
    }

    public async Task<bool> RemoveAsync(Guid id, CancellationToken cancellationToken = default)
    {
        if (_connectionService.GetConnections().All(connection => connection.Id != id))
        {
            return false;
        }

        if (_connectionService.ActiveConnectionId == id)
        {
            await _transactionService.ClearAsync(cancellationToken).ConfigureAwait(false);
        }

        return await _connectionService.RemoveConnectionAsync(id, cancellationToken).ConfigureAwait(false);
    }

    private ConnectionDescriptor ToDescriptor(RegisteredConnection connection, Guid? activeId)
    {
        ViewerSessionState session = connection.Session;
        return new ConnectionDescriptor
        {
            Id = connection.Id,
            Name = session.Name,
            ConnectionMode = session.ConnectionMode,
            DisplayTarget = session.DisplayTarget,
            LocalStorageMode = session.ConnectionMode == ViewerConnectionMode.Local
                ? session.LocalStorageMode.ToString()
                : null,
            LocalSqlDialect = session.ConnectionMode == ViewerConnectionMode.Local
                ? session.LocalSqlDialect.ToString()
                : null,
            LocalSqliteRowIdMode = session.ConnectionMode == ViewerConnectionMode.Local
                ? session.LocalSqliteRowIdMode.ToString()
                : null,
            LocalConcurrencyMode = session.ConnectionMode == ViewerConnectionMode.Local
                ? session.LocalConcurrencyMode.ToString()
                : null,
            LocalReadOnly = session.LocalReadOnly,
            SafeModeEnabled = session.SafeModeEnabled,
            IsActive = connection.Id == activeId,
            ConnectedAtUtc = session.ConnectedAtUtc,
            LastUsedUtc = connection.LastUsedUtc,
            Capabilities = _capabilityService.GetFor(session)
        };
    }
}
