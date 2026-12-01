using Cleanarr.Domain.Storage;

namespace Cleanarr.Application.Tests.Storage;

/// <summary>Synthetic volume-mode layouts. Every path is a placeholder under <c>/media</c> or <c>/remote</c>.</summary>
internal static class VolumeModeLayouts
{
    /// <summary>
    ///     Two volumes: Radarr's <c>/remote/movies</c> on <c>disk_a</c>, Radarr's <c>/remote/movies-uhd</c> and Sonarr's
    ///     <c>/remote/tv</c> on <c>disk_b</c>.
    /// </summary>
    public static StorageLayout TwoVolumes() =>
        new([Volume("disk_a", "/media/disk_a"), Volume("disk_b", "/media/disk_b")],
        [
            Mapping(StorageSource.Radarr, "/remote/movies", "disk_a"),
            Mapping(StorageSource.Radarr, "/remote/movies-uhd", "disk_b"),
            Mapping(StorageSource.Sonarr, "/remote/tv", "disk_b"),
        ]);

    /// <summary>
    ///     One volume per name, at <c>/media/&lt;name&gt;</c>, each the target of a Radarr mapping of
    ///     <c>/remote/&lt;name&gt;</c>, with an optional measurement timeout.
    /// </summary>
    public static StorageLayout Named(TimeSpan? measurementTimeout, params string[] names) =>
        new([.. names.Select(name => Volume(name, VolumePath(name)))],
            [.. names.Select(name => Mapping(StorageSource.Radarr, $"/remote/{name}", name))],
            measurementTimeout);

    /// <summary>The placeholder path of a volume created by <see cref="Named" />.</summary>
    public static string VolumePath(string name) => $"/media/{name}";

    /// <summary>One volume, <c>disk_a</c>, that only Sonarr maps to.</summary>
    public static StorageLayout SonarrOnly() =>
        new([Volume("disk_a", "/media/disk_a")], [Mapping(StorageSource.Sonarr, "/remote/tv", "disk_a")]);

    public static StorageAllocation On(string volume) =>
        StorageAllocation.Allocated(StorageVolumeName.Create(volume));

    public static StorageAllocation Not(StorageAllocationCode code) =>
        StorageAllocation.NotAllocated(code);

    private static StorageVolume Volume(string name, string path) =>
        new(StorageVolumeName.Create(name), path);

    private static StoragePathMapping Mapping(StorageSource source, string remotePath, string volume)
    {
        Assert.True(RemotePathPrefix.TryParse(remotePath, out var prefix));

        return new(source, prefix!, StorageVolumeName.Create(volume));
    }
}
