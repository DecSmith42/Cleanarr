using Cleanarr.Domain.Storage;

namespace Cleanarr.Domain.Tests.Storage;

internal static class StorageLayoutTestData
{
    public static StorageVolume Volume(string name, string path) =>
        new(StorageVolumeName.Create(name), path);

    public static StoragePathMapping Mapping(StorageSource source, string remotePath, string volume)
    {
        Assert.True(RemotePathPrefix.TryParse(remotePath, out var prefix));

        return new(source, prefix!, StorageVolumeName.Create(volume));
    }

    public static StorageLayout Layout(IEnumerable<StorageVolume> volumes, params StoragePathMapping[] mappings) =>
        new(volumes, mappings);
}
