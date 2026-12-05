using Cleanarr.Application.Television;

namespace Cleanarr.Application.Storage;

/// <summary>
///     Serves the read-only <c>/storage</c> page (design 07 sections 8.9 and 11). It has no destructive member: deletion
///     stays on the ranking pages.
/// </summary>
public interface IStorageOverviewService
{
    /// <summary>
    ///     In volume mode, takes one measurement set and builds one row per volume group and per volume that formed no
    ///     group, with each library's preview for it and, only when both previews are available for that group in that
    ///     set, the combined projection. In legacy mode, returns each library's single preview and never measures volumes.
    /// </summary>
    Task<StorageOverview> GetAsync(CancellationToken cancellationToken = default);
}

/// <summary>The storage overview: one library pair in legacy mode, or one row per group in volume mode.</summary>
public sealed record StorageOverview
{
    /// <summary>True when storage volumes are configured, so <see cref="Rows" /> holds the per-group rows.</summary>
    public required bool IsVolumeMode { get; init; }

    /// <summary>One row per volume group and per volume that formed no group, ordered by name; empty in legacy mode.</summary>
    public IReadOnlyList<StorageOverviewRow> Rows { get; init; } = [];

    /// <summary>The movie library's single preview in legacy mode; null in volume mode.</summary>
    public StorageOverviewPreview? LegacyMovie { get; init; }

    /// <summary>The TV library's single preview in legacy mode; null in volume mode.</summary>
    public StorageOverviewPreview? LegacyTv { get; init; }
}

/// <summary>
///     One volume group, or one configured volume that formed no group because it is not available, with both libraries'
///     previews for it. Free and total come from the one measurement set both previews used.
/// </summary>
public sealed record StorageOverviewRow
{
    /// <summary>The group name, or the volume name for a volume that formed no group.</summary>
    public required string GroupName { get; init; }

    /// <summary>The member volumes, ordered by name.</summary>
    public required IReadOnlyList<StorageVolumeName> Members { get; init; }

    /// <summary>The measurement status in the set. Each library may still withhold an available group as stale.</summary>
    public required StorageVolumeStatus Status { get; init; }

    /// <summary>Why the volume is not available in the set; null exactly when <see cref="Status" /> is available.</summary>
    public StorageVolumeFailureCategory? FailureCategory { get; init; }

    public long? FreeBytes { get; init; }

    public long? TotalBytes { get; init; }

    public DateTimeOffset? AsOfUtc { get; init; }

    /// <summary>True when another group reports exactly the same free and total bytes.</summary>
    public bool IdenticalFiguresWarning { get; init; }

    public required StorageOverviewPreview Movie { get; init; }

    public required StorageOverviewPreview Tv { get; init; }

    /// <summary>
    ///     Free bytes plus the movie reclaim plus the TV reclaim: present only when both previews are available for this
    ///     group in this set, and null otherwise. A projection, not a recommendation.
    /// </summary>
    public long? CombinedFreeBytes { get; init; }

    /// <summary>Why there is no combined figure; null exactly when <see cref="CombinedFreeBytes" /> is present.</summary>
    public string? NotCombinedReason { get; init; }
}

/// <summary>Whether a library has a preview for a group.</summary>
public enum StorageOverviewPreviewState
{
    /// <summary>The library maps nothing to the group's volumes, so it has nothing there.</summary>
    NotMapped,

    /// <summary>The library's preview for the group is available.</summary>
    Available,

    /// <summary>The library's preview for the group is withheld, for <see cref="StorageOverviewPreview.WithheldReason" />.</summary>
    Withheld,
}

/// <summary>One library's preview for one group, or for the library's single path in legacy mode.</summary>
public sealed record StorageOverviewPreview
{
    public required StorageOverviewPreviewState State { get; init; }

    /// <summary>Why the preview is withheld; set exactly when <see cref="State" /> is withheld. Fixed text, never a path.</summary>
    public string? WithheldReason { get; init; }

    /// <summary>The selected items' reclaimable bytes; zero unless available.</summary>
    public long ReclaimBytes { get; init; }

    /// <summary>The number of selected items; zero unless available.</summary>
    public int ItemCount { get; init; }

    /// <summary>The library's free-space buffer; zero unless available.</summary>
    public long BufferBytes { get; init; }

    /// <summary>Whether the selection restores the library's buffer on its own; false unless available.</summary>
    public bool MeetsBuffer { get; init; }

    /// <summary>The free bytes the preview started from; legacy mode only, where each library has its own path.</summary>
    public long? FreeBytes { get; init; }

    /// <summary>The total bytes of the preview's measurement; legacy mode only.</summary>
    public long? TotalBytes { get; init; }

    public static StorageOverviewPreview NotMapped { get; } = new()
    {
        State = StorageOverviewPreviewState.NotMapped,
    };

    public static StorageOverviewPreview Withheld(string reason) =>
        new()
        {
            State = StorageOverviewPreviewState.Withheld,
            WithheldReason = !string.IsNullOrWhiteSpace(reason)
                ? reason
                : throw new ArgumentException("A withheld preview needs a reason.", nameof(reason)),
        };
}

/// <summary>The fixed texts of the storage overview. None names a path, a title, or an exception message.</summary>
public static class StorageOverviewText
{
    public const string NotConfigured = "Per-volume planning is not configured.";

    public const string Projection =
        "Each preview on its own aims to restore its library's buffer. Applying both frees the combined amount on this " +
        "volume. This is a projection, not a recommendation.";

    public const string NoLibraryMapped = "No library maps to this volume.";
    public const string OneLibraryMapped = "Only one library maps to this volume.";
    public const string MovieWithheld = "The movie preview is withheld.";
    public const string TvWithheld = "The TV preview is withheld.";
    public const string VolumeWithheld = "The volume is withheld.";

    public const string NoMovieRanking = "No movie ranking is available.";
    public const string NoTvRanking = "No completed TV ranking is available.";
    public const string NoMoviePreview = "No movie preview is available for this volume.";
    public const string NoTvPreview = "No TV preview is available for this volume.";

    public const string MovieUnavailable =
        "Storage measurements are unavailable, so cleanup recommendations cannot be produced.";

    public const string MovieStale =
        "The current storage measurement is stale (older than the configured freshness threshold), so recommendations " +
        "are withheld until a fresh measurement is available.";

    public const string MovieFailed = "The storage volume could not be measured, so cleanup recommendations are withheld.";
}

/// <summary>
///     Builds the storage overview from one measurement set, the latest movie snapshots, and the latest completed TV
///     run, through each library's own recommendation workflow, so every withholding rule of the ranking pages applies.
///     Movie and TV selections are never merged: the combined figure is the set's free bytes counted once, plus each
///     available preview's reclaim, for the same group only.
/// </summary>
public sealed class StorageOverviewService(
    StorageLayout layout,
    IStorageVolumeMeasurementService volumeMeasurements,
    IRankingSnapshotStore movieSnapshots,
    IStorageRecommendationWorkflow movieRecommendations,
    ITvRankingStore tvRankings,
    ITvPolicyStore tvPolicies,
    ITvStorageRecommendationWorkflow tvRecommendations
) : IStorageOverviewService
{
    public async Task<StorageOverview> GetAsync(CancellationToken cancellationToken = default)
    {
        // Volume mode measures once, and both workflows read that one set, so the free figure is counted once.
        var set = layout.IsLegacy
            ? null
            : await volumeMeasurements
                .MeasureAsync(cancellationToken)
                .ConfigureAwait(false);

        // Sequential, not concurrent: both workflows share the scope's database context.
        var snapshots = await movieSnapshots
            .GetLatestAsync(cancellationToken)
            .ConfigureAwait(false);

        var movie = set is null
            ? await movieRecommendations
                .RecommendAsync(snapshots, cancellationToken)
                .ConfigureAwait(false)
            : await movieRecommendations
                .RecommendAsync(snapshots, set, cancellationToken)
                .ConfigureAwait(false);

        var tv = await RecommendTvAsync(set, cancellationToken)
            .ConfigureAwait(false);

        if (set is null)
            return new()
            {
                IsVolumeMode = false,
                LegacyMovie = LegacyMoviePreview(movie),
                LegacyTv = LegacyTvPreview(tv),
            };

        return new()
        {
            IsVolumeMode = true,
            Rows = BuildRows(layout, set, movie, snapshots.Count == 0, tv),
        };
    }

    /// <summary>
    ///     Joins both libraries' outcomes per group of <paramref name="set" />. A library maps a group when one of its
    ///     mappings targets a member, decided from the layout and never from a missing entry, so a mapped group with no
    ///     entry is withheld rather than shown as unmapped.
    /// </summary>
    internal static IReadOnlyList<StorageOverviewRow> BuildRows(
        StorageLayout layout,
        StorageVolumeMeasurementSet set,
        StorageRecommendationOutcome movie,
        bool noMovieSnapshots,
        TvStorageRecommendation tv)
    {
        var radarr = layout
            .VolumesFor(StorageSource.Radarr)
            .ToHashSet();

        var sonarr = layout
            .VolumesFor(StorageSource.Sonarr)
            .ToHashSet();

        var rows = set
            .Groups
            .Select(group => (group.Name, group.Members, Status: StorageVolumeStatus.Available,
                FailureCategory: (StorageVolumeFailureCategory?)null, FreeBytes: (long?)group.FreeBytes,
                TotalBytes: (long?)group.TotalBytes, AsOfUtc: (DateTimeOffset?)group.AsOfUtc,
                group.IdenticalFiguresWarning))
            .Concat(set
                .Volumes
                .Where(volume => volume.Status != StorageVolumeStatus.Available)
                .Select(volume => (Name: volume.Name.Value, Members: (IReadOnlyList<StorageVolumeName>)[volume.Name],
                    volume.Status, volume.FailureCategory, volume.FreeBytes, volume.TotalBytes, volume.AsOfUtc,
                    IdenticalFiguresWarning: false)))
            .OrderBy(row => row.Name, StringComparer.Ordinal);

        var result = new List<StorageOverviewRow>();

        foreach (var row in rows)
        {
            var moviePreview = row.Members.Any(radarr.Contains)
                ? MoviePreview(movie, row.Name, noMovieSnapshots)
                : StorageOverviewPreview.NotMapped;

            var tvPreview = row.Members.Any(sonarr.Contains)
                ? TvPreview(tv, row.Name)
                : StorageOverviewPreview.NotMapped;

            var (combined, reason) = Combine(row.FreeBytes, moviePreview, tvPreview);

            result.Add(new()
            {
                GroupName = row.Name,
                Members = row.Members,
                Status = row.Status,
                FailureCategory = row.FailureCategory,
                FreeBytes = row.FreeBytes,
                TotalBytes = row.TotalBytes,
                AsOfUtc = row.AsOfUtc,
                IdenticalFiguresWarning = row.IdenticalFiguresWarning,
                Movie = moviePreview,
                Tv = tvPreview,
                CombinedFreeBytes = combined,
                NotCombinedReason = reason,
            });
        }

        return result;
    }

    private static (long? Combined, string? Reason) Combine(
        long? freeBytes,
        StorageOverviewPreview movie,
        StorageOverviewPreview tv)
    {
        if (movie.State == StorageOverviewPreviewState.NotMapped && tv.State == StorageOverviewPreviewState.NotMapped)
            return (null, StorageOverviewText.NoLibraryMapped);

        if (movie.State == StorageOverviewPreviewState.NotMapped || tv.State == StorageOverviewPreviewState.NotMapped)
            return (null, StorageOverviewText.OneLibraryMapped);

        if (movie.State != StorageOverviewPreviewState.Available)
            return (null, StorageOverviewText.MovieWithheld);

        if (tv.State != StorageOverviewPreviewState.Available)
            return (null, StorageOverviewText.TvWithheld);

        // Both previews are available only for an available group, which always has free bytes.
        if (freeBytes is not { } free)
            return (null, StorageOverviewText.VolumeWithheld);

        return (StorageVolumeRunRecords.AddSaturating(StorageVolumeRunRecords.AddSaturating(free, movie.ReclaimBytes),
            tv.ReclaimBytes), null);
    }

    private static StorageOverviewPreview MoviePreview(
        StorageRecommendationOutcome outcome,
        string groupName,
        bool noSnapshots)
    {
        if (outcome.MeasurementStatus != StorageMeasurementStatus.PerVolume)
            return StorageOverviewPreview.Withheld(MovieLibraryReason(outcome));

        var group = outcome.Volumes.FirstOrDefault(volume => volume.GroupName == groupName);

        if (group is null)
            return StorageOverviewPreview.Withheld(noSnapshots
                ? StorageOverviewText.NoMovieRanking
                : StorageOverviewText.NoMoviePreview);

        return group is { Status: StorageVolumeStatus.Available, Set: { } recommendations }
            ? FromMovieSet(recommendations)
            : StorageOverviewPreview.Withheld(StorageVolumeDisplay.WithheldMessage(group.Status, group.FailureCategory));
    }

    private static StorageOverviewPreview TvPreview(TvStorageRecommendation recommendation, string groupName)
    {
        if (!recommendation.IsPerVolume)
            return StorageOverviewPreview.Withheld(recommendation.UnavailableReason ?? StorageOverviewText.NoTvPreview);

        var group = recommendation.Volumes.FirstOrDefault(volume => volume.GroupName == groupName);

        if (group is null)
            return StorageOverviewPreview.Withheld(StorageOverviewText.NoTvPreview);

        return group.Status == StorageVolumeStatus.Available
            ? new()
            {
                State = StorageOverviewPreviewState.Available,
                ReclaimBytes = group.TotalReclaimedBytes,
                ItemCount = group.Items.Count,
                BufferBytes = group.TargetFreeBytes,
                MeetsBuffer = group.TargetSatisfied,
            }
            : StorageOverviewPreview.Withheld(StorageVolumeDisplay.WithheldMessage(group.Status, group.FailureCategory));
    }

    private static StorageOverviewPreview LegacyMoviePreview(StorageRecommendationOutcome outcome) =>
        outcome is { MeasurementStatus: StorageMeasurementStatus.Available, Recommendations: { } recommendations }
            ? FromMovieSet(recommendations) with
            {
                FreeBytes = recommendations.CurrentFreeBytes,
                TotalBytes = recommendations.StorageTotalBytes,
            }
            : StorageOverviewPreview.Withheld(MovieLibraryReason(outcome));

    private static StorageOverviewPreview LegacyTvPreview(TvStorageRecommendation recommendation) =>
        recommendation.IsAvailable
            ? new()
            {
                State = StorageOverviewPreviewState.Available,
                ReclaimBytes = recommendation.TotalReclaimedBytes,
                ItemCount = recommendation.Items.Count,
                BufferBytes = recommendation.TargetFreeBytes,
                MeetsBuffer = recommendation.TargetSatisfied,
                FreeBytes = recommendation.CurrentFreeBytes,
                TotalBytes = recommendation.StorageTotalBytes,
            }
            : StorageOverviewPreview.Withheld(recommendation.UnavailableReason ?? StorageOverviewText.NoTvPreview);

    private static StorageOverviewPreview FromMovieSet(StorageRecommendationSet recommendations) =>
        new()
        {
            State = StorageOverviewPreviewState.Available,
            ReclaimBytes = recommendations.Items.Count == 0
                ? 0
                : recommendations.Items[^1].CumulativeReclaimedBytes,
            ItemCount = recommendations.Items.Count,
            BufferBytes = recommendations.FreeSpaceBufferBytes,
            MeetsBuffer = recommendations.MeetsBuffer,
        };

    private static string MovieLibraryReason(StorageRecommendationOutcome outcome) =>
        outcome.WithheldReason ??
        outcome.MeasurementStatus switch
        {
            StorageMeasurementStatus.Stale => StorageOverviewText.MovieStale,
            StorageMeasurementStatus.Failed => StorageOverviewText.MovieFailed,
            _ => StorageOverviewText.MovieUnavailable,
        };

    // Mirrors the TV ranking query: the latest completed run, its snapshots and, in volume mode, its own allocations.
    private async Task<TvStorageRecommendation> RecommendTvAsync(
        StorageVolumeMeasurementSet? set,
        CancellationToken cancellationToken)
    {
        var completed = await tvRankings
            .GetLatestCompletedRunAsync(cancellationToken)
            .ConfigureAwait(false);

        if (completed is null)
            return new()
            {
                UnavailableReason = StorageOverviewText.NoTvRanking,
            };

        var snapshots = await tvRankings
            .GetSnapshotsAsync(completed.RunId, cancellationToken)
            .ConfigureAwait(false);

        var policy = await tvPolicies
            .GetCurrentAsync(cancellationToken)
            .ConfigureAwait(false);

        if (set is null)
            return await tvRecommendations
                .RecommendAsync(snapshots, policy, cancellationToken)
                .ConfigureAwait(false);

        var allocations = await tvRankings
            .GetAllocationsAsync(completed.RunId, cancellationToken)
            .ConfigureAwait(false);

        return await tvRecommendations
            .RecommendAsync(snapshots,
                policy,
                new TvStorageRunContext(completed.StorageLayoutFingerprint, allocations),
                set,
                cancellationToken)
            .ConfigureAwait(false);
    }
}
