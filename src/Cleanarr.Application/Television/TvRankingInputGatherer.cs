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

/// <summary>
///     Default <see cref="ITvRankingInputGatherer" />. While the TV policy's requester rule is on, the Seerr and Tautulli
///     user lists are read, each in its own failure boundary, and each series gets a <see cref="RequesterWatchSummary" />
///     (design 09 §6.2). The user lists and the per-series viewing accounts stay in memory and are dropped when gathering
///     ends.
/// </summary>
public sealed class TvRankingInputGatherer(
    ISonarrInventoryProvider inventory,
    ITvMetadataProvider metadata,
    ITvWatchAggregator watch,
    ITvRankingProgressReporter progress,
    CleanarrApplicationOptions options,
    ISeerrRequestHistoryProvider requests,
    IRequesterAccountSource? requesterAccounts = null,
    ILogger<TvRankingInputGatherer>? logger = null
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
        var requesterWatchEnabled = RequesterWatchEnabled(policy);

        (inputs, var matches) = await ApplyRequestsAsync(inputs,
                policy,
                requesterWatchEnabled,
                now,
                failures,
                requesters,
                cancellationToken)
            .ConfigureAwait(false);

        // The user lists are read only while the requester rule is on, and only when there is history to match.
        var accounts = requesterWatchEnabled && matches is not null
            ? await RequesterAccounts
                .ReadAsync(requesterAccounts, now, failures, cancellationToken)
                .ConfigureAwait(false)
            : null;

        progress.Report(TvRankingProgressPhase.GatheringWatchActivity,
            "Gathering and correlating episode watch activity");

        var activity = await watch
            .GatherAsync(inputs, policy, now, cancellationToken)
            .ConfigureAwait(false);

        failures.AddRange(activity.Failures);

        var tally = new RequesterWatchTally();

        var gathered = inputs.Select(input => input with
        {
            RequesterWatch = requesterWatchEnabled
                ? RequesterWatch(input.Identity.SonarrId, matches, accounts, activity, policy, now, tally)
                : null,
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

        var gatheredInputs = gathered.ToArray();

        if (requesterWatchEnabled)
        {
            RequesterAccounts.LogCounts(logger, "TV", tally);

            // A requested series with a Local-user play is unknown, not unwatched; report it with the Tautulli user list.
            // It is reported only while both user lists were read: a failed list already accounts for every requested
            // series, so each source records one failure and the page's lists stay attributable to their source.
            var unattributed = accounts is { SeerrUsersFailed: true } or { TautulliUsersFailed: true }
                ? 0
                : gatheredInputs.Count(input =>
                    activity.UnattributedPlaySonarrIds.Contains(input.Identity.SonarrId) &&
                    matches?.GetValueOrDefault(input.Identity.SonarrId) is
                    {
                        Requesters.Count: > 0, Conflict: false, Unverifiable: false, RequestersUnverifiable: false,
                    });

            if (unattributed > 0)
                failures.Add(RequesterWatchFailures.UnattributedPlays(unattributed, "series", now));
        }

        return new(gatheredInputs,
            failures
                .DistinctBy(f => (f.Source, f.ErrorMessage))
                .ToArray())
        {
            Requesters = requesters,
            StorageLocations = storageLocations,
            SeasonWatch = activity.Seasons,
        };
    }

    /// <summary>Whether the policy enables the whole-series requester rule.</summary>
    private static bool RequesterWatchEnabled(SeriesPolicy policy) =>
        policy.RuleSettings.Any(setting =>
            setting.IsEnabled && string.Equals(setting.RuleId, SeriesRuleIds.RequesterUnwatched, StringComparison.Ordinal));

    /// <summary>
    ///     The series' requester summary (design 09 §6.2): null when the history is unavailable, when a request of any age
    ///     conflicts for the series or leaves it unverifiable, when its watch data is unavailable, or when it has a counted request and either
    ///     user list failed. A series with no counted request needs neither list and gets the zero summary.
    /// </summary>
    private static RequesterWatchSummary? RequesterWatch(
        int sonarrId,
        IReadOnlyDictionary<int, TvRequestMatch>? matches,
        RequesterAccounts? accounts,
        TvWatchResult activity,
        SeriesPolicy policy,
        DateTimeOffset now,
        RequesterWatchTally tally)
    {
        if (matches?.GetValueOrDefault(sonarrId) is not
            {
                Summary: not null, Conflict: false, Unverifiable: false, RequestersUnverifiable: false,
            } match ||
            !activity.Aggregates.ContainsKey(sonarrId) ||
            activity.ViewerAccounts.GetValueOrDefault(sonarrId) is not { } viewers)
            return null;

        if (match.Requesters.Count == 0)
            return RequesterWatchSummary.NotRequested;

        if (accounts?.Matcher is not { } matcher || activity.UnattributedPlaySonarrIds.Contains(sonarrId))
            return null;

        return RequesterWatchSummaryBuilder.Build(match.Requesters,
            matcher,
            viewers,
            now - policy.WatchLookbackWindow,
            now,
            policy.RequesterWatchMinimumRequestAge,
            tally);
    }

    /// <summary>
    ///     Reads the full Seerr history once and correlates it with the whole catalog. Unavailable history, or an
    ///     unverifiable series, leaves <see cref="SeriesScoringInput.Requests" /> null, which the evaluator turns into
    ///     <c>requests-unavailable</c> only while the request rule is on. A read failure is <c>Blocking</c> only while
    ///     the request rule or the requester rule is on (README X3); the conflict count is <c>Informational</c>, because
    ///     each series it counts already carries the explicit <c>requests-identity-conflict</c> finding. Returns the
    ///     matches too, null when the history is unavailable, for the requester summaries.
    /// </summary>
    private async Task<(List<SeriesScoringInput> Inputs, IReadOnlyDictionary<int, TvRequestMatch>? Matches)>
        ApplyRequestsAsync(
        List<SeriesScoringInput> inputs,
        SeriesPolicy policy,
        bool requesterWatchEnabled,
        DateTimeOffset now,
        List<RankingRunSourceFailure> failures,
        Dictionary<int, SeerrRequester> requesters,
        CancellationToken cancellationToken)
    {
        if (!requests.IsConfigured)
        {
            if (policy.ProtectRecentlyRequestedSeries)
                failures.Add(SeerrRequestFailures.NotConfigured(now));

            if (requesterWatchEnabled)
                failures.Add(RequesterWatchFailures.SeerrNotConfigured(now));

            return (inputs, null);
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
                policy.ProtectRecentlyRequestedSeries || requesterWatchEnabled
                    ? SourceFailureSeverity.Blocking
                    : SourceFailureSeverity.Informational,
                now));

            return (inputs, null);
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

        return (applied, matches);
    }

    private static RankingRunSourceFailure Failure(string source, string message, DateTimeOffset now) =>
        new()
        {
            Source = source,
            ErrorMessage = message,
            OccurredUtc = now,
        };
}
