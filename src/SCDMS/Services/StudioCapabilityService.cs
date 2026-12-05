using Scdms.Models;

namespace Scdms.Services;

/// <summary>
/// Resolves the active session and delegates contract creation to the stateless builder.
/// </summary>
public sealed class StudioCapabilityService(
    IViewerConnectionService connectionService,
    CapabilityContractBuilder builder) : IStudioCapabilityService
{
    private readonly IViewerConnectionService _connectionService = connectionService;
    private readonly CapabilityContractBuilder _builder = builder;

    /// <inheritdoc />
    public CapabilityContract GetCurrent() => GetFor(_connectionService.GetCurrentSession());

    /// <inheritdoc />
    public CapabilityContract GetFor(ViewerSessionState? session) => _builder.Build(session);
}
