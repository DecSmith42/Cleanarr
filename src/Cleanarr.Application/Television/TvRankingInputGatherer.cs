using Cleanarr.Application.DependencyInjection;
using Cleanarr.Domain.Television;

namespace Cleanarr.Application.Television;

public sealed record TvGatheringResult(
    IReadOnlyList<SeriesScoringInput> Inputs,
    IReadOnlyList<RankingRunSourceFailure> Failures
);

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
    CleanarrApplicationOptions options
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

        foreach (var series in catalog)
        {
            cancellationToken.ThrowIfCancellationRequested();

            progress.Report(TvRankingProgressPhase.GatheringInventory,
                "Gathering whole-series files",
                inputs.Count + 1,
                catalog.Count);

            var input = await inventory
                .GetInputAsync(series, now, cancellationToken)
                .ConfigureAwait(false);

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

                input = input with
                {
                    Identity = input.Identity with
                    {
                        TmdbId = data.TmdbId,
                        TvdbId = input.Identity.TvdbId ?? data.TvdbId,
                        ImdbId = string.IsNullOrWhiteSpace(input.Identity.ImdbId)
                            ? data.ImdbId
                            : input.Identity.ImdbId,
                    },
                    IdentityResolved = true,
                    MetadataComplete = true,
                    MetadataAsOfUtc = data.FetchedUtc,
                    AudienceRating = data.AudienceRating,
                    AudienceVotes = data.AudienceVotes,
                    Credits = data.Credits,
                    Companies = data.Companies,
                };
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex) when (TvSourceFailure.IsExpected(ex))
            {
                input = input with
                {
                    SourceFindings = input
                        .SourceFindings
                        .Append(new("tmdb-tv-unavailable",
                            "TMDb TV metadata or stable identity could not be verified."))
                        .ToArray(),
                };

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
                ? s with
                {
                    IdentityResolved = false,
                    SourceFindings = s
                        .SourceFindings
                        .Append(new("identity-ambiguous",
                            "Multiple Sonarr series share the same external TV identity."))
                        .ToArray(),
                }
                : s)
            .ToList();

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
                .ToArray());
    }

    private static RankingRunSourceFailure Failure(string source, string message, DateTimeOffset now) =>
        new()
        {
            Source = source,
            ErrorMessage = message,
            OccurredUtc = now,
        };
}
