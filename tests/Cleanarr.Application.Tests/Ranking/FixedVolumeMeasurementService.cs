using Cleanarr.Application.Storage;
using Cleanarr.Domain.Storage;

namespace Cleanarr.Application.Tests.Ranking;

/// <summary>
///     A measurement service that returns one fixed set and counts its calls, so a test can assert that a run measures
///     exactly once and decides from exactly that set.
/// </summary>
internal sealed class FixedVolumeMeasurementService(StorageVolumeMeasurementSet set) : IStorageVolumeMeasurementService
{
    public int Calls { get; private set; }

    /// <summary>Runs during each measurement, to change state while the volumes are being measured.</summary>
    public Action? OnMeasure { get; set; }

    public Task<StorageVolumeMeasurementSet> MeasureAsync(CancellationToken cancellationToken = default)
    {
        Calls++;
        OnMeasure?.Invoke();

        return Task.FromResult(set);
    }
}

/// <summary>A measurement service that fails the test if anything measures through it.</summary>
internal sealed class ForbiddenVolumeMeasurementService : IStorageVolumeMeasurementService
{
    public Task<StorageVolumeMeasurementSet> MeasureAsync(CancellationToken cancellationToken = default) =>
        throw new InvalidOperationException("Nothing may measure volumes here.");
}

/// <summary>
///     Synthetic layouts and measurement entries for volume-mode run tests. Every path is a placeholder under
///     <c>/media</c> or <c>/remote</c>.
/// </summary>
internal static class VolumeRunLayouts
{
    /// <summary>
    ///     Three volumes. Radarr maps <c>/remote/movies</c> to <c>disk_a</c> and <c>/remote/movies-uhd</c> to
    ///     <c>disk_b</c>; Sonarr maps <c>/remote/tv</c> to <c>disk_b</c> and <c>/remote/tv-kids</c> to <c>disk_c</c>. So
    ///     Radarr never maps <c>disk_c</c> and Sonarr never maps <c>disk_a</c>.
    /// </summary>
    public static StorageLayout ThreeVolumes() =>
        new([Volume("disk_a", "/media/disk_a"), Volume("disk_b", "/media/disk_b"), Volume("disk_c", "/media/disk_c")],
        [
            Mapping(StorageSource.Radarr, "/remote/movies", "disk_a"),
            Mapping(StorageSource.Radarr, "/remote/movies-uhd", "disk_b"),
            Mapping(StorageSource.Sonarr, "/remote/tv", "disk_b"),
            Mapping(StorageSource.Sonarr, "/remote/tv-kids", "disk_c"),
        ]);

    /// <summary>Two volumes mapped by Radarr only, so TV has no mapping at all.</summary>
    public static StorageLayout RadarrOnly() =>
        new([Volume("disk_a", "/media/disk_a"), Volume("disk_b", "/media/disk_b")],
        [
            Mapping(StorageSource.Radarr, "/remote/movies", "disk_a"),
            Mapping(StorageSource.Radarr, "/remote/movies-uhd", "disk_b"),
        ]);

    /// <summary>Two volumes mapped by Sonarr only, so movies have no mapping at all.</summary>
    public static StorageLayout SonarrOnly() =>
        new([Volume("disk_a", "/media/disk_a"), Volume("disk_b", "/media/disk_b")],
        [
            Mapping(StorageSource.Sonarr, "/remote/tv", "disk_a"),
            Mapping(StorageSource.Sonarr, "/remote/tv-kids", "disk_b"),
        ]);

    public static StorageVolumeName Name(string volume) =>
        StorageVolumeName.Create(volume);

    public static StorageVolumeMeasurementEntry Available(
        string volume,
        string identity,
        long freeBytes,
        long totalBytes,
        DateTimeOffset asOfUtc) =>
        new()
        {
            Name = Name(volume),
            Status = StorageVolumeStatus.Available,
            FreeBytes = freeBytes,
            TotalBytes = totalBytes,
            AsOfUtc = asOfUtc,
            Identity = identity,
        };

    public static StorageVolumeMeasurementEntry Withheld(
        string volume,
        StorageVolumeStatus status,
        StorageVolumeFailureCategory category) =>
        new()
        {
            Name = Name(volume),
            Status = status,
            FailureCategory = category,
        };

    public static FixedVolumeMeasurementService Measuring(params StorageVolumeMeasurementEntry[] entries) =>
        new(new(entries));

    private static StorageVolume Volume(string name, string path) =>
        new(StorageVolumeName.Create(name), path);

    private static StoragePathMapping Mapping(StorageSource source, string remotePath, string volume)
    {
        Assert.True(RemotePathPrefix.TryParse(remotePath, out var prefix));

        return new(source, prefix!, StorageVolumeName.Create(volume));
    }
}
