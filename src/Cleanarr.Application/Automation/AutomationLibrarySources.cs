using Cleanarr.Application.Television;

namespace Cleanarr.Application.Automation;

/// <summary>The parts of a library's ranking policy automation reads.</summary>
internal sealed record AutomationRankingPolicy(
    int Version,
    long FreeSpaceBufferBytes,
    TimeSpan DataFreshnessThreshold,
    TimeSpan StorageMeasurementFreshnessThreshold);

/// <summary>One preview item, in preview order.</summary>
internal sealed record AutomationPreviewItem(
    IAutomationPlanKey Key,
    int ManagerId,
    int? TmdbId,
    int? TvdbId,
    string? Title,
    long ExpectedBytes,
    double Score);

/// <summary>
///     A library's preview as automation sees it: available with its items and its own measurement, or withheld with a
///     code-authored reason.
/// </summary>
internal sealed record AutomationPreview
{
    public bool IsAvailable { get; init; }

    /// <summary>Why the preview is withheld: the workflow's own code-authored text, never source text.</summary>
    public string? WithheldReason { get; init; }

    /// <summary>True when the preview's snapshots belong to another run than the pinned one.</summary>
    public bool RunMismatch { get; init; }

    public long? FreeBytes { get; init; }

    public long? TotalBytes { get; init; }

    public DateTimeOffset? AsOfUtc { get; init; }

    public IReadOnlyList<AutomationPreviewItem> Items { get; init; } = [];
}

/// <summary>
///     Everything the automation runner reads from one library. Movies and TV have separate implementations, so a run
///     never mixes their policies, runs, previews or measurements. Nothing here can send a DELETE: revalidation is the
///     shared revalidator, which only reads.
/// </summary>
internal interface IAutomationLibrarySource
{
    AutomationLibrary Library { get; }

    DeletionMediaKind MediaKind { get; }

    Task<AutomationPolicySettings> GetPolicyAsync(CancellationToken cancellationToken);

    Task<AutomationPolicySettings> SavePolicyAsync(AutomationPolicySettings policy, CancellationToken cancellationToken);

    Task<IReadOnlyList<AutomationPolicySettings>> GetPolicyHistoryAsync(int limit, CancellationToken cancellationToken);

    Task<AutomationRankingPolicy> GetRankingPolicyAsync(CancellationToken cancellationToken);

    /// <summary>The latest ranking run of any status, with its failures.</summary>
    Task<RankingRunRecord?> GetLatestRunAsync(CancellationToken cancellationToken);

    /// <summary>The latest completed ranking run, with its failures.</summary>
    Task<RankingRunRecord?> GetLatestCompletedRunAsync(CancellationToken cancellationToken);

    /// <summary>The library's single-path measurement. Callers must have refused volume mode first.</summary>
    Task<StorageMeasurement?> MeasureAsync(CancellationToken cancellationToken);

    /// <summary>The library's preview from the snapshots of <paramref name="rankingRunId" />.</summary>
    Task<AutomationPreview> PreviewAsync(Guid rankingRunId, CancellationToken cancellationToken);

    /// <summary>Runs the shared revalidator; completes only when the item could be deleted now.</summary>
    Task RevalidateAsync(AutomationPreviewItem item, DeletionAuditContext audit, CancellationToken cancellationToken);
}

internal sealed class MovieAutomationSource(
    IMovieAutomationPolicyStore policies,
    IScoringPolicyProvider rankingPolicies,
    IRankingRunStore runs,
    IRankingSnapshotStore snapshots,
    IStorageMeasurementProvider measurements,
    IStorageRecommendationWorkflow recommendations,
    IMovieDeletionRevalidator revalidator
) : IAutomationLibrarySource
{
    public AutomationLibrary Library => AutomationLibrary.Movies;

    public DeletionMediaKind MediaKind => DeletionMediaKind.Movie;

    public Task<AutomationPolicySettings> GetPolicyAsync(CancellationToken cancellationToken) =>
        policies.GetCurrentAsync(cancellationToken);

    public Task<AutomationPolicySettings> SavePolicyAsync(
        AutomationPolicySettings policy,
        CancellationToken cancellationToken) =>
        policies.SaveNewVersionAsync(policy, cancellationToken);

    public Task<IReadOnlyList<AutomationPolicySettings>> GetPolicyHistoryAsync(
        int limit,
        CancellationToken cancellationToken) =>
        policies.GetHistoryAsync(limit, cancellationToken);

    public async Task<AutomationRankingPolicy> GetRankingPolicyAsync(CancellationToken cancellationToken)
    {
        var policy = await rankingPolicies
            .GetCurrentAsync(cancellationToken)
            .ConfigureAwait(false);

        return new(policy.PolicyVersion,
            policy.FreeSpaceBufferBytes,
            policy.DataFreshnessThreshold,
            policy.StorageMeasurementFreshnessThreshold);
    }

    public Task<RankingRunRecord?> GetLatestRunAsync(CancellationToken cancellationToken) =>
        runs.GetLatestAsync(cancellationToken);

    public Task<RankingRunRecord?> GetLatestCompletedRunAsync(CancellationToken cancellationToken) =>
        runs.GetLatestCompletedAsync(cancellationToken);

    public Task<StorageMeasurement?> MeasureAsync(CancellationToken cancellationToken) =>
        measurements.GetCurrentAsync(cancellationToken);

    public async Task<AutomationPreview> PreviewAsync(Guid rankingRunId, CancellationToken cancellationToken)
    {
        var latest = await snapshots
            .GetLatestAsync(cancellationToken)
            .ConfigureAwait(false);

        if (latest.Any(snapshot => snapshot.RunId != rankingRunId))
            return new()
            {
                RunMismatch = true,
            };

        var outcome = await recommendations
            .RecommendAsync(latest, cancellationToken)
            .ConfigureAwait(false);

        if (outcome.MeasurementStatus != StorageMeasurementStatus.Available || outcome.Recommendations is not { } set)
            return new()
            {
                WithheldReason = outcome.WithheldReason ?? WithheldText(outcome.MeasurementStatus),
            };

        var titles = latest
            .GroupBy(snapshot => snapshot.Movie.TmdbId)
            .ToDictionary(group => group.Key, group => group.First().MovieTitle);

        return new()
        {
            IsAvailable = true,
            FreeBytes = set.CurrentFreeBytes,
            TotalBytes = set.StorageTotalBytes,
            AsOfUtc = set.StorageAsOfUtc,
            Items =
            [
                .. set.Items.Select(item => new AutomationPreviewItem(
                    new MoviePlanKey(item.Movie.RadarrId ?? 0, item.Movie.TmdbId),
                    item.Movie.RadarrId ?? 0,
                    item.Movie.TmdbId,
                    null,
                    titles.GetValueOrDefault(item.Movie.TmdbId),
                    item.ReclaimableBytes,
                    item.Score.TotalScore)),
            ],
        };
    }

    public Task RevalidateAsync(
        AutomationPreviewItem item,
        DeletionAuditContext audit,
        CancellationToken cancellationToken) =>
        revalidator.RevalidateAsync(item.ManagerId,
            item.TmdbId ?? throw new InvalidOperationException("A planned movie always has a TMDb ID."),
            audit,
            cancellationToken);

    private static string WithheldText(StorageMeasurementStatus status) =>
        status switch
        {
            StorageMeasurementStatus.Unavailable => "Movie storage is not configured or is unavailable.",
            StorageMeasurementStatus.Stale => "The movie storage measurement is stale.",
            StorageMeasurementStatus.Failed => "The movie storage volume could not be measured.",
            StorageMeasurementStatus.PerVolume => "Movie storage recommendations are shown per volume.",
            _ => "Movie recommendations are withheld.",
        };
}

internal sealed class TvAutomationSource(
    ITvAutomationPolicyStore policies,
    ITvPolicyStore rankingPolicies,
    ITvRankingStore rankings,
    ITvStorageMeasurementProvider measurements,
    ITvStorageRecommendationWorkflow recommendations,
    ISeriesDeletionRevalidator revalidator
) : IAutomationLibrarySource
{
    public AutomationLibrary Library => AutomationLibrary.Television;

    public DeletionMediaKind MediaKind => DeletionMediaKind.Series;

    public Task<AutomationPolicySettings> GetPolicyAsync(CancellationToken cancellationToken) =>
        policies.GetCurrentAsync(cancellationToken);

    public Task<AutomationPolicySettings> SavePolicyAsync(
        AutomationPolicySettings policy,
        CancellationToken cancellationToken) =>
        policies.SaveNewVersionAsync(policy, cancellationToken);

    public Task<IReadOnlyList<AutomationPolicySettings>> GetPolicyHistoryAsync(
        int limit,
        CancellationToken cancellationToken) =>
        policies.GetHistoryAsync(limit, cancellationToken);

    public async Task<AutomationRankingPolicy> GetRankingPolicyAsync(CancellationToken cancellationToken)
    {
        var policy = await rankingPolicies
            .GetCurrentAsync(cancellationToken)
            .ConfigureAwait(false);

        return new(policy.PolicyVersion,
            policy.FreeSpaceBufferBytes,
            policy.DataFreshnessThreshold,
            policy.StorageMeasurementFreshnessThreshold);
    }

    public Task<RankingRunRecord?> GetLatestRunAsync(CancellationToken cancellationToken) =>
        rankings.GetLatestRunAsync(cancellationToken);

    public Task<RankingRunRecord?> GetLatestCompletedRunAsync(CancellationToken cancellationToken) =>
        rankings.GetLatestCompletedRunAsync(cancellationToken);

    public Task<StorageMeasurement?> MeasureAsync(CancellationToken cancellationToken) =>
        measurements.GetCurrentAsync(cancellationToken);

    public async Task<AutomationPreview> PreviewAsync(Guid rankingRunId, CancellationToken cancellationToken)
    {
        var snapshots = await rankings
            .GetSnapshotsAsync(rankingRunId, cancellationToken)
            .ConfigureAwait(false);

        var policy = await rankingPolicies
            .GetCurrentAsync(cancellationToken)
            .ConfigureAwait(false);

        // The legacy overload: volume mode was refused before any preview is read.
        var preview = await recommendations
            .RecommendAsync(snapshots, policy, cancellationToken)
            .ConfigureAwait(false);

        if (!preview.IsAvailable || preview.IsPerVolume)
            return new()
            {
                WithheldReason = preview.UnavailableReason ?? "TV recommendations are withheld.",
            };

        return new()
        {
            IsAvailable = true,
            FreeBytes = preview.CurrentFreeBytes,
            TotalBytes = preview.StorageTotalBytes,
            AsOfUtc = preview.StorageAsOfUtc,
            Items =
            [
                .. preview.Items.Select(item => new AutomationPreviewItem(
                    new SeriesPlanKey(item.SonarrId, item.TvdbId, item.TmdbId),
                    item.SonarrId,
                    item.TmdbId,
                    item.TvdbId,
                    item.Title,
                    item.StoredBytes,
                    item.TotalScore ?? 0)),
            ],
        };
    }

    public Task RevalidateAsync(
        AutomationPreviewItem item,
        DeletionAuditContext audit,
        CancellationToken cancellationToken) =>
        revalidator.RevalidateAsync(item.ManagerId, item.TvdbId, item.TmdbId, audit, cancellationToken);
}
