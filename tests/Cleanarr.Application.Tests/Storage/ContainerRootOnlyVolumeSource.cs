using Cleanarr.Application.Storage;

namespace Cleanarr.Application.Tests.Storage;

/// <summary>
///     A container host whose only mount is its own root filesystem, so every configured storage path lies outside any
///     bind mount. Measuring anything fails the test with an exception that is not a measurement failure.
/// </summary>
internal sealed class ContainerRootOnlyVolumeSource : IStorageVolumeSource
{
    public bool MeasuresAnyDirectory => false;

    public bool RefusesRootMount => true;

    public bool DirectoryExists(string path) => true;

    public string ResolvePath(string path) => path;

    public IReadOnlyList<string> GetMountPoints() => ["/"];

    public StorageVolumeSpace? Measure(string path) =>
        throw new NotSupportedException($"'{path}' must not be measured in a container.");

    public string GetVolumeIdentity(string measuredTarget) =>
        throw new NotSupportedException($"'{measuredTarget}' must not be identified in a container.");
}
