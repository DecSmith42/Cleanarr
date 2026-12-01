using Cleanarr.Application.Storage;
using Cleanarr.Application.DependencyInjection;
using Cleanarr.Application.Ranking;
using Cleanarr.Application.Requests;
using Cleanarr.Application.Television;
using Cleanarr.Application.Tests.Requests;
using Cleanarr.Domain.Requests;
using Cleanarr.Domain.Television;
using Cleanarr.Domain.Time;
using Cleanarr.Sonarr;
using static Cleanarr.Application.Tests.Requests.FakeSeerrRequestHistoryProvider;

namespace Cleanarr.Application.Tests.Television;

public sealed class TvRequestGatheringTests
{
    private static DateTimeOffset Now => TvTestData.Now;

    // TvTestData.Input(id) has Sonarr ID id, TVDb 100 + id and TMDb TV 200 + id.

    [Fact]
    public async Task UnconfiguredWithTheRuleOff_RecordsNothing()
    {
        var seerr = new FakeSeerrRequestHistoryProvider();

        var result = await Gatherer([1], seerr).GatherAsync(new(), Now);

        Assert.Empty(result.Failures);
        Assert.Empty(seerr.Calls);
        Assert.Null(Assert.Single(result.Inputs).Requests);
    }

    [Fact]
    public async Task UnconfiguredWithTheRuleOn_RecordsABlockingFailureAndEveryInputIsUnavailable()
    {
        var result = await Gatherer([1, 2], new FakeSeerrRequestHistoryProvider()).GatherAsync(RuleOn(), Now);

        var failure = Assert.Single(result.Failures);
        Assert.Equal(SeerrRequestFailures.Source, failure.Source);
        Assert.Equal(SourceFailureSeverity.Blocking, failure.Severity);
        Assert.All(result.Inputs, input => Assert.Null(input.Requests));

        var evaluation = new SeriesEvaluator().Evaluate(result.Inputs[0], RuleOn(), [], Now);
        Assert.Contains(evaluation.EligibilityFindings, finding => finding.Code == "requests-unavailable");
    }

    [Theory]
    [InlineData(true, SourceFailureSeverity.Blocking)]
    [InlineData(false, SourceFailureSeverity.Informational)]
    public async Task ReadFailure_IsRecordedWithSeverityFollowingTheRule(bool ruleOn, SourceFailureSeverity expected)
    {
        var seerr = Healthy();
        seerr.Failure = new InvalidDataException("Seerr request history changed while paging.");

        var result = await Gatherer([1], seerr)
            .GatherAsync(ruleOn
                    ? RuleOn()
                    : new(),
                Now);

        var failure = Assert.Single(result.Failures);
        Assert.Equal("Seerr", failure.Source);
        Assert.Equal(expected, failure.Severity);
        Assert.Equal("Seerr request history changed while paging.", failure.ErrorMessage);
        Assert.Null(Assert.Single(result.Inputs).Requests);
    }

    [Fact]
    public async Task CallerCancellation_Propagates()
    {
        using var cts = new CancellationTokenSource();
        var seerr = Healthy();
        seerr.OnRead = cts.Cancel;

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            Gatherer([1], seerr).GatherAsync(RuleOn(), Now, cts.Token));
    }

    [Fact]
    public async Task Healthy_SetsSummariesStampedWithTheRunInstantAndTheRequesters()
    {
        var seerr = Healthy(Tv(1, 201, 101, Now.AddDays(-400), requesterId: 3),
            Tv(2, 201, null, Now.AddDays(-5), requesterId: 4));

        seerr.RetrievedUtc = Now.AddMinutes(2);

        var result = await Gatherer([1, 2], seerr).GatherAsync(new(), Now);

        Assert.Empty(result.Failures);
        Assert.Equal([null], seerr.Calls);
        Assert.Equal(new RequestHistorySummary(2, Now.AddDays(-5), Now), result.Inputs[0].Requests);
        Assert.Equal(new RequestHistorySummary(0, null, Now), result.Inputs[1].Requests);
        Assert.Equal(4, result.Requesters[1].Id);
        Assert.False(result.Requesters.ContainsKey(2));
    }

    [Fact]
    public async Task AConflictInTheWindow_FlagsEverySeriesItNamesAndRecordsAnInformationalCount()
    {
        // TMDb TV 201 is series 1, TVDb 102 is series 2.
        var seerr = Healthy(Tv(1, 201, 102, Now.AddDays(-1)));

        var result = await Gatherer([1, 2, 3], seerr).GatherAsync(RuleOn(), Now);

        Assert.True(result.Inputs[0].RequestIdentityConflict);
        Assert.True(result.Inputs[1].RequestIdentityConflict);
        Assert.False(result.Inputs[2].RequestIdentityConflict);

        var failure = Assert.Single(result.Failures);
        Assert.Equal(SourceFailureSeverity.Informational, failure.Severity);
        Assert.Contains("for 2 series", failure.ErrorMessage, StringComparison.Ordinal);

        var evaluation = new SeriesEvaluator().Evaluate(result.Inputs[0], RuleOn(), [], Now);
        Assert.Contains(evaluation.EligibilityFindings, finding => finding.Code == "requests-identity-conflict");
    }

    [Fact]
    public async Task AConflictInTheWindow_WithTheRuleOff_RecordsNoFailure()
    {
        var result = await Gatherer([1, 2], Healthy(Tv(1, 201, 102, Now.AddDays(-1)))).GatherAsync(new(), Now);

        Assert.Empty(result.Failures);
    }

    [Fact]
    public async Task AConflictOlderThanTheWindow_RaisesNothing()
    {
        var result = await Gatherer([1, 2], Healthy(Tv(1, 201, 102, Now.AddDays(-91)))).GatherAsync(RuleOn(), Now);

        Assert.Empty(result.Failures);
        Assert.All(result.Inputs, input => Assert.False(input.RequestIdentityConflict));
    }

    [Fact]
    public async Task ASeriesWithoutTmdb_IsUnverifiableWhenAnInWindowRequestHasNoTvdb()
    {
        var seerr = Healthy(Tv(1, 555, null, Now.AddDays(-1)));

        var result = await Gatherer([1, 2], seerr, metadataFailsFor: [2]).GatherAsync(RuleOn(), Now);

        Assert.NotNull(result.Inputs[0].Requests);
        Assert.Null(result.Inputs[1].Requests);
    }

    [Fact]
    public async Task FailureMessages_NeverNameARequester()
    {
        var seerr = Healthy(Tv(1, 201, 102, Now.AddDays(-1)));

        var result = await Gatherer([1, 2], seerr).GatherAsync(RuleOn(), Now);

        Assert.All(result.Failures,
            failure => Assert.DoesNotContain("Synthetic Requester", failure.ErrorMessage, StringComparison.Ordinal));
    }

    [Fact]
    public async Task Workflow_SetsTheRequesterIdOnItemsAndFillsTheDirectoryOnCompletion()
    {
        var stores = new TvMemoryStores();
        var directory = new SeerrRequesterDirectory();
        var seerr = Healthy(Tv(1, 201, 101, Now.AddDays(-5), requester: "Synthetic Requester B", requesterId: 9));

        var workflow = new TvRankingWorkflow(stores,
            stores,
            Gatherer([1, 2], seerr),
            stores,
            new TvRankingProgressTracker(),
            new FrozenClock(Now),
            new TvStorageRecommendationWorkflow(new NullTvStorageMeasurementProvider(), stores, stores, new FrozenClock(Now)),
            directory);

        await workflow.RunAsync();

        var run = Assert.Single(stores.Runs);
        var items = stores.Snapshots[run.RunId];
        Assert.Equal(9, items.Single(item => item.SonarrId == 1).SeerrLatestRequesterId);
        Assert.Null(items.Single(item => item.SonarrId == 2).SeerrLatestRequesterId);
        Assert.Equal(Now, items.Single(item => item.SonarrId == 1).SeerrAsOfUtc);

        var display = directory.Find(SeerrRequestLibrary.Tv, run.RunId, 1);
        Assert.Equal(new SeerrRequestDisplay(SeerrRequestLibrary.Tv, 1, Now.AddDays(-5), 1, "Synthetic Requester B", 9),
            display);
        Assert.Null(directory.Find(SeerrRequestLibrary.Tv, Guid.NewGuid(), 1));
        Assert.Null(directory.Find(SeerrRequestLibrary.Movies, run.RunId, 1));
    }

    private static SeriesPolicy RuleOn() =>
        new()
        {
            ProtectRecentlyRequestedSeries = true,
        };

    private static TvRankingInputGatherer Gatherer(
        int[] ids,
        FakeSeerrRequestHistoryProvider seerr,
        int[]? metadataFailsFor = null) =>
        new(new Inventory(ids),
            new Metadata(metadataFailsFor ?? []),
            new NoWatch(),
            new TvRankingProgressTracker(),
            new CleanarrApplicationOptions(),
            seerr);

    private sealed class Inventory(int[] ids) : ISonarrInventoryProvider
    {
        public Task<IReadOnlyList<SonarrSeries>> GetSeriesAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<SonarrSeries>>(ids
                .Select(id => new SonarrSeries
                {
                    Id = id,
                    Title = $"Synthetic series {id}",
                })
                .ToArray());

        // Sonarr reports the TVDb ID only; TMDb TV comes from metadata, as in production.
        public Task<SonarrSeriesInput> GetInputAsync(
            SonarrSeries series,
            DateTimeOffset now,
            CancellationToken cancellationToken = default)
        {
            var input = TvTestData.Input(series.Id);

            return Task.FromResult(new SonarrSeriesInput(input with
                {
                    Identity = input.Identity with
                    {
                        TmdbId = null,
                    },
                },
                ArrStorageLocation.Missing));
        }
    }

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

    private sealed class NoWatch : ITvWatchAggregator
    {
        public Task<TvWatchResult> GatherAsync(
            IReadOnlyList<SeriesScoringInput> series,
            SeriesPolicy policy,
            DateTimeOffset now,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(new TvWatchResult(new Dictionary<int, SeriesWatchAggregate>(),
                new Dictionary<int, IReadOnlyList<SeriesFinding>>(),
                []));
    }
}
