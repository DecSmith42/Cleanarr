using Cleanarr.Seerr;
using Cleanarr.Seerr.Models;
using Cleanarr.Application.Requests;
using Cleanarr.Domain.Requests;
using Cleanarr.Application.Tests.Requests;
using System.Net;
using Cleanarr.Application.DependencyInjection;
using Cleanarr.Application.Radarr;
using Cleanarr.Application.Ranking;
using Cleanarr.Application.Tmdb;
using Cleanarr.Application.Watch;
using Cleanarr.Domain.Movies;
using Cleanarr.Domain.Protection;
using Cleanarr.Domain.Scoring;
using Cleanarr.Radarr;

namespace Cleanarr.Application.Tests.Ranking;

public sealed class RankingInputGathererTests
{
    private static readonly DateTimeOffset WatchAsOfUtc = new(2026, 8, 3, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task GatherAsync_WithDebugLimit_OnlyEnrichesTheLimitedInventory()
    {
        var inventory = new FakeInventory([Movie(1, 101), Movie(2, 102), Movie(3, 103)]);
        var metadata = new FakeMetadataProvider();

        var gatherer = new RankingInputGatherer(inventory,
            new FakeImportListProvider(new HashSet<int>()),
            new FakeWatchAggregator(),
            metadata,
            new FakeSeerrRequestHistoryProvider(),
            2);

        var result = await gatherer.GatherAsync(Policy(), DateTimeOffset.UtcNow);

        Assert.True(result.InventoryAvailable);
        Assert.Equal([101, 102], result.Candidates.Select(c => c.Input!.Identity.TmdbId));
        Assert.Equal([101, 102], metadata.RequestedMovieIds);
    }

    [Fact]
    public async Task GatherAsync_WithEnabledListProtection_MapsMembershipAndTimestamp()
    {
        var asOfUtc = new DateTimeOffset(2026, 8, 3, 12, 0, 0, TimeSpan.Zero);

        var lists = new FakeImportListProvider(new HashSet<int>
        {
            102,
        });

        var gatherer = CreateGatherer([Movie(1, 101), Movie(2, 102)], lists);

        var result = await gatherer.GatherAsync(Policy(), asOfUtc);

        Assert.Empty(result.Failures);
        Assert.False(result.Candidates[0].Input!.IsOnRadarrImportList);
        Assert.True(result.Candidates[1].Input!.IsOnRadarrImportList);

        Assert.All(result.Candidates,
            candidate => Assert.Equal(asOfUtc,
                candidate.SourceDataTimestamps[RankingInputGatherer.SourceNames.RadarrImportLists]));

        Assert.Equal(1, lists.CallCount);
    }

    [Fact]
    public async Task GatherAsync_WhenListLookupFails_RecordsFailureAndLeavesMembershipUnknown()
    {
        var lists = new FakeImportListProvider(new HashSet<int>(),
            new HttpRequestException("List lookup unavailable."));

        var gatherer = CreateGatherer([Movie(1, 101), Movie(2, 102)], lists);

        var result = await gatherer.GatherAsync(Policy(), DateTimeOffset.UtcNow);

        Assert.True(result.InventoryAvailable);
        var failure = Assert.Single(result.Failures);
        Assert.Equal(RankingInputGatherer.SourceNames.RadarrImportLists, failure.Source);

        Assert.All(result.Candidates,
            candidate =>
            {
                Assert.Null(candidate.Input!.IsOnRadarrImportList);
                Assert.Null(candidate.SourceDataTimestamps[RankingInputGatherer.SourceNames.RadarrImportLists]);
            });
    }

    [Fact]
    public async Task GatherAsync_WhenTmdbReturnsUnauthorized_RecordsFailureAndSkipsRemainingMetadataRequests()
    {
        var metadata = new FakeMetadataProvider
        {
            Failure = new HttpRequestException("TMDb returned HTTP status 401 (Unauthorized).",
                null,
                HttpStatusCode.Unauthorized),
        };

        var gatherer = new RankingInputGatherer(new FakeInventory([Movie(1, 101), Movie(2, 102), Movie(3, 103)]),
            new FakeImportListProvider(new HashSet<int>()),
            new FakeWatchAggregator(),
            metadata,
            new FakeSeerrRequestHistoryProvider());

        var result = await gatherer.GatherAsync(Policy(), DateTimeOffset.UtcNow);

        Assert.True(result.InventoryAvailable);
        Assert.Equal(3, result.Candidates.Count);
        Assert.Equal([101], metadata.RequestedMovieIds);
        Assert.All(result.Candidates, candidate => Assert.Null(candidate.Input!.Credits));
        var failure = Assert.Single(result.Failures);
        Assert.Equal(RankingInputGatherer.SourceNames.Tmdb, failure.Source);
        Assert.Contains("401", failure.ErrorMessage, StringComparison.Ordinal);
    }

    [Fact]
    public async Task GatherAsync_WithListProtectionDisabled_SkipsLookupAndListTimestamp()
    {
        var lists = new FakeImportListProvider(new HashSet<int>
            {
                101,
            },
            new HttpRequestException("Must not be called."));

        var gatherer = CreateGatherer([Movie(1, 101)], lists);

        var result = await gatherer.GatherAsync(Policy(false), DateTimeOffset.UtcNow);

        Assert.Empty(result.Failures);

        Assert.Null(Assert.Single(result.Candidates)
            .Input!.IsOnRadarrImportList);

        Assert.DoesNotContain(RankingInputGatherer.SourceNames.RadarrImportLists,
            result.Candidates[0].SourceDataTimestamps.Keys);

        Assert.Equal(0, lists.CallCount);
    }

    [Fact]
    public async Task GatherAsync_WithCorrelatedWatch_UsesItsAggregateAndZeroPlaysForMoviesWithoutHistory()
    {
        var watched = new MovieWatchAggregate(4,
            2,
            WatchAsOfUtc.AddDays(-2),
            WatchAsOfUtc.AddDays(-30),
            WatchAsOfUtc,
            WatchAsOfUtc);

        var gatherer = CreateGatherer([Movie(1, 101), Movie(2, 102)],
            new FakeWatchAggregator(new Dictionary<int, MovieWatchAggregate>
            {
                [101] = watched,
            }));

        var result = await gatherer.GatherAsync(Policy(), WatchAsOfUtc);

        Assert.Empty(result.Failures);
        Assert.Same(watched, result.Candidates[0].Input!.Watch);
        AssertNoPlaysInLookback(result.Candidates[1]);
    }

    [Fact]
    public async Task GatherAsync_WhenTautulliTimesOut_RecordsTimeoutFailureInsteadOfCancelling()
    {
        var gatherer = CreateGatherer([Movie(1, 101), Movie(2, 102)],
            new FakeWatchAggregator(exception: new TaskCanceledException("The request was canceled.")));

        var result = await gatherer.GatherAsync(Policy(), WatchAsOfUtc);

        Assert.True(result.InventoryAvailable);
        Assert.Equal(2, result.Candidates.Count);
        var failure = Assert.Single(result.Failures);
        Assert.Equal(RankingInputGatherer.SourceNames.Tautulli, failure.Source);
        Assert.Equal("The Tautulli request timed out.", failure.ErrorMessage);
        Assert.All(result.Candidates, AssertWatchUnavailable);
    }

    [Fact]
    public async Task GatherAsync_WhenCallerCancelsDuringWatchGathering_PropagatesCancellation()
    {
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        var gatherer = CreateGatherer([Movie(1, 101)],
            new FakeWatchAggregator(exception: new OperationCanceledException(cts.Token)));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            gatherer.GatherAsync(Policy(), WatchAsOfUtc, cancellationToken: cts.Token));
    }

    [Fact]
    public async Task GatherAsync_WhenImportListsTimeOut_RecordsTimeoutFailure()
    {
        var gatherer = CreateGatherer([Movie(1, 101)],
            new FakeImportListProvider(new HashSet<int>(), new TaskCanceledException("Timed out.")));

        var result = await gatherer.GatherAsync(Policy(), WatchAsOfUtc);

        var failure = Assert.Single(result.Failures);
        Assert.Equal(RankingInputGatherer.SourceNames.RadarrImportLists, failure.Source);
        Assert.Equal("The Radarr import lists request timed out.", failure.ErrorMessage);
        Assert.Single(result.Candidates);
    }

    [Fact]
    public async Task GatherAsync_WhenTmdbTimesOut_RecordsOneTimeoutFailureAndSkipsRemainingMetadataRequests()
    {
        var metadata = new FakeMetadataProvider
        {
            Failure = new TaskCanceledException("Timed out."),
        };

        var gatherer = new RankingInputGatherer(new FakeInventory([Movie(1, 101), Movie(2, 102)]),
            new FakeImportListProvider(new HashSet<int>()),
            new FakeWatchAggregator(),
            metadata,
            new FakeSeerrRequestHistoryProvider());

        var result = await gatherer.GatherAsync(Policy(), WatchAsOfUtc);

        Assert.Equal(2, result.Candidates.Count);
        Assert.Equal([101], metadata.RequestedMovieIds);
        var failure = Assert.Single(result.Failures);
        Assert.Equal(RankingInputGatherer.SourceNames.Tmdb, failure.Source);
        Assert.Equal("The TMDb request timed out.", failure.ErrorMessage);
    }

    [Fact]
    public async Task GatherAsync_WhenTmdbClientReportsTimeout_SkipsRemainingMetadataRequests()
    {
        // TmdbClient turns its own timeout into this exception.
        var metadata = new FakeMetadataProvider
        {
            Failure = new HttpRequestException("The TMDb request timed out.", new TimeoutException()),
        };

        var gatherer = new RankingInputGatherer(new FakeInventory([Movie(1, 101), Movie(2, 102)]),
            new FakeImportListProvider(new HashSet<int>()),
            new FakeWatchAggregator(),
            metadata,
            new FakeSeerrRequestHistoryProvider());

        var result = await gatherer.GatherAsync(Policy(), WatchAsOfUtc);

        Assert.Equal(2, result.Candidates.Count);
        Assert.Equal([101], metadata.RequestedMovieIds);
        Assert.Equal(RankingInputGatherer.SourceNames.Tmdb, Assert.Single(result.Failures).Source);
    }

    [Fact]
    public async Task GatherAsync_WhenRadarrInventoryTimesOut_RecordsInventoryFailure()
    {
        var gatherer = new RankingInputGatherer(new FakeInventory([], new TaskCanceledException("Timed out.")),
            new FakeImportListProvider(new HashSet<int>()),
            new FakeWatchAggregator(),
            new FakeMetadataProvider(),
            new FakeSeerrRequestHistoryProvider());

        var result = await gatherer.GatherAsync(Policy(), WatchAsOfUtc);

        Assert.False(result.InventoryAvailable);
        var failure = Assert.Single(result.Failures);
        Assert.Equal(RankingInputGatherer.SourceNames.Radarr, failure.Source);
        Assert.Equal("The Radarr request timed out.", failure.ErrorMessage);
    }

    [Fact]
    public async Task GatherAsync_WhenTautulliFails_LeavesEveryMovieWatchUnavailable()
    {
        var gatherer = CreateGatherer([Movie(1, 101), Movie(2, 102)],
            new FakeWatchAggregator(exception: new HttpRequestException("Tautulli is unavailable.")));

        var result = await gatherer.GatherAsync(Policy(), WatchAsOfUtc);

        Assert.Equal(RankingInputGatherer.SourceNames.Tautulli, Assert.Single(result.Failures).Source);
        Assert.All(result.Candidates, AssertWatchUnavailable);
    }

    [Fact]
    public async Task GatherAsync_WithUnresolvedHistory_LeavesWatchUnavailableOnlyForMoviesItCouldBelongTo()
    {
        var resolved = new MovieWatchAggregate(1,
            1,
            WatchAsOfUtc.AddDays(-1),
            WatchAsOfUtc.AddDays(-30),
            WatchAsOfUtc,
            WatchAsOfUtc);

        var gatherer = CreateGatherer([Movie(1, 101, "Shared Title"), Movie(2, 102, "Other Title")],
            new FakeWatchAggregator(new Dictionary<int, MovieWatchAggregate>
                {
                    // Correlated plays never outweigh history that may also belong to the movie.
                    [101] = resolved,
                },
                [
                    new()
                    {
                        Title = "Shared Title",
                        Year = 2020,
                    },
                ]));

        var result = await gatherer.GatherAsync(Policy(), WatchAsOfUtc);

        AssertWatchUnavailable(result.Candidates[0]);
        AssertNoPlaysInLookback(result.Candidates[1]);

        var failure = Assert.Single(result.Failures);
        Assert.Equal(RankingInputGatherer.SourceNames.Tautulli, failure.Source);
        Assert.Contains("unavailable for 1 movie(s)", failure.ErrorMessage, StringComparison.Ordinal);
    }

    [Fact]
    public async Task GatherAsync_WithUnresolvedHistoryUnderAnotherKnownTitle_LeavesThatMovieWatchUnavailable()
    {
        var gatherer = CreateGatherer(
            [
                Movie(1, 101, "Localized Title", originalTitle: "Original Title"),
                Movie(2, 102, "English Title", alternateTitles: "Alternate Title"),
                Movie(3, 103, "Unrelated Title"),
            ],
            new FakeWatchAggregator(unresolvedHistory:
            [
                new()
                {
                    Title = "Original Title",
                    Year = 2020,
                },
                new()
                {
                    Title = "Alternate Title",
                    Year = 2021,
                },
            ]));

        var result = await gatherer.GatherAsync(Policy(), WatchAsOfUtc);

        AssertWatchUnavailable(result.Candidates[0]);
        AssertWatchUnavailable(result.Candidates[1]);
        AssertNoPlaysInLookback(result.Candidates[2]);
        Assert.Contains("unavailable for 2 movie(s)",
            Assert.Single(result.Failures).ErrorMessage,
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task GatherAsync_WithUnresolvedHistoryCarryingATmdbId_LeavesOnlyThatMovieWatchUnavailable()
    {
        var gatherer = CreateGatherer([Movie(1, 101, "Remade"), Movie(2, 102, "Remade")],
            new FakeWatchAggregator(unresolvedHistory:
            [
                new()
                {
                    Title = "Remade",
                    Year = 2020,
                    TmdbId = 102,
                },
            ]));

        var result = await gatherer.GatherAsync(Policy(), WatchAsOfUtc);

        AssertNoPlaysInLookback(result.Candidates[0]);
        AssertWatchUnavailable(result.Candidates[1]);
    }

    [Fact]
    public async Task GatherAsync_WithUnresolvedHistoryThatMatchesNoLibraryMovie_KeepsZeroPlaysWithoutAFailure()
    {
        var gatherer = CreateGatherer([Movie(1, 101), Movie(2, 102)],
            new FakeWatchAggregator(unresolvedHistory:
            [
                new()
                {
                    Title = "Deleted Movie",
                    Year = 2020,
                },
                new()
                {
                    Title = "Movie 1",
                    Year = 2010,
                },
            ]));

        var result = await gatherer.GatherAsync(Policy(), WatchAsOfUtc);

        Assert.Empty(result.Failures);
        Assert.All(result.Candidates, AssertNoPlaysInLookback);
    }

    [Fact]
    public async Task GatherAsync_WithUnresolvedHistoryWithoutATitle_LeavesEveryMovieFromThatYearUnavailable()
    {
        var gatherer = CreateGatherer([Movie(1, 101, year: 2020), Movie(2, 102, year: 2021), Movie(3, 103, year: 1990)],
            new FakeWatchAggregator(unresolvedHistory:
            [
                new()
                {
                    Year = 2020,
                },
            ]));

        var result = await gatherer.GatherAsync(Policy(), WatchAsOfUtc);

        AssertWatchUnavailable(result.Candidates[0]);
        AssertWatchUnavailable(result.Candidates[1]);
        AssertNoPlaysInLookback(result.Candidates[2]);
    }

    [Fact]
    public void CleanarrApplicationOptions_RejectsNonPositiveDebugLimit()
    {
        var options = new CleanarrApplicationOptions();

        Assert.Throws<ArgumentOutOfRangeException>(() => options.DebugItemLimit = 0);
        Assert.Throws<ArgumentOutOfRangeException>(() => options.DebugItemLimit = -1);
    }

    [Fact]
    public void CleanarrApplicationOptions_RejectsNonPositiveTmdbCacheFreshness()
    {
        var options = new CleanarrApplicationOptions();

        Assert.Throws<ArgumentOutOfRangeException>(() => options.TmdbMetadataCacheFreshnessThreshold = TimeSpan.Zero);

        Assert.Throws<ArgumentOutOfRangeException>(() =>
            options.TmdbMetadataCacheFreshnessThreshold = TimeSpan.FromDays(-1));
    }

    private static readonly DateTimeOffset SeerrNow = new(2026, 8, 3, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task Seerr_UnconfiguredWithTheRuleOff_RecordsNothingAndAddsNoTimestamp()
    {
        var seerr = new FakeSeerrRequestHistoryProvider();

        var result = await CreateGatherer([Movie(1, 101)], seerr).GatherAsync(Policy(), SeerrNow);

        Assert.Empty(result.Failures);
        Assert.Empty(seerr.Calls);
        var candidate = Assert.Single(result.Candidates);
        Assert.Null(candidate.Input!.Requests);
        Assert.False(candidate.SourceDataTimestamps.ContainsKey(RankingInputGatherer.SourceNames.Seerr));

        var protection = new ProtectionEvaluator().Evaluate(candidate.Input,
            Policy(),
            new ProtectionPolicy(),
            SeerrNow);

        Assert.DoesNotContain(protection.Findings, finding => finding.Reason == ProtectionReason.MissingRequiredData);
    }

    [Fact]
    public async Task Seerr_UnconfiguredWithTheRuleOn_RecordsABlockingFailureAndLeavesRequestsNull()
    {
        var seerr = new FakeSeerrRequestHistoryProvider();

        var result = await CreateGatherer([Movie(1, 101), Movie(2, 102)], seerr).GatherAsync(RuleOn(), SeerrNow);

        var failure = Assert.Single(result.Failures);
        Assert.Equal("Seerr", failure.Source);
        Assert.Equal(SourceFailureSeverity.Blocking, failure.Severity);
        Assert.Equal("Seerr is not configured, so request protection cannot be verified.", failure.ErrorMessage);
        Assert.Empty(seerr.Calls);

        Assert.All(result.Candidates,
            candidate =>
            {
                Assert.Null(candidate.Input!.Requests);
                Assert.Null(candidate.SourceDataTimestamps[failure.Source]);
            });
    }

    public static TheoryData<Exception> SeerrFailures() =>
    [
        new HttpRequestException("Seerr request failed with HTTP 503."),
        new InvalidDataException("Seerr request history changed while paging."),
        new SeerrRateLimitExceededException(null),
    ];

    [Theory]
    [MemberData(nameof(SeerrFailures))]
    public async Task Seerr_ReadFailure_IsRecordedAndTheRunContinues(Exception exception)
    {
        var seerr = FakeSeerrRequestHistoryProvider.Healthy();
        seerr.Failure = exception;

        var result = await CreateGatherer([Movie(1, 101)], seerr).GatherAsync(RuleOn(), SeerrNow);

        Assert.True(result.InventoryAvailable);
        var failure = Assert.Single(result.Failures);
        Assert.Equal(RankingInputGatherer.SourceNames.Seerr, failure.Source);
        Assert.Equal(exception.Message, failure.ErrorMessage);
        var candidate = Assert.Single(result.Candidates);
        Assert.Null(candidate.Input!.Requests);

        // The failure source is the timestamp key, so the ranking page can list the affected movies.
        Assert.True(candidate.SourceDataTimestamps.TryGetValue(failure.Source, out var timestamp));
        Assert.Null(timestamp);
    }

    [Theory]
    [InlineData(true, SourceFailureSeverity.Blocking)]
    [InlineData(false, SourceFailureSeverity.Informational)]
    public async Task Seerr_ReadFailureSeverity_FollowsTheRule(bool ruleOn, SourceFailureSeverity expected)
    {
        var seerr = FakeSeerrRequestHistoryProvider.Healthy();
        seerr.Failure = new HttpRequestException("Seerr is unreachable.");

        var result = await CreateGatherer([Movie(1, 101)], seerr)
            .GatherAsync(ruleOn
                    ? RuleOn()
                    : Policy(),
                SeerrNow);

        Assert.Equal(expected, Assert.Single(result.Failures).Severity);
    }

    [Fact]
    public async Task Seerr_UnexpectedExceptionText_NeverReachesTheFailure()
    {
        var seerr = FakeSeerrRequestHistoryProvider.Healthy();
        seerr.Failure = new ArgumentException("Synthetic Requester A leaked into a message.");

        var result = await CreateGatherer([Movie(1, 101)], seerr).GatherAsync(RuleOn(), SeerrNow);

        Assert.Equal("Seerr request history could not be read.", Assert.Single(result.Failures).ErrorMessage);
    }

    [Fact]
    public async Task Seerr_CallerCancellation_Propagates()
    {
        using var cts = new CancellationTokenSource();
        var seerr = FakeSeerrRequestHistoryProvider.Healthy();
        seerr.OnRead = cts.Cancel;

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            CreateGatherer([Movie(1, 101)], seerr).GatherAsync(RuleOn(), SeerrNow, cancellationToken: cts.Token));
    }

    [Fact]
    public async Task Seerr_Configured_ReadsTheFullHistoryEvenWithTheRuleOff()
    {
        var seerr = FakeSeerrRequestHistoryProvider.Healthy(
            FakeSeerrRequestHistoryProvider.Movie(1, 101, SeerrNow.AddDays(-400), requesterId: 3),
            FakeSeerrRequestHistoryProvider.Movie(2, 101, SeerrNow.AddDays(-10), requesterId: 4),
            FakeSeerrRequestHistoryProvider.Movie(3, 102, SeerrNow.AddDays(-5), SeerrRequestState.Declined));

        seerr.RetrievedUtc = SeerrNow.AddMinutes(3);

        var result = await CreateGatherer([Movie(1, 101), Movie(2, 102)], seerr).GatherAsync(Policy(), SeerrNow);

        Assert.Empty(result.Failures);
        Assert.Equal([null], seerr.Calls);
        var requested = result.Candidates.Single(c => c.Input!.Identity.TmdbId == 101);
        Assert.Equal(new RequestHistorySummary(2, SeerrNow.AddDays(-10), SeerrNow), requested.Input!.Requests);
        Assert.Equal(4, requested.LatestRequester!.Id);
        Assert.Equal(SeerrNow, requested.SourceDataTimestamps[RankingInputGatherer.SourceNames.Seerr]);
        var declinedOnly = result.Candidates.Single(c => c.Input!.Identity.TmdbId == 102);
        Assert.Equal(0, declinedOnly.Input!.Requests!.RequestCount);
        Assert.Null(declinedOnly.LatestRequester);
    }

    [Fact]
    public async Task Seerr_FailureMessages_NeverNameARequester()
    {
        var seerr = FakeSeerrRequestHistoryProvider.Healthy(
            FakeSeerrRequestHistoryProvider.Movie(1, 101, SeerrNow.AddDays(-1)));

        var healthy = await CreateGatherer([Movie(1, 101)], seerr).GatherAsync(RuleOn(), SeerrNow);
        seerr.Failure = new HttpRequestException("Seerr request failed with HTTP 500.");
        var failed = await CreateGatherer([Movie(1, 101)], seerr).GatherAsync(RuleOn(), SeerrNow);

        Assert.All(healthy.Failures.Concat(failed.Failures),
            failure => Assert.DoesNotContain("Synthetic Requester", failure.ErrorMessage, StringComparison.Ordinal));
    }

    private static ScoringPolicyContext RuleOn() =>
        Policy() with
        {
            ProtectRecentlyRequestedMovies = true,
        };

    [Fact]
    public async Task GatherAsync_KeepsRadarrsFolderAndFilePathBesideTheInputForStorageAllocation()
    {
        var movie = Movie(1, 101);

        var withLocation = new RadarrMovie
        {
            Id = movie.Id,
            Title = movie.Title,
            Year = movie.Year,
            TmdbId = movie.TmdbId,
            Added = movie.Added,
            Path = "/remote/movies/Sample Film A (2020)",
            HasFile = true,
            MovieFile = new()
            {
                Size = 10,
                DateAdded = movie.Added,
                Path = "/remote/movies/Sample Film A (2020)/a.mkv",
            },
        };

        var result = await CreateGatherer([withLocation], new FakeSeerrRequestHistoryProvider())
            .GatherAsync(Policy(), WatchAsOfUtc);

        var location = Assert.Single(result.Candidates).StorageLocation;
        Assert.NotNull(location);
        Assert.Equal("/remote/movies/Sample Film A (2020)", location.FolderPath);
        Assert.Equal(["/remote/movies/Sample Film A (2020)/a.mkv"], location.FilePaths);
    }

    private static RankingInputGatherer CreateGatherer(
        IReadOnlyList<RadarrMovie> movies,
        FakeSeerrRequestHistoryProvider seerr) =>
        new(new FakeInventory(movies),
            new FakeImportListProvider(new HashSet<int>()),
            new FakeWatchAggregator(),
            new FakeMetadataProvider(),
            seerr);

    private static RankingInputGatherer CreateGatherer(
        IReadOnlyList<RadarrMovie> movies,
        IRadarrImportListProvider importLists) =>
        new(new FakeInventory(movies),
            importLists,
            new FakeWatchAggregator(),
            new FakeMetadataProvider(),
            new FakeSeerrRequestHistoryProvider());

    private static RankingInputGatherer CreateGatherer(
        IReadOnlyList<RadarrMovie> movies,
        FakeWatchAggregator watch) =>
        new(new FakeInventory(movies),
            new FakeImportListProvider(new HashSet<int>()),
            watch,
            new FakeMetadataProvider(),
            new FakeSeerrRequestHistoryProvider());

    private static RadarrMovie Movie(
        int id,
        int tmdbId,
        string? title = null,
        int year = 2020,
        string? originalTitle = null,
        params string[] alternateTitles) =>
        new()
        {
            Id = id,
            Title = title ?? $"Movie {id}",
            Year = year,
            OriginalTitle = originalTitle,
            AlternateTitles = [.. alternateTitles.Select(alternate => new RadarrAlternateTitle { Title = alternate })],
            TmdbId = tmdbId,
            Added = WatchAsOfUtc.AddYears(-1),
        };

    private static void AssertWatchUnavailable(RankingCandidate candidate)
    {
        Assert.Null(candidate.Input!.Watch);
        Assert.Null(candidate.SourceDataTimestamps[RankingInputGatherer.SourceNames.Tautulli]);

        var protection = new ProtectionEvaluator().Evaluate(candidate.Input,
            Policy(),
            new ProtectionPolicy(),
            WatchAsOfUtc);

        Assert.Contains(protection.Findings,
            finding => finding.Reason == ProtectionReason.MissingRequiredData &&
                       finding.Explanation.StartsWith("Watch activity data is unavailable", StringComparison.Ordinal));
    }

    private static void AssertNoPlaysInLookback(RankingCandidate candidate)
    {
        Assert.Equal(0,
            candidate
                .Input!
                .Watch!
                .TotalPlaysInLookback);

        Assert.Equal(WatchAsOfUtc, candidate.SourceDataTimestamps[RankingInputGatherer.SourceNames.Tautulli]);
    }

    private static ScoringPolicyContext Policy(bool protectRadarrListMovies = true) =>
        new()
        {
            ProtectRadarrListMovies = protectRadarrListMovies,
            PolicyVersion = 1,
            PostReleaseGracePeriod = TimeSpan.Zero,
            WatchLookbackWindow = TimeSpan.FromDays(30),
            DataFreshnessThreshold = TimeSpan.FromDays(1),
            RecentlyAddedGracePeriod = TimeSpan.Zero,
            FreeSpaceBufferBytes = 0,
        };

    private sealed class FakeInventory(IReadOnlyList<RadarrMovie> movies, Exception? exception = null)
        : IRadarrInventoryProvider
    {
        public Task<IReadOnlyList<RadarrMovie>> GetMoviesAsync(CancellationToken cancellationToken = default) =>
            exception is null
                ? Task.FromResult(movies)
                : Task.FromException<IReadOnlyList<RadarrMovie>>(exception);
    }

    private sealed class FakeWatchAggregator(
        IReadOnlyDictionary<int, MovieWatchAggregate>? aggregates = null,
        IReadOnlyList<UnresolvedMovieWatchHistory>? unresolvedHistory = null,
        Exception? exception = null
    ) : ITautulliWatchAggregator
    {
        public Task<MovieWatchAggregation> AggregateAsync(
            ScoringPolicyContext policy,
            DateTimeOffset asOfUtc,
            CancellationToken cancellationToken = default) =>
            exception is null
                ? Task.FromResult(new MovieWatchAggregation
                {
                    Aggregates = aggregates ?? new Dictionary<int, MovieWatchAggregate>(),
                    UnresolvedHistory = unresolvedHistory ?? [],
                })
                : Task.FromException<MovieWatchAggregation>(exception);
    }

    private sealed class FakeImportListProvider(IReadOnlySet<int> tmdbIds, Exception? exception = null)
        : IRadarrImportListProvider
    {
        public int CallCount { get; private set; }

        public Task<IReadOnlySet<int>> GetListedTmdbIdsAsync(CancellationToken cancellationToken = default)
        {
            CallCount++;

            return exception is null
                ? Task.FromResult(tmdbIds)
                : Task.FromException<IReadOnlySet<int>>(exception);
        }
    }

    private sealed class FakeMetadataProvider : ITmdbMovieMetadataProvider
    {
        public Exception? Failure { get; init; }

        public List<int> RequestedMovieIds { get; } = [];

        public Task<MovieCredits> GetCreditsAsync(int tmdbMovieId, CancellationToken cancellationToken = default)
        {
            RequestedMovieIds.Add(tmdbMovieId);

            if (Failure is not null)
                return Task.FromException<MovieCredits>(Failure);

            return Task.FromResult(new MovieCredits
            {
                People = [],
                ProductionCompanyTmdbIds = [],
            });
        }
    }
}
