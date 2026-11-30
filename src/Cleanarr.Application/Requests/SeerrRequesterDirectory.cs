namespace Cleanarr.Application.Requests;

/// <summary>Which library a requester directory entry belongs to. Movies and TV never share keys.</summary>
public enum SeerrRequestLibrary
{
    Movies,
    Tv,
}

/// <summary>
///     The requester of an item's latest counted Seerr request. Both values are user activity data: they never go in a
///     log, telemetry, finding, refusal reason, failure message or persisted text other than the snapshot's opaque ID.
/// </summary>
/// <param name="Id">The Seerr user ID, or null when Seerr did not supply one.</param>
/// <param name="DisplayName">The display name, or null when it was blank or email-shaped.</param>
public sealed record SeerrRequester(int? Id, string? DisplayName);

/// <summary>
///     One item's request details for the ranking page, held in memory only (design 03 §9.2).
/// </summary>
/// <param name="Library">The library the item belongs to.</param>
/// <param name="StableKey">The TMDb movie ID for a movie, or the Sonarr series ID for a series.</param>
/// <param name="LatestRequestedUtc">The latest counted request's time.</param>
/// <param name="RequestCount">The number of counted requests.</param>
/// <param name="RequesterDisplayName">The latest requester's usable display name, or null.</param>
/// <param name="RequesterId">The latest requester's Seerr user ID, or null.</param>
public sealed record SeerrRequestDisplay(
    SeerrRequestLibrary Library,
    int StableKey,
    DateTimeOffset LatestRequestedUtc,
    int RequestCount,
    string? RequesterDisplayName,
    int? RequesterId
);

/// <summary>
///     The in-memory map from each library's latest completed ranking run to its items' requester details. Requester
///     names are never persisted, so the map is empty after a restart until the next run completes.
/// </summary>
public interface ISeerrRequesterDirectory
{
    /// <summary>Replaces the library's whole map with the entries of the run that just completed.</summary>
    void Replace(SeerrRequestLibrary library, Guid runId, IEnumerable<SeerrRequestDisplay> entries);

    /// <summary>
    ///     The entry for <paramref name="stableKey" />, only when the directory holds <paramref name="runId" /> for the
    ///     library, so a newer or failed run never shows a mismatched requester.
    /// </summary>
    SeerrRequestDisplay? Find(SeerrRequestLibrary library, Guid runId, int stableKey);
}

/// <summary>Default <see cref="ISeerrRequesterDirectory" />, a thread-safe singleton.</summary>
public sealed class SeerrRequesterDirectory : ISeerrRequesterDirectory
{
    private readonly ConcurrentDictionary<SeerrRequestLibrary, Entry> _entries = new();

    public void Replace(SeerrRequestLibrary library, Guid runId, IEnumerable<SeerrRequestDisplay> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);

        var map = new Dictionary<int, SeerrRequestDisplay>();

        foreach (var entry in entries)
        {
            if (entry.Library != library)
                throw new ArgumentException("Every entry must belong to the library being replaced.", nameof(entries));

            map[entry.StableKey] = entry;
        }

        _entries[library] = new(runId, map);
    }

    public SeerrRequestDisplay? Find(SeerrRequestLibrary library, Guid runId, int stableKey) =>
        _entries.TryGetValue(library, out var entry) && entry.RunId == runId
            ? entry.Items.GetValueOrDefault(stableKey)
            : null;

    private sealed record Entry(Guid RunId, IReadOnlyDictionary<int, SeerrRequestDisplay> Items);
}
