namespace Cleanarr.Domain.Storage;

/// <summary>The application whose own paths a mapping's prefix is written in.</summary>
public enum StorageSource
{
    Radarr,
    Sonarr,
}

/// <summary>
///     Maps a Radarr or Sonarr path prefix straight to a named volume. Several prefixes may map to one volume, which is
///     how the owner groups a pooled filesystem. A mapping applies only to items from its own source.
/// </summary>
public sealed record StoragePathMapping(StorageSource Source, RemotePathPrefix RemotePath, StorageVolumeName Volume)
{
    public RemotePathPrefix RemotePath { get; } = RemotePath ?? throw new ArgumentNullException(nameof(RemotePath));

    public StorageVolumeName Volume { get; } = Volume ?? throw new ArgumentNullException(nameof(Volume));
}

/// <summary>
///     One configured volume: its label and the directory Cleanarr measures for it. The path is configuration text and
///     must never be written into a message, a log, or the database.
/// </summary>
public sealed record StorageVolume
{
    public StorageVolume(StorageVolumeName name, string path)
    {
        Name = name ?? throw new ArgumentNullException(nameof(name));

        if (!StoragePathText.TryParse(path, out var parsed))
            throw new ArgumentException("A storage volume path must be an absolute directory path.", nameof(path));

        Path = path;
        CanonicalPath = parsed!.Canonical;
    }

    public StorageVolumeName Name { get; }

    /// <summary>The directory as configured, which is what gets measured.</summary>
    public string Path { get; }

    /// <summary>The normalized spelling used to detect duplicates and to build the layout fingerprint.</summary>
    public string CanonicalPath { get; }

    /// <summary>Deliberately not the path, so it never leaks into a message through interpolation.</summary>
    public override string ToString() =>
        $"{nameof(StorageVolume)}({Name})";
}
