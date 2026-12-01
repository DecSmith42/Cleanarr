using Cleanarr.Application.DependencyInjection;
using Cleanarr.Domain.Television;

namespace Cleanarr.Application.Television;

public sealed record TvGatheringResult(
    IReadOnlyList<SeriesScoringInput> Inputs,
    IReadOnlyList<RankingRunSourceFailure> Failures
)
{
    /// <summary>
    ///     The requester of each series' latest counted Seerr request, keyed by Sonarr ID. It is kept beside the inputs
    ///     so no evaluator ever sees it. User activity data: never log it or put it in a message.
    /// </summary>
    public IReadOnlyDictionary<int, SeerrRequester> Requesters { get; init; } =
        new Dictionary<int, SeerrRequester>();

    /// <summary>
    ///     Where Sonarr reports each series' files, keyed by Sonarr ID. Kept beside the inputs so the evaluator never
    ///     sees a path; used only to allocate series to storage volumes in volume mode. Never log it.
    /// </summary>
    public IReadOnlyDictionary<int, ArrStorageLocation> StorageLocations { get; init; } =
        new Dictionary<int, ArrStorageLocation>();

    /// <summary>
    ///     Season watch activity, keyed by Sonarr ID; empty while season candidates are off. Its findings are
    ///     season-only and never join a series input's source findings.
    /// </summary>
    public IReadOnlyDictionary<int, TvSeasonWatch> SeasonWatch { get; init; } =
        new Dictionary<int, TvSeasonWatch>();
}

public interface ITvRankingInputGatherer
{
    Task<TvGatheringResult> GatherAsync(
        SeriesPolicy policy,
        DateTimeOffset now,
        CancellationToken cancellationToken = default);
}

public sealed class TvRankingInputGatherer(
    ISonarrInventoryProvider inventory,
    ITvMetadataProvider metadata,
    ITvWatchAggregator watch,
    ITvRankingProgressReporter progress,
    CleanarrApplicationOptions options,
    ISeerrRequestHistoryProvider requests
) : ITvRankingInputGatherer
{
    public async Task<TvGatheringResult> GatherAsync(
        SeriesPolicy policy,
        DateTimeOffset now,
        CancellationToken cancellationToken = default)
    {
        progress.Report(TvRankingProgressPhase.GatheringInventory, "Gathering Sonarr inventory");

        var catalog = await inventory
            .GetSeriesAsync(cancellationToken)
            .ConfigureAwait(false);

        List<SeriesScoringInput> inputs = [];
        List<RankingRunSourceFailure> failures = [];
        Dictionary<int, ArrStorageLocation> storageLocations = [];

        foreach (var series in catalog)
        {
            cancellationToken.ThrowIfCancellationRequested();

            progress.Report(TvRankingProgressPhase.GatheringInventory,
                "Gathering whole-series files",
                inputs.Count + 1,
                catalog.Count);

            var (input, storageLocation) = await inventory
                .GetInputAsync(series, now, cancellationToken)
                .ConfigureAwait(false);

            storageLocations[input.Identity.SonarrId] = storageLocation;

            if (!input.InventoryComplete)
                failures.Add(Failure("Sonarr", "An episode/file inventory is unavailable or inconsistent.", now));

            try
            {
                progress.Report(TvRankingProgressPhase.EnrichingMetadata,
                    "Enriching TMDb TV metadata",
                    inputs.Count + 1,
                    catalog.Count);

                var data = await metadata
                    .GetAsync(input.Identity, policy.DataFreshnessThreshold, now, cancellationToken)
                    .ConfigureAwait(false);

                input = TvInputEnrichment.WithMetadata(input, data);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex) when (TvSourceFailure.IsExpected(ex))
            {
                input = TvInputEnrichment.WithMetadataUnavailable(input);

                failures.Add(Failure("TMDb", "TV metadata or stable identity verification failed for a series.", now));
            }

            inputs.Add(input);
        }

        var ambiguousIds = inputs
            .Where(s => s.Identity.TmdbId is > 0)
            .GroupBy(s => s.Identity.TmdbId)
            .Where(g => g.Count() > 1)
            .SelectMany(g => g.Select(s => s.Identity.SonarrId))
            .ToHashSet();

        ambiguousIds.UnionWith(inputs
            .Where(s => s.Identity.TvdbId is > 0)
            .GroupBy(s => s.Identity.TvdbId)
            .Where(g => g.Count() > 1)
            .SelectMany(g => g.Select(s => s.Identity.SonarrId)));

        inputs = inputs
            .Select(s => ambiguousIds.Contains(s.Identity.SonarrId)
                ? TvInputEnrichment.AsAmbiguous(s)
                : s)
            .ToList();

        // After the ambiguity pass, so every resolved TMDb TV identity takes part in correlation.
        var requesters = new Dictionary<int, SeerrRequester>();

        inputs = await ApplyRequestsAsync(inputs, policy, now, failures, requesters, cancellationToken)
            .ConfigureAwait(false);

        progress.Report(TvRankingProgressPhase.GatheringWatchActivity,
            "Gathering and correlating episode watch activity");

        var activity = await watch
            .GatherAsync(inputs, policy, now, cancellationToken)
            .ConfigureAwait(false);

        failures.AddRange(activity.Failures);

        var gathered = inputs.Select(input => input with
        {
            Watch = activity.Aggregates.GetValueOrDefault(input.Identity.SonarrId),
            SourceFindings = activity.Findings.TryGetValue(input.Identity.SonarrId, out var findings)
                ? input
                    .SourceFindings
                    .Concat(findings)
                    .ToArray()
                : input.SourceFindings,
        });

        // Correlate the complete catalog before applying a development-only output limit.
        if (options.TvDebugItemLimit is { } limit)
            gathered = gathered.Take(limit);

        return new(gathered.ToArray(),
            failures
                .DistinctBy(f => (f.Source, f.ErrorMessage))
                .ToArray())
        {
            Requesters = requesters,
            StorageLocations = storageLocations,
            SeasonWatch = activity.Seasons,
        };
    }

    /// <summary>
    ///     Reads the full Seerr history once and correlates it with the whole catalog. Unavailable history, or an
    ///     unverifiable series, leaves <see cref="SeriesScoringInput.Requests" /> null, which the evaluator turns into
    ///     <c>requests-unavailable</c> only while the request rule is on. A read failure is <c>Blocking</c> only while
    ///     the rule is on (README X3); the conflict count is <c>Informational</c>, because each series it counts
    ///     already carries the explicit <c>requests-identity-conflict</c> finding.
    /// </summary>
    private async Task<List<SeriesScoringInput>> ApplyRequestsAsync(
        List<SeriesScoringInput> inputs,
        SeriesPolicy policy,
        DateTimeOffset now,
        List<RankingRunSourceFailure> failures,
        Dictionary<int, SeerrRequester> requesters,
        CancellationToken cancellationToken)
    {
        if (!requests.IsConfigured)
        {
            if (policy.ProtectRecentlyRequestedSeries)
                failures.Add(SeerrRequestFailures.NotConfigured(now));

            return inputs;
        }

        SeerrRequestHistory history;

        try
        {
            history = await requests
                .GetHistoryAsync(null, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            failures.Add(SeerrRequestFailures.ReadFailed(ex,
                policy.ProtectRecentlyRequestedSeries
                    ? SourceFailureSeverity.Blocking
                    : SourceFailureSeverity.Informational,
                now));

            return inputs;
        }

        var matches = MediaRequestIndex
            .Build(history, RequestCountingOptions.Default, now - policy.RecentlyRequestedGracePeriod, now)
            .MatchSeries(inputs
                .Select(input => input.Identity)
                .ToArray());

        var conflicted = 0;
        List<SeriesScoringInput> applied = [];

        foreach (var input in inputs)
        {
            var match = matches[input.Identity.SonarrId];

            if (match.Conflict)
                conflicted++;

            if (match is { Summary.RequestCount: > 0, LatestRequester: { } requester })
                requesters[input.Identity.SonarrId] = requester;

            applied.Add(input with
            {
                Requests = match.Summary,
                RequestIdentityConflict = match.Conflict,
            });
        }

        if (policy.ProtectRecentlyRequestedSeries && conflicted > 0)
            failures.Add(new()
            {
                Source = SeerrRequestFailures.Source,
                ErrorMessage = "Some Seerr TV requests conflict across TVDb and TMDb TV identities for " +
                               $"{conflicted} series.",
                OccurredUtc = now,
                Severity = SourceFailureSeverity.Informational,
            });

        return applied;
    }

    private static RankingRunSourceFailure Failure(string source, string message, DateTimeOffset now) =>
        new()
        {
            Source = source,
            ErrorMessage = message,
            OccurredUtc = now,
        };
}
