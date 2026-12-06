using Cleanarr.Application.DependencyInjection;
using Cleanarr.Application.Ranking;
using Cleanarr.Application.Requests;
using Cleanarr.Application.Storage;
using Cleanarr.Application.Television;
using Cleanarr.Application.Tests.Automation;
using Cleanarr.Application.Tests.Ranking;
using Cleanarr.Application.Tests.Requests;
using Cleanarr.Domain.Requests;
using Cleanarr.Domain.Television;
using Cleanarr.Seerr;
using Cleanarr.Sonarr;
using static Cleanarr.Application.Tests.Requests.FakeSeerrRequestHistoryProvider;

namespace Cleanarr.Application.Tests.Television;

/// <summary>Design 09 §6.2, §6.3 and §12.3: whole-series gathering for the requester rule.</summary>
public sealed class TvRequesterWatchGatheringTests
{
    private static DateTimeOffset Now => TvTestData.Now;

    // TvTestData.Input(id) has Sonarr ID id, TVDb 100 + id and TMDb TV 200 + id. The fake account source serves Seerr
    // users 71717 (Plex 81818181) and 72727 (Plex 82828282), both kept in Tautulli.
    private const int RequesterA = 71_717;
    private const int RequesterB = 72_727;
    private const long PlexA = 81_818_181;

    [Fact]
    public async Task RuleOff_ReadsNoUserList_AndLeavesEverySummaryNull()
    {
        var accounts = new RequesterWatchGatheringTests.FakeAccounts();

        var result = await Gatherer(Seerr(), accounts).GatherAsync(new(), Now);

        Assert.Equal(0, accounts.SeerrCalls);
        Assert.Equal(0, accounts.TautulliCalls);
        Assert.All(result.Inputs, input => Assert.Null(input.RequesterWatch));
        Assert.Empty(result.Failures);
    }

    [Fact]
    public async Task RuleOn_BuildsEachSeriesSummary_FromRequestsForAnySeason()
    {
        var accounts = new RequesterWatchGatheringTests.FakeAccounts();

        var result = await Gatherer(Seerr(), accounts).GatherAsync(RuleOn(), Now);

        Assert.Empty(result.Failures);
        Assert.Equal(1, accounts.SeerrCalls);
        Assert.Equal(1, accounts.TautulliCalls);

        // Series 1: A played an episode, B did not. Series 2: no request.
        Assert.Equal(new() { Requesters = 2, Watched = 1, NotWatched = 1 }, Input(result, 1).RequesterWatch);
        Assert.Equal(RequesterWatchSummary.NotRequested, Input(result, 2).RequesterWatch);

        var evaluation = new SeriesEvaluator().Evaluate(Input(result, 1), RuleOn(), [], Now);
        var contribution = Assert.Single(evaluation.Contributions, c => c.RuleId == SeriesRuleIds.RequesterUnwatched);
        Assert.Equal(0.5, contribution.NormalizedValue);
        Assert.Equal(RequesterWatchText.SomeNotWatched, contribution.Explanation);
    }

    [Fact]
    public async Task UserListFailures_AreBlocking_LeaveRequestedSeriesNull_AndScoreUnrequestedOnes()
    {
        var accounts = new RequesterWatchGatheringTests.FakeAccounts
        {
            SeerrFailure = new HttpRequestException("Seerr is unreachable."),
            TautulliFailure = new InvalidDataException("Tautulli returned an empty user list."),
        };

        var result = await Gatherer(Seerr(), accounts).GatherAsync(RuleOn(), Now);

        Assert.Equal([
                (RequesterWatchFailures.SeerrUsersSource, "Seerr user list unavailable.", SourceFailureSeverity.Blocking),
                (RequesterWatchFailures.TautulliUsersSource, "Tautulli user list unavailable.",
                    SourceFailureSeverity.Blocking),
            ],
            result.Failures.Select(f => (f.Source, f.ErrorMessage, f.Severity)));

        Assert.Null(Input(result, 1).RequesterWatch);
        Assert.Equal(RequesterWatchSummary.NotRequested, Input(result, 2).RequesterWatch);

        var requested = new SeriesEvaluator().Evaluate(Input(result, 1), RuleOn(), [], Now);
        Assert.Null(requested.TotalScore);
        Assert.Contains(requested.ScoringFindings, f => f.Code == "scoring-tv-requester-unwatched");

        // The unrequested series needs neither list: the rule scores 0 rather than leaving a finding.
        var unrequested = new SeriesEvaluator().Evaluate(Input(result, 2), RuleOn(), [], Now);
        Assert.DoesNotContain(unrequested.ScoringFindings, f => f.Code == "scoring-tv-requester-unwatched");
        Assert.Equal(0, Assert.Single(unrequested.Contributions, c => c.RuleId == SeriesRuleIds.RequesterUnwatched)
            .NormalizedValue);
    }

    [Fact]
    public async Task ConflictingRequest_LeavesTheSeriesNull()
    {
        // TMDb TV 201 names series 1 and TVDb 102 names series 2: a conflict for both, so neither has a summary.
        var seerr = Healthy(Tv(1, 201, 102, Now.AddDays(-60), requesterId: RequesterA));

        var result = await Gatherer(seerr, new()).GatherAsync(RuleOn(), Now);

        Assert.Null(Input(result, 1).RequesterWatch);
        Assert.Null(Input(result, 2).RequesterWatch);
    }

    [Fact]
    public async Task ConflictOutsideTheRequestWindow_LeavesTheSeriesNull_WithoutChangingRequestProtection()
    {
        // 200 days ago, outside the 90-day request window: TMDb TV 201 names series 1 and TVDb 102 names series 2.
        var seerr = Healthy(Tv(1, 201, 102, Now.AddDays(-200), requesterId: RequesterA));

        var result = await Gatherer(seerr, new()).GatherAsync(RuleOn(), Now);

        Assert.Null(Input(result, 1).RequesterWatch);
        Assert.Null(Input(result, 2).RequesterWatch);

        // Stage 1 request protection still judges only the window: no conflict, and zero counted requests.
        Assert.False(Input(result, 1).RequestIdentityConflict);
        Assert.Equal(0, Input(result, 1).Requests!.RequestCount);
    }

    [Fact]
    public async Task UnverifiableRequestOutsideTheRequestWindow_LeavesTheSeriesNull()
    {
        // Series 1 has no TMDb TV ID, and a 200-day-old request has no TVDb ID, so it could be series 1's.
        var seerr = Healthy(Tv(1, 999, null, Now.AddDays(-200), requesterId: RequesterA));

        var result = await Gatherer(seerr, new(), withoutTmdb: [1]).GatherAsync(RuleOn(), Now);

        Assert.Null(Input(result, 1).Identity.TmdbId);
        Assert.Null(Input(result, 1).RequesterWatch);

        // Outside the window, request protection does not treat it as unverifiable.
        Assert.NotNull(Input(result, 1).Requests);

        // Series 2 has a TMDb TV ID, so the request cannot be its own unseen one.
        Assert.Equal(RequesterWatchSummary.NotRequested, Input(result, 2).RequesterWatch);
    }

    [Fact]
    public async Task LocalUserPlay_LeavesARequestedSeriesNull_WithAFailure()
    {
        var result = await Gatherer(Seerr(), new(), localUserPlays: [1, 2]).GatherAsync(RuleOn(), Now);

        Assert.Null(Input(result, 1).RequesterWatch);

        // Series 2 has no request, so a Local-user play does not matter.
        Assert.Equal(RequesterWatchSummary.NotRequested, Input(result, 2).RequesterWatch);

        var failure = Assert.Single(result.Failures);
        Assert.Equal(RequesterWatchFailures.TautulliUsersSource, failure.Source);
        Assert.Equal("Some Tautulli plays carry no user, so the requester rule has insufficient data for 1 requested " +
                     "series.",
            failure.ErrorMessage);

        Assert.Equal(SourceFailureSeverity.Blocking, failure.Severity);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task AFailedUserList_RecordsNoSecondUnattributedPlayFailure(bool seerrUsersFail, bool tautulliUsersFail)
    {
        var accounts = new RequesterWatchGatheringTests.FakeAccounts
        {
            SeerrFailure = seerrUsersFail ? new InvalidDataException("synthetic") : null,
            TautulliFailure = tautulliUsersFail ? new InvalidDataException("synthetic") : null,
        };

        var result = await Gatherer(Seerr(), accounts, localUserPlays: [1]).GatherAsync(RuleOn(), Now);

        // The failed list already covers every requested series; each source records exactly one failure.
        var failure = Assert.Single(result.Failures);
        Assert.Equal(seerrUsersFail
                ? RequesterWatchFailures.SeerrUsersSource
                : RequesterWatchFailures.TautulliUsersSource,
            failure.Source);

        Assert.Null(Input(result, 1).RequesterWatch);
    }

    [Fact]
    public async Task WatchUnavailable_LeavesTheSeriesNull()
    {
        var result = await Gatherer(Seerr(), new(), unwatchable: [1]).GatherAsync(RuleOn(), Now);

        Assert.Null(Input(result, 1).RequesterWatch);
        Assert.NotNull(Input(result, 2).RequesterWatch);
    }

    [Theory]
    [InlineData(false, true, SourceFailureSeverity.Blocking)]
    [InlineData(true, false, SourceFailureSeverity.Blocking)]
    [InlineData(false, false, SourceFailureSeverity.Informational)]
    public async Task SeerrHistoryFailure_IsBlockingWhileEitherRuleIsOn(
        bool requestRule,
        bool requesterRule,
        SourceFailureSeverity expected)
    {
        var seerr = Seerr();
        seerr.Failure = new InvalidDataException("Seerr request history changed while paging.");
        var accounts = new RequesterWatchGatheringTests.FakeAccounts();

        var result = await Gatherer(seerr, accounts)
            .GatherAsync(RuleOn(requesterRule) with
                {
                    ProtectRecentlyRequestedSeries = requestRule,
                },
                Now);

        var failure = Assert.Single(result.Failures);
        Assert.Equal(SeerrRequestFailures.Source, failure.Source);
        Assert.Equal(expected, failure.Severity);
        Assert.Equal(0, accounts.SeerrCalls);
        Assert.All(result.Inputs, input => Assert.Null(input.RequesterWatch));
    }

    [Fact]
    public async Task SeerrNotConfigured_WithOnlyTheRequesterRule_IsABlockingFailure()
    {
        var result = await Gatherer(new FakeSeerrRequestHistoryProvider(), new()).GatherAsync(RuleOn(), Now);

        var failure = Assert.Single(result.Failures);
        Assert.Equal(SeerrRequestFailures.Source, failure.Source);
        Assert.Equal(RequesterWatchFailures.SeerrNotConfiguredText, failure.ErrorMessage);
        Assert.Equal(SourceFailureSeverity.Blocking, failure.Severity);
        Assert.All(result.Inputs, input => Assert.Null(input.RequesterWatch));
    }

    [Fact]
    public async Task Privacy_NoUserIdOrNameReachesFindingsFailuresOrLogs()
    {
        var logger = new CapturingLogger<TvRankingInputGatherer>();

        foreach (var accounts in new RequesterWatchGatheringTests.FakeAccounts[]
                 {
                     new(),
                     new() { SeerrFailure = new InvalidDataException($"Synthetic Requester A {RequesterA} {PlexA}") },
                 })
        {
            var result = await Gatherer(Seerr(), accounts, logger: logger).GatherAsync(RuleOn(), Now);

            var texts = result
                .Inputs
                .Select(input => new SeriesEvaluator().Evaluate(input, RuleOn(), [], Now))
                .SelectMany(e => e
                    .EligibilityFindings
                    .Concat(e.ProtectionFindings)
                    .Concat(e.ScoringFindings)
                    .Select(f => $"{f.Code} {f.Message}")
                    .Concat(e.Contributions.Select(c => c.Explanation)))
                .Concat(result.Failures.Select(f => $"{f.Source} {f.ErrorMessage}"))
                .Concat(logger.Entries.Select(e => e.Message))
                .ToList();

            Assert.All(texts,
                text => Assert.DoesNotContain(new[] { "71717", "72727", "81818181", "82828282", "Synthetic Requester" },
                    value => text.Contains(value, StringComparison.Ordinal)));
        }

        Assert.Contains(logger.Entries, e => e.Message.StartsWith("Requester watch (TV)", StringComparison.Ordinal));
    }

    private static SeriesScoringInput Input(TvGatheringResult result, int sonarrId) =>
        result.Inputs.Single(input => input.Identity.SonarrId == sonarrId);

    /// <summary>A on series 1 for season 1 (TVDb and TMDb), then B for season 2 (TMDb only).</summary>
    private static FakeSeerrRequestHistoryProvider Seerr() =>
        Healthy(Tv(1, 201, 101, Now.AddDays(-100), requester: "Synthetic Requester A", requesterId: RequesterA),
            Tv(2, 201, null, Now.AddDays(-60), requester: "Synthetic Requester B", requesterId: RequesterB));

    private static SeriesPolicy RuleOn(bool requesterRule = true) =>
        new()
        {
            RuleSettings = SeriesRuleIds
                .All
                .Select(id => new SeriesRuleSetting(id, 1, id != SeriesRuleIds.RequesterUnwatched || requesterRule))
                .ToArray(),
        };

    private static TvRankingInputGatherer Gatherer(
        FakeSeerrRequestHistoryProvider seerr,
        RequesterWatchGatheringTests.FakeAccounts accounts,
        int[]? unwatchable = null,
        CapturingLogger<TvRankingInputGatherer>? logger = null,
        int[]? withoutTmdb = null,
        int[]? localUserPlays = null) =>
        new(new Inventory([1, 2], withoutTmdb ?? []),
            new Metadata(withoutTmdb ?? []),
            new Watch(unwatchable ?? [], localUserPlays ?? []),
            new TvRankingProgressTracker(),
            new CleanarrApplicationOptions(),
            seerr,
            accounts,
            logger);

    /// <summary>Series in <paramref name="withoutTmdb" /> have no TMDb TV ID from Sonarr.</summary>
    private sealed class Inventory(int[] ids, int[] withoutTmdb) : ISonarrInventoryProvider
    {
        public Task<IReadOnlyList<SonarrSeries>> GetSeriesAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<SonarrSeries>>(ids
                .Select(id => new SonarrSeries
                {
                    Id = id,
                    Title = $"Synthetic series {id}",
                })
                .ToArray());

        public Task<SonarrSeriesInput> GetInputAsync(
            SonarrSeries series,
            DateTimeOffset now,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(new SonarrSeriesInput(withoutTmdb.Contains(series.Id)
                    ? TvTestData.Input(series.Id) with
                    {
                        Identity = TvTestData.Input(series.Id).Identity with
                        {
                            TmdbId = null,
                        },
                    }
                    : TvTestData.Input(series.Id),
                ArrStorageLocation.Missing));
    }

    /// <summary>Metadata fails for series in <paramref name="failsFor" />, so they keep Sonarr's identity.</summary>
    private sealed class Metadata(int[] failsFor) : ITvMetadataProvider
    {
        public Task<CachedTvMetadata> GetAsync(
            SeriesIdentity identity,
            TimeSpan freshness,
            DateTimeOffset now,
            CancellationToken cancellationToken = default) =>
            failsFor.Contains(identity.SonarrId)
                ? Task.FromException<CachedTvMetadata>(new HttpRequestException("TMDb is unreachable."))
                : Task.FromResult(new CachedTvMetadata
            {
                TmdbId = 200 + identity.SonarrId,
                TvdbId = identity.TvdbId,
                FetchedUtc = now,
            });
    }

    /// <summary>Every series has watch data except the unwatchable ones; A played series 1.</summary>
    /// <summary>Series in <paramref name="localUserPlays" /> also have a play by Tautulli's Local user.</summary>
    private sealed class Watch(int[] unwatchable, int[] localUserPlays) : ITvWatchAggregator
    {
        public Task<TvWatchResult> GatherAsync(
            IReadOnlyList<SeriesScoringInput> series,
            SeriesPolicy policy,
            DateTimeOffset now,
            CancellationToken cancellationToken = default)
        {
            var available = series
                .Select(s => s.Identity.SonarrId)
                .Where(id => !unwatchable.Contains(id))
                .ToArray();

            return Task.FromResult(new TvWatchResult(
                available.ToDictionary(id => id,
                    id => id == 1
                        ? new SeriesWatchAggregate(1, 1, now.AddDays(-2), now - policy.WatchLookbackWindow, now)
                        : new SeriesWatchAggregate(0, 0, null, now - policy.WatchLookbackWindow, now)),
                unwatchable.ToDictionary(id => id,
                    IReadOnlyList<SeriesFinding> (_) =>
                        [new("watch-history-unavailable", "Complete TV episode history is unavailable.")]),
                [])
            {
                ViewerAccounts = available.ToDictionary(id => id,
                    IReadOnlySet<long> (id) => id == 1
                        ? new HashSet<long> { PlexA }
                        : new HashSet<long>()),
                UnattributedPlaySonarrIds = available
                    .Where(localUserPlays.Contains)
                    .ToHashSet(),
            });
        }
    }
}
