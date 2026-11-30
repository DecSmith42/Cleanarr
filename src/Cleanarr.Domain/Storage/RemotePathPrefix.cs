namespace Cleanarr.Domain.Storage;

/// <summary>
///     A path prefix in Radarr's or Sonarr's own view of the filesystem. Cleanarr never turns it into a local path: it
///     only decides, by whole segments, which item paths lie under it. The prefix's spelling decides its style: a drive
///     letter or a leading <c>\\</c> is Windows style (either separator, case-insensitive), and a leading <c>/</c> is POSIX
///     style (case-sensitive). <c>/</c> alone matches every POSIX path. An item path of the other style never matches.
/// </summary>
public sealed class RemotePathPrefix
{
    private readonly StoragePathText _path;

    private RemotePathPrefix(StoragePathText path) =>
        _path = path;

    public StoragePathStyle Style => _path.Style;

    /// <summary>How many normalized segments the prefix has. The longest matching prefix wins.</summary>
    public int SegmentCount => _path.Segments.Count;

    /// <summary>
    ///     The normalized spelling used to detect duplicates and to build the layout fingerprint. It is configuration
    ///     text, so it must never be written into a message, a log, or the database.
    /// </summary>
    public string Canonical => _path.Canonical;

    /// <summary>
    ///     Parses an absolute prefix. Returns false for an empty or relative value, or one with a <c>.</c> or
    ///     <c>..</c> segment, a NUL, or a control character.
    /// </summary>
    public static bool TryParse(string? value, out RemotePathPrefix? prefix)
    {
        prefix = StoragePathText.TryParse(value, out var path)
            ? new RemotePathPrefix(path!)
            : null;

        return prefix is not null;
    }

    /// <summary>
    ///     Whether <paramref name="itemPath" /> is this prefix or lies under it. An invalid item path is never contained.
    /// </summary>
    public bool Contains(string? itemPath) =>
        StoragePathText.TryParse(itemPath, out var item) && _path.Contains(item!);

    internal bool Contains(StoragePathText item) =>
        _path.Contains(item);

    /// <summary>Deliberately not the path, so the prefix never leaks into a message through interpolation.</summary>
    public override string ToString() =>
        $"{nameof(RemotePathPrefix)}({Style}, {SegmentCount} segments)";
}
