namespace Cleanarr.Application.Storage;

/// <summary>
///     Where Radarr or Sonarr reports an item's files, in that app's own filesystem view: the movie or series folder,
///     and every reported file path (null where the source omitted one). It is kept beside the scoring input, never
///     inside it, so scoring never sees a path. It exists only during a ranking run, to decide the item's volume, and
///     is never persisted, logged, or written into failure text; <see cref="ToString" /> therefore prints no path.
/// </summary>
public sealed record ArrStorageLocation(string? FolderPath, IReadOnlyList<string?> FilePaths)
{
    /// <summary>A location with no folder and no files, which allocates as <c>storage-path-missing</c>.</summary>
    public static ArrStorageLocation Missing { get; } = new(null, []);

    /// <summary>Allocates this location onto <paramref name="layout" /> for <paramref name="source" />.</summary>
    public StorageAllocation Allocate(StorageLayout layout, StorageSource source) =>
        StoragePathAllocator.Allocate(layout, source, FolderPath, FilePaths);

    /// <summary>Prints no path, so a record that holds a location can be formatted without leaking one.</summary>
    public override string ToString() =>
        $"{nameof(ArrStorageLocation)} {{ FileCount = {FilePaths.Count} }}";
}
