using System.Security.Cryptography;
using System.Text;

namespace Cleanarr.Domain.Storage;

/// <summary>
///     The configured storage volumes and the Radarr and Sonarr path mappings onto them. With no volumes the layout is
///     legacy: each library keeps its single <c>Storage:Path</c> or <c>Storage:TvPath</c>, exactly as before volumes
///     existed. The host builds one layout at startup and never rebinds it, so a change needs a restart.
/// </summary>
public sealed class StorageLayout
{
    /// <summary>How long one volume measurement may take when no timeout is configured.</summary>
    public static readonly TimeSpan DefaultMeasurementTimeout = TimeSpan.FromSeconds(10);

    private const string FingerprintFormatVersion = "1";

    private readonly Dictionary<StorageVolumeName, StorageVolume> _volumes;

    public StorageLayout(
        IEnumerable<StorageVolume> volumes,
        IEnumerable<StoragePathMapping> mappings,
        TimeSpan? measurementTimeout = null)
    {
        ArgumentNullException.ThrowIfNull(volumes);
        ArgumentNullException.ThrowIfNull(mappings);

        var volumeList = volumes.ToList();

        if (volumeList.Any(volume => volume is null))
            throw new ArgumentException("A storage volume is missing.", nameof(volumes));

        volumeList = [.. volumeList.OrderBy(volume => volume.Name)];

        _volumes = new Dictionary<StorageVolumeName, StorageVolume>();

        foreach (var volume in volumeList)
            if (!_volumes.TryAdd(volume.Name, volume))
                throw new ArgumentException("Two storage volumes have the same name.", nameof(volumes));

        if (volumeList
                .GroupBy(volume => volume.CanonicalPath, StringComparer.Ordinal)
                .Any(group => group.Count() > 1))
            throw new ArgumentException("Two storage volumes have the same path.", nameof(volumes));

        var rawMappings = mappings.ToList();

        if (rawMappings.Any(mapping => mapping is null))
            throw new ArgumentException("A storage path mapping is missing.", nameof(mappings));

        var mappingList = rawMappings
            .OrderBy(mapping => mapping.Source)
            .ThenBy(mapping => mapping.RemotePath.Canonical, StringComparer.Ordinal)
            .ToList();

        if (mappingList.Any(mapping => !_volumes.ContainsKey(mapping.Volume)))
            throw new ArgumentException("A storage path mapping names no configured volume.", nameof(mappings));

        if (mappingList
                .GroupBy(mapping => (mapping.Source, mapping.RemotePath.Canonical))
                .Any(group => group.Count() > 1))
            throw new ArgumentException("Two storage path mappings have the same source and prefix.",
                nameof(mappings));

        var timeout = measurementTimeout ?? DefaultMeasurementTimeout;

        if (timeout <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(measurementTimeout),
                "The measurement timeout must be positive.");

        Volumes = volumeList;
        Mappings = mappingList;
        MeasurementTimeout = timeout;
        Fingerprint = volumeList.Count == 0
            ? null
            : ComputeFingerprint(volumeList, mappingList);
    }

    /// <summary>The legacy layout: no volumes and no mappings.</summary>
    public static StorageLayout Empty { get; } = new([], []);

    /// <summary>True when no volumes are configured, so each library uses its single legacy path.</summary>
    public bool IsLegacy => Volumes.Count == 0;

    /// <summary>The configured volumes, ordered by name.</summary>
    public IReadOnlyList<StorageVolume> Volumes { get; }

    /// <summary>The path mappings, ordered by source and then by normalized prefix.</summary>
    public IReadOnlyList<StoragePathMapping> Mappings { get; }

    /// <summary>How long one volume measurement may take in volume mode.</summary>
    public TimeSpan MeasurementTimeout { get; }

    /// <summary>
    ///     The lowercase hex SHA-256 of the normalized volumes and mappings, or null for a legacy layout. It does not
    ///     depend on configuration order or on how a path is spelt, and it changes whenever an allocation or a measured
    ///     directory could change. It holds configuration paths in hashed form only.
    /// </summary>
    public string? Fingerprint { get; }

    public StorageVolume? FindVolume(StorageVolumeName name) =>
        _volumes.GetValueOrDefault(name);

    /// <summary>The volumes that at least one mapping of <paramref name="source" /> targets, ordered by name.</summary>
    public IReadOnlyList<StorageVolumeName> VolumesFor(StorageSource source) =>
    [
        .. Mappings
            .Where(mapping => mapping.Source == source)
            .Select(mapping => mapping.Volume)
            .Distinct()
            .Order(),
    ];

    private static string ComputeFingerprint(
        IReadOnlyList<StorageVolume> volumes,
        IReadOnlyList<StoragePathMapping> mappings)
    {
        // Tab and newline delimit fields and entries. Neither can occur in a name or a parsed path, which refuse
        // control characters, so the text is unambiguous.
        var text = new StringBuilder();
        text.Append(FingerprintFormatVersion).Append('\n');

        foreach (var volume in volumes)
            text
                .Append("volume\t")
                .Append(volume.Name.Value)
                .Append('\t')
                .Append(volume.CanonicalPath)
                .Append('\n');

        foreach (var mapping in mappings)
            text
                .Append("mapping\t")
                .Append(mapping.Source.ToString())
                .Append('\t')
                .Append(mapping.RemotePath.Canonical)
                .Append('\t')
                .Append(mapping.Volume.Value)
                .Append('\n');

        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(text.ToString()));

        return Convert.ToHexStringLower(hash);
    }
}
