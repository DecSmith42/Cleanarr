namespace Cleanarr.Application.Storage;

/// <summary>
///     Validates <see cref="StorageLayoutOptions" /> and builds the <see cref="StorageLayout" />. Runs during composition,
///     before the host is built, so a structurally wrong storage section stops startup. Every error is an
///     <see cref="InvalidOperationException" /> that names the configuration key and never its value. Nothing here
///     touches the disk: a missing, unmounted, or unreadable volume path is a runtime condition of that volume, not a
///     startup error.
/// </summary>
public static class StorageLayoutFactory
{
    public const int MaximumVolumes = 16;
    public const int MaximumPathMappings = 64;

    public static readonly TimeSpan MaximumMeasurementTimeout = TimeSpan.FromMinutes(5);

    private const string Section = "Storage";
    private const string VolumesKey = Section + ":Volumes";
    private const string PathMappingsKey = Section + ":PathMappings";
    private const string MeasurementTimeoutKey = Section + ":MeasurementTimeout";

    public static StorageLayout Create(StorageLayoutOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        var volumeMode = options.Volumes.Count > 0;

        if (volumeMode && (!string.IsNullOrWhiteSpace(options.Path) || !string.IsNullOrWhiteSpace(options.TvPath)))
            throw Error("Storage:Path and Storage:TvPath cannot be combined with Storage:Volumes. " +
                        "Remove the legacy keys.");

        var timeout = volumeMode
            ? ParseMeasurementTimeout(options.MeasurementTimeout)
            : StorageLayout.DefaultMeasurementTimeout;

        var volumes = CreateVolumes(options.Volumes);
        var mappings = CreateMappings(options.PathMappings, volumes);

        return new StorageLayout(volumes, mappings, timeout);
    }

    /// <summary>
    ///     The conditions worth a startup warning but not a refusal, each naming keys only: unrecognised keys in legacy
    ///     mode, a volume that no mapping targets, and a library that has no mapping and so gets no previews.
    /// </summary>
    public static IReadOnlyList<string> GetStartupWarnings(StorageLayoutOptions options, StorageLayout layout)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(layout);

        var warnings = options
            .UnrecognisedKeys
            .Select(key => $"{key} is not a recognised storage setting and is ignored.")
            .ToList();

        if (layout.IsLegacy)
            return warnings;

        warnings.AddRange(layout
            .Volumes
            .Where(volume => layout.Mappings.All(mapping => mapping.Volume != volume.Name))
            .Select(volume => $"{VolumesKey}:{volume.Name} has no path mapping, so no item is counted on it."));

        if (layout.VolumesFor(StorageSource.Radarr).Count == 0)
            warnings.Add($"{PathMappingsKey} has no Radarr mapping, so movie storage recommendations are withheld.");

        if (layout.VolumesFor(StorageSource.Sonarr).Count == 0)
            warnings.Add($"{PathMappingsKey} has no Sonarr mapping, so TV storage recommendations are withheld.");

        return warnings;
    }

    private static TimeSpan ParseMeasurementTimeout(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return StorageLayout.DefaultMeasurementTimeout;

        if (!TimeSpan.TryParse(value, CultureInfo.InvariantCulture, out var timeout) ||
            timeout <= TimeSpan.Zero ||
            timeout > MaximumMeasurementTimeout)
            throw Error($"{MeasurementTimeoutKey} must be a positive duration of at most 5 minutes.");

        return timeout;
    }

    private static List<StorageVolume> CreateVolumes(IReadOnlyList<StorageVolumeOptions> options)
    {
        if (options.Count > MaximumVolumes)
            throw Error($"{VolumesKey} has more than {MaximumVolumes} entries.");

        var ordered = options
            .OrderBy(volume => volume.Name, StringComparer.Ordinal)
            .ToList();

        var volumes = new List<StorageVolume>(ordered.Count);

        foreach (var option in ordered)
        {
            var key = $"{VolumesKey}:{option.Name}";

            if (!StorageVolumeName.TryCreate(option.Name, out var name))
                throw Error($"{key} has an invalid name.");

            var path = ToHostSeparators(option.Path);

            if (!IsAbsoluteDirectoryPath(path))
                throw Error($"{key}:Path must be an absolute directory path.");

            var volume = new StorageVolume(name!, path!);

            if (volumes.Any(existing => existing.CanonicalPath == volume.CanonicalPath))
                throw Error($"{key}:Path duplicates another volume.");

            volumes.Add(volume);
        }

        return volumes;
    }

    /// <summary>
    ///     A volume path is local to this host, so on Windows <c>/</c> is a directory separator: <c>//server/share</c> is
    ///     the UNC path <c>\\server\share</c>, not a POSIX path. Normalizing first keeps its validation, duplicate
    ///     detection, and fingerprint the same for every spelling. Remote prefixes are not normalized here; their style is
    ///     their own app's.
    /// </summary>
    private static string? ToHostSeparators(string? path) =>
        OperatingSystem.IsWindows()
            ? path?.Replace('/', '\\')
            : path;

    private static bool IsAbsoluteDirectoryPath(string? path) =>
        !string.IsNullOrWhiteSpace(path) &&
        Path.IsPathFullyQualified(path) &&
        RemotePathPrefix.TryParse(path, out _);

    private static List<StoragePathMapping> CreateMappings(
        IReadOnlyList<StoragePathMappingOptions> options,
        IReadOnlyList<StorageVolume> volumes)
    {
        if (options.Count > MaximumPathMappings)
            throw Error($"{PathMappingsKey} has more than {MaximumPathMappings} entries.");

        var mappings = new List<(int Index, StoragePathMapping Mapping)>(options.Count);

        foreach (var option in options.OrderBy(mapping => mapping.Index))
        {
            var key = $"{PathMappingsKey}:{option.Index}";

            if (!TryParseSource(option.Source, out var source))
                throw Error($"{key}:Source must be Radarr or Sonarr.");

            if (!RemotePathPrefix.TryParse(option.RemotePath, out var remotePath))
                throw Error($"{key}:RemotePath must be an absolute path.");

            if (!StorageVolumeName.TryCreate(option.Volume, out var volume) ||
                volumes.All(configured => configured.Name != volume))
                throw Error($"{key}:Volume names no configured volume.");

            var mapping = new StoragePathMapping(source, remotePath!, volume!);

            var duplicate = mappings.FirstOrDefault(existing =>
                existing.Mapping.Source == source &&
                existing.Mapping.RemotePath.Canonical == remotePath!.Canonical);

            if (duplicate.Mapping is not null)
                throw Error($"{key} duplicates mapping {duplicate.Index}.");

            mappings.Add((option.Index, mapping));
        }

        return [.. mappings.Select(entry => entry.Mapping)];
    }

    private static bool TryParseSource(string? value, out StorageSource source)
    {
        source = default;

        if (string.Equals(value, nameof(StorageSource.Radarr), StringComparison.OrdinalIgnoreCase))
            source = StorageSource.Radarr;
        else if (string.Equals(value, nameof(StorageSource.Sonarr), StringComparison.OrdinalIgnoreCase))
            source = StorageSource.Sonarr;
        else
            return false;

        return true;
    }

    private static InvalidOperationException Error(string message) =>
        new($"Cleanarr will not start: {message}");
}
