using Scdms.Models;

namespace Scdms.Services;

/// <summary>
/// Coordinates multi-connection Studio workflows, including transaction cleanup and
/// per-connection capability contracts.
/// </summary>
public interface IStudioConnectionService
{
    IReadOnlyList<ConnectionDescriptor> List();

    Task<ConnectionDescriptor> ConnectAsync(ConnectionRequest request, CancellationToken cancellationToken = default);

    Task<bool> ActivateAsync(Guid id, CancellationToken cancellationToken = default);

    Task<bool> RemoveAsync(Guid id, CancellationToken cancellationToken = default);
}
