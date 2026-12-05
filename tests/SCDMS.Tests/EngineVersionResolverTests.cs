using System.Reflection;
using Scdms.Services;
using SharpCoreDB;

namespace SCDMS.Tests;

public sealed class EngineVersionResolverTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("0.0.0")]
    [InlineData("0.0.0.0")]
    public void Normalize_ReturnsNull_ForMissingAndPlaceholderVersions(string? version) =>
        Assert.Null(EngineVersionResolver.Normalize(version));

    [Theory]
    [InlineData("2.3.6", "2.3.6")]
    [InlineData("2.3.6+7d1c2b9a", "2.3.6")]
    [InlineData(" 1.4.0 ", "1.4.0")]
    [InlineData("2.3.6-beta.1", "2.3.6-beta.1")]
    public void Normalize_DropsBuildMetadataAndTrims(string version, string expected) =>
        Assert.Equal(expected, EngineVersionResolver.Normalize(version));

    [Fact]
    public void PackagedVersion_ReadsThePinnedPackageVersionFromTheBuild()
    {
        string? packaged = EngineVersionResolver.PackagedVersion(typeof(EngineVersionResolver).Assembly);

        Assert.False(string.IsNullOrWhiteSpace(packaged));
        Assert.Matches(@"^\d+\.\d+", packaged);
    }

    [Fact]
    public void PackagedVersion_ReturnsNull_WhenTheAssemblyCarriesNoMetadata() =>
        Assert.Null(EngineVersionResolver.PackagedVersion(typeof(DatabaseFactory).Assembly));

    [Fact]
    public void PackagedVersion_NullAssembly_Throws()
    {
        ArgumentNullException exception = Assert.Throws<ArgumentNullException>(
            () => EngineVersionResolver.PackagedVersion(null!));

        Assert.Equal("assembly", exception.ParamName);
    }

    [Fact]
    public void Resolve_NullEngineAssembly_Throws()
    {
        ArgumentNullException exception = Assert.Throws<ArgumentNullException>(
            () => EngineVersionResolver.Resolve(null!, typeof(EngineVersionResolver).Assembly));

        Assert.Equal("engineAssembly", exception.ParamName);
    }

    [Fact]
    public void Resolve_NullStudioAssembly_Throws()
    {
        ArgumentNullException exception = Assert.Throws<ArgumentNullException>(
            () => EngineVersionResolver.Resolve(typeof(DatabaseFactory).Assembly, null!));

        Assert.Equal("studioAssembly", exception.ParamName);
    }

    [Theory]
    [InlineData("2.3.6+7d1c2b9a", "0.0.0", "2.3.5", "2.3.6")]
    [InlineData(null, "2.3.6", "2.3.5", "2.3.6")]
    [InlineData("0.0.0", "0.0.0", "2.3.6", "2.3.6")]
    [InlineData("", "   ", "2.3.6", "2.3.6")]
    [InlineData(null, null, null, EngineVersionResolver.Unknown)]
    public void Resolve_UsesTheFirstUsableSource(
        string? informationalVersion,
        string? assemblyVersion,
        string? packagedVersion,
        string expected) =>
        Assert.Equal(
            expected,
            EngineVersionResolver.Resolve(informationalVersion, assemblyVersion, packagedVersion));

    [Fact]
    public void Resolve_Assemblies_ReportsTheVersionTheEngineAssemblyDeclares()
    {
        // SharpCoreDB 2.3.6 fixed the metadata the engine assembly reports (2.3.4 and 2.3.5 announced
        // FileVersion 0.0.0.0), so resolving against the engine assembly alone now yields a real version
        // instead of depending on the embedded package version — and it must match the version SCDMS pins.
        string engineOnly = EngineVersionResolver.Resolve(
            typeof(DatabaseFactory).Assembly,
            typeof(DatabaseFactory).Assembly);

        Assert.NotEqual(EngineVersionResolver.Unknown, engineOnly);
        Assert.False(engineOnly.StartsWith("0.0.0", StringComparison.Ordinal));
        Assert.Equal(
            EngineVersionResolver.Normalize(EngineVersionResolver.PackagedVersion(typeof(EngineVersionResolver).Assembly)),
            engineOnly);
        Assert.Equal(engineOnly, EngineVersionResolver.Resolve());
    }

    [Fact]
    public void Resolve_Assemblies_PrefersARealVersionOverThePackagedVersion()
    {
        string? studioVersion = EngineVersionResolver.Normalize(typeof(EngineVersionResolver).Assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion);

        string version = EngineVersionResolver.Resolve(
            typeof(EngineVersionResolver).Assembly,
            typeof(EngineVersionResolver).Assembly);

        Assert.Equal(studioVersion, version);
        Assert.NotEqual(
            EngineVersionResolver.PackagedVersion(typeof(EngineVersionResolver).Assembly),
            version);
        Assert.False(version.StartsWith("0.0.0", StringComparison.Ordinal));
    }

    [Fact]
    public void Resolve_UsesTheStudioEngineAssemblyAndIsNotAPlaceholder()
    {
        string version = EngineVersionResolver.Resolve();

        Assert.False(string.IsNullOrWhiteSpace(version));
        Assert.NotEqual(EngineVersionResolver.Unknown, version);
        Assert.NotEqual("0.0.0", version);
    }
}
