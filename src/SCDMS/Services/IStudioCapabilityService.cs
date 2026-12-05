using Scdms.Models;

namespace Scdms.Services;

/// <summary>
/// Exposes the capability contract for the current browser session.
/// </summary>
public interface IStudioCapabilityService
{
    /// <summary>
    /// Gets the current connection's capability contract. A disconnected session returns a contract
    /// with <see cref="CapabilityContract.Connected"/> set to <see langword="false"/>.
    /// </summary>
    CapabilityContract GetCurrent();

    /// <summary>
    /// Gets the contract for a specific registered session without changing the active connection.
    /// </summary>
    CapabilityContract GetFor(ViewerSessionState? session);
}
