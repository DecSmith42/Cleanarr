namespace Cleanarr.Domain.Storage;

/// <summary>The state of one configured volume, or of one volume group, in a measurement set.</summary>
public enum StorageVolumeStatus
{
    /// <summary>Measured, with valid figures and, when more than one volume is configured, a known identity.</summary>
    Available,

    /// <summary>The volume reported that it is not ready.</summary>
    Unavailable,

    /// <summary>The measurement is older than the library's storage freshness threshold.</summary>
    Stale,

    /// <summary>The volume could not be measured, including a measurement that timed out.</summary>
    Failed,

    /// <summary>The measurement is future-dated, or reports more free than total bytes.</summary>
    Invalid,

    /// <summary>
    ///     More than one volume is configured and the host could not tell which filesystem this one is on, so it cannot
    ///     be told apart from the others.
    /// </summary>
    IdentityUnknown,
}

/// <summary>
///     Why a volume is not <see cref="StorageVolumeStatus.Available" />. Stored and rendered as fixed text instead of an
///     exception message, which could contain a configured path.
/// </summary>
public enum StorageVolumeFailureCategory
{
    /// <summary>The volume could not be measured.</summary>
    MeasurementFailed,

    /// <summary>The volume reported that it is not ready.</summary>
    NotReady,

    /// <summary>The path is only on the root mount where the root cannot be the media volume, as in a container.</summary>
    NotMounted,

    /// <summary>The volume's identity is unknown while more than one volume is configured.</summary>
    IdentityUnknown,

    /// <summary>The measurement did not finish within the configured timeout.</summary>
    TimedOut,

    /// <summary>The measurement is too old for the library's freshness threshold.</summary>
    Stale,

    /// <summary>The measurement is future-dated, or reports more free than total bytes.</summary>
    Invalid,
}

/// <summary>
///     One configured volume's measurement within a set. <see cref="Identity" /> is opaque, used only to group volumes
///     within this set, and never persisted or shown.
/// </summary>
public sealed record StorageVolumeMeasurementEntry
{
    public required StorageVolumeName Name { get; init; }

    public required StorageVolumeStatus Status { get; init; }

    /// <summary>Why the volume is not available; null exactly when <see cref="Status" /> is available.</summary>
    public StorageVolumeFailureCategory? FailureCategory { get; init; }

    public long? FreeBytes { get; init; }

    public long? TotalBytes { get; init; }

    public DateTimeOffset? AsOfUtc { get; init; }

    public string? Identity { get; init; }
}

/// <summary>
///     Configured volumes that measured <see cref="StorageVolumeStatus.Available" /> on one identity in a measurement
///     set. The group's name is its member names, sorted and joined with <c> + </c>, and its figures are those of its
///     first member by name.
/// </summary>
public sealed record StorageVolumeGroup
{
    public required string Name { get; init; }

    /// <summary>The member volumes, ordered by name.</summary>
    public required IReadOnlyList<StorageVolumeName> Members { get; init; }

    public required long FreeBytes { get; init; }

    public required long TotalBytes { get; init; }

    public required DateTimeOffset AsOfUtc { get; init; }

    /// <summary>
    ///     True when another group in the same set reports exactly the same free and total bytes, which suggests the two
    ///     share one pool. A warning only: two identical disks can match legitimately.
    /// </summary>
    public bool IdenticalFiguresWarning { get; init; }
}

/// <summary>
///     One live measurement of every configured volume, with the volume groups formed from it. Staleness is not
///     decided here, because each library has its own freshness threshold. A set is never cached or persisted.
/// </summary>
public sealed record StorageVolumeMeasurementSet
{
    /// <summary>The separator between member names in a group name.</summary>
    public const string GroupNameSeparator = " + ";

    public StorageVolumeMeasurementSet(IEnumerable<StorageVolumeMeasurementEntry> volumes)
    {
        ArgumentNullException.ThrowIfNull(volumes);

        var list = volumes.ToList();

        if (list.Any(volume => volume is null))
            throw new ArgumentException("A volume measurement is missing.", nameof(volumes));

        if (list
                .GroupBy(volume => volume.Name)
                .Any(group => group.Count() > 1))
            throw new ArgumentException("A volume can be measured only once in a set.", nameof(volumes));

        if (list.Any(volume => (volume.Status == StorageVolumeStatus.Available) != (volume.FailureCategory is null)))
            throw new ArgumentException("Only a volume that is not available carries a failure category.",
                nameof(volumes));

        if (list.Any(volume => volume.Status == StorageVolumeStatus.Available &&
                               (volume.FreeBytes is not >= 0 ||
                                volume.TotalBytes is not >= 0 ||
                                volume.FreeBytes > volume.TotalBytes ||
                                volume.AsOfUtc is null)))
            throw new ArgumentException("An available volume needs valid figures and a measurement time.",
                nameof(volumes));

        Volumes = [.. list.OrderBy(volume => volume.Name)];
        Groups = BuildGroups(Volumes);
    }

    /// <summary>Every configured volume's measurement, ordered by name.</summary>
    public IReadOnlyList<StorageVolumeMeasurementEntry> Volumes { get; }

    /// <summary>The groups formed from the available volumes, ordered by name.</summary>
    public IReadOnlyList<StorageVolumeGroup> Groups { get; }

    public StorageVolumeMeasurementEntry? Find(StorageVolumeName name) =>
        Volumes.FirstOrDefault(volume => volume.Name == name);

    private static List<StorageVolumeGroup> BuildGroups(IReadOnlyList<StorageVolumeMeasurementEntry> volumes)
    {
        var available = volumes
            .Where(volume => volume.Status == StorageVolumeStatus.Available)
            .ToList();

        // With one configured volume, identity is not needed; with more, an available volume always has one, because
        // the measurement service turns a null identity into IdentityUnknown. A null identity here forms a group of its
        // own rather than merging with anything.
        var groups = available
            .GroupBy(volume => volume.Identity ?? "\0" + volume.Name.Value, StringComparer.Ordinal)
            .Select(group =>
            {
                var members = group
                    .OrderBy(volume => volume.Name)
                    .ToList();

                var first = members[0];

                return new StorageVolumeGroup
                {
                    Name = string.Join(GroupNameSeparator, members.Select(volume => volume.Name.Value)),
                    Members = [.. members.Select(volume => volume.Name)],
                    FreeBytes = first.FreeBytes!.Value,
                    TotalBytes = first.TotalBytes!.Value,
                    AsOfUtc = first.AsOfUtc!.Value,
                };
            })
            .OrderBy(group => group.Name, StringComparer.Ordinal)
            .ToList();

        return
        [
            .. groups.Select(group => group with
            {
                IdenticalFiguresWarning = groups.Any(other => !ReferenceEquals(other, group) &&
                                                              other.FreeBytes == group.FreeBytes &&
                                                              other.TotalBytes == group.TotalBytes),
            }),
        ];
    }
}
