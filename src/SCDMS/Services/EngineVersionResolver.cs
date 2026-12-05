using System.Reflection;
using SharpCoreDB;

namespace Scdms.Services;

/// <summary>
/// Resolves the SharpCoreDB engine version shown in the capability contract. The engine assembly ships
/// without version metadata (its <c>FileVersion</c> is <c>0.0.0.0</c> in 2.3.4 and 2.3.5), so
/// <c>SCDMS.csproj</c> embeds the centrally pinned package version as assembly metadata, and placeholder
/// versions are ignored instead of displayed.
/// </summary>
public static class EngineVersionResolver
{
    /// <summary>The value reported when no source yields a usable version.</summary>
    public const string Unknown = "unknown";

    /// <summary>The assembly-metadata key the build embeds on the SCDMS assembly.</summary>
    public const string PackageVersionMetadataKey = "SharpCoreDBVersion";

    /// <summary>Resolves the engine version of the SharpCoreDB assembly this studio runs against.</summary>
    /// <returns>The engine version, or <see cref="Unknown"/>.</returns>
    public static string Resolve() =>
        Resolve(typeof(DatabaseFactory).Assembly, typeof(EngineVersionResolver).Assembly);

    /// <summary>
    /// Resolves the engine version from the engine and studio assemblies, preferring real assembly
    /// metadata over the pinned package version.
    /// </summary>
    /// <param name="engineAssembly">The SharpCoreDB assembly that executes queries.</param>
    /// <param name="studioAssembly">The SCDMS assembly carrying the embedded package version.</param>
    /// <returns>The engine version, or <see cref="Unknown"/>.</returns>
    public static string Resolve(Assembly engineAssembly, Assembly studioAssembly)
    {
        ArgumentNullException.ThrowIfNull(engineAssembly);
        ArgumentNullException.ThrowIfNull(studioAssembly);

        return Resolve(
            engineAssembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion,
            engineAssembly.GetName().Version?.ToString(3),
            PackagedVersion(studioAssembly));
    }

    /// <summary>Resolves the engine version from the candidate sources, in priority order.</summary>
    /// <param name="informationalVersion">The engine's informational version, when it has one.</param>
    /// <param name="assemblyVersion">The engine's assembly version, when it has one.</param>
    /// <param name="packagedVersion">The SharpCoreDB package version embedded by the build.</param>
    /// <returns>The first usable version, or <see cref="Unknown"/> when every source is a placeholder.</returns>
    public static string Resolve(
        string? informationalVersion,
        string? assemblyVersion,
        string? packagedVersion) =>
        Normalize(informationalVersion)
        ?? Normalize(assemblyVersion)
        ?? Normalize(packagedVersion)
        ?? Unknown;

    /// <summary>Gets the SharpCoreDB package version embedded as assembly metadata.</summary>
    /// <param name="assembly">The SCDMS assembly carrying the embedded package version.</param>
    /// <returns>The embedded package version, or <see langword="null"/> when the build embedded none.</returns>
    public static string? PackagedVersion(Assembly assembly)
    {
        ArgumentNullException.ThrowIfNull(assembly);

        return assembly
            .GetCustomAttributes<AssemblyMetadataAttribute>()
            .FirstOrDefault(static attribute =>
                string.Equals(attribute.Key, PackageVersionMetadataKey, StringComparison.Ordinal))?
            .Value;
    }

    /// <summary>
    /// Drops build metadata and rejects the placeholder versions an assembly reports when it has no
    /// version metadata.
    /// </summary>
    /// <param name="version">Raw version text, for example <c>2.3.5+7d1c2b9</c>.</param>
    /// <returns>The normalized version, or <see langword="null"/> when it is missing or a placeholder.</returns>
    public static string? Normalize(string? version)
    {
        if (string.IsNullOrWhiteSpace(version))
        {
            return null;
        }

        string trimmed = version.Split('+')[0].Trim();
        return trimmed.Length == 0 || trimmed.StartsWith("0.0.0", StringComparison.Ordinal)
            ? null
            : trimmed;
    }
}
