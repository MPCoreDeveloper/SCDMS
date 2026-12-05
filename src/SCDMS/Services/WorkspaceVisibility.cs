using Scdms.Models;

namespace Scdms.Services;

/// <summary>
/// Workspace scope rules shared by the classic page and the Studio API.
/// </summary>
public static class WorkspaceVisibility
{
    public static bool IsVisibleForTarget(string? itemTargetKey, string? activeTargetKey)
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

    public static bool IsSameSavedQuerySlot(
        SavedQueryItem item,
        string queryName,
        ViewerConnectionMode mode,
        string? targetKey) =>
        string.Equals(item.Name, queryName, StringComparison.OrdinalIgnoreCase)
        && item.ConnectionMode == mode
        && string.Equals(item.TargetKey ?? string.Empty, targetKey ?? string.Empty, StringComparison.Ordinal);

    /// <summary>Finds a saved query by id that is visible for <paramref name="activeTargetKey"/>.</summary>
    public static SavedQueryItem? FindVisibleSavedQuery(
        QueryWorkspaceState workspace,
        Guid id,
        string? activeTargetKey) =>
        workspace.SavedQueries.FirstOrDefault(item =>
            item.Id == id && IsVisibleForTarget(item.TargetKey, activeTargetKey));
}
