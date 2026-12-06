using System.Diagnostics.Metrics;
using System.Globalization;
using Cleanarr.Application.Diagnostics;
using Cleanarr.Application.Radarr;
using Cleanarr.Application.Ranking;
using Cleanarr.Application.Requests;
using Cleanarr.Application.Tests.Automation;
using Cleanarr.Application.Tests.Requests;
using Cleanarr.Application.Tmdb;
using Cleanarr.Application.Watch;
using Cleanarr.Domain.Eligibility;
using Cleanarr.Domain.Movies;
using Cleanarr.Domain.Protection;
using Cleanarr.Domain.Requests;
using Cleanarr.Domain.Scoring;
using Cleanarr.Domain.Scoring.Rules;
using Cleanarr.Radarr;
using Cleanarr.Seerr;
using Cleanarr.Seerr.Models;
using Cleanarr.Tautulli;
using Microsoft.Extensions.Logging;
using static Cleanarr.Application.Tests.Requests.FakeSeerrRequestHistoryProvider;

namespace Cleanarr.Application.Tests.Ranking;

/// <summary>Design 09 §6.1, §6.3, §6.4 and §12.3: movie gathering for the requester rule.</summary>
public sealed class RequesterWatchGatheringTests
{
    private static readonly DateTimeOffset Now = new(2026, 8, 3, 12, 0, 0, TimeSpan.Zero);

    // Synthetic IDs, chosen so a leak is easy to find in any text.
    private const int RequesterA = 71_717;
    private const int RequesterB = 72_727;
    private const long PlexA = 81_818_181;
    private const long PlexB = 82_828_282;
    private const string NameA = "Synthetic Requester Alpha";
    private const string NameB = "Synthetic Requester Beta";

    [Fact]
    public async Task RuleOff_ReadsNoUserList_AndLeavesEverySummaryNull()
    {
        var harness = new Harness();

        var result = await harness.GatherAsync(requesterWatchEnabled: false);

        Assert.Equal(0, harness.Accounts.SeerrCalls);
        Assert.Equal(0, harness.Accounts.TautulliCalls);
        Assert.All(result.Candidates, candidate => Assert.Null(candidate.Input!.RequesterWatch));
        Assert.All(result.Candidates,
            candidate =>
            {
                Assert.False(candidate.SourceDataTimestamps.ContainsKey(RequesterWatchFailures.SeerrUsersSource));
                Assert.False(candidate.SourceDataTimestamps.ContainsKey(RequesterWatchFailures.TautulliUsersSource));
            });

        Assert.Empty(result.Failures);
    }

    [Fact]
    public async Task RuleOn_BuildsEachMoviesSummaryFromItsRequestersAndPlays()
    {
        var harness = new Harness();

        var result = await harness.GatherAsync();

        Assert.Equal(1, harness.Accounts.SeerrCalls);
        Assert.Equal(1, harness.Accounts.TautulliCalls);
        Assert.Empty(result.Failures);

        // Movie 101: A watched, B did not. Movie 102: only B requested and did not play it. Movie 103: no request.
        Assert.Equal(new() { Requesters = 2, Watched = 1, NotWatched = 1 }, Summary(result, 101));
        Assert.Equal(new() { Requesters = 1, NotWatched = 1 }, Summary(result, 102));
        Assert.Equal(RequesterWatchSummary.NotRequested, Summary(result, 103));

        Assert.All(result.Candidates,
            candidate =>
            {
                Assert.Equal(Now, candidate.SourceDataTimestamps[RequesterWatchFailures.SeerrUsersSource]);
                Assert.Equal(Now, candidate.SourceDataTimestamps[RequesterWatchFailures.TautulliUsersSource]);
            });
    }

    [Fact]
    public async Task SeerrUserListFailure_IsBlocking_LeavesRequestedMoviesNull_AndScoresUnrequestedOnes()
    {
        var harness = new Harness();
        harness.Accounts.SeerrFailure = new HttpRequestException("Seerr user page failed with HTTP 500.");

        var result = await harness.GatherAsync();

        var failure = Assert.Single(result.Failures);
        Assert.Equal(RequesterWatchFailures.SeerrUsersSource, failure.Source);
        Assert.Equal("Seerr user list unavailable.", failure.ErrorMessage);
        Assert.Equal(SourceFailureSeverity.Blocking, failure.Severity);

        Assert.Null(Summary(result, 101));
        Assert.Null(Summary(result, 102));
        Assert.Equal(RequesterWatchSummary.NotRequested, Summary(result, 103));

        // The failure source is the timestamp key, so the ranking page lists exactly the requested movies.
        Assert.Null(Candidate(result, 101).SourceDataTimestamps[failure.Source]);
        Assert.Null(Candidate(result, 102).SourceDataTimestamps[failure.Source]);
        Assert.Equal(Now, Candidate(result, 103).SourceDataTimestamps[failure.Source]);

        var scored = Aggregate(Candidate(result, 103));
        Assert.True(scored.CanScore);
        Assert.False(Aggregate(Candidate(result, 101)).CanScore);
    }

    [Fact]
    public async Task SeerrPermissionFailure_HasItsOwnFixedText()
    {
        var harness = new Harness();
        harness.Accounts.SeerrFailure = new InvalidDataException(SeerrMessages.CannotReadUserPlexAccounts);

        var result = await harness.GatherAsync();

        Assert.Equal(
            "Seerr API key cannot read users' Plex accounts; it needs the Admin or Manage Users permission.",
            Assert.Single(result.Failures).ErrorMessage);
    }

    [Fact]
    public async Task TautulliUserListFailure_IsBlocking_LeavesRequestedMoviesNull_AndScoresUnrequestedOnes()
    {
        var harness = new Harness();
        harness.Accounts.TautulliFailure = new InvalidDataException("Tautulli returned an empty user list.");

        var result = await harness.GatherAsync();

        var failure = Assert.Single(result.Failures);
        Assert.Equal(RequesterWatchFailures.TautulliUsersSource, failure.Source);
        Assert.Equal("Tautulli user list unavailable.", failure.ErrorMessage);
        Assert.Equal(SourceFailureSeverity.Blocking, failure.Severity);
        Assert.Null(Summary(result, 101));
        Assert.Equal(RequesterWatchSummary.NotRequested, Summary(result, 103));
        Assert.Null(Candidate(result, 101).SourceDataTimestamps[failure.Source]);
        Assert.Equal(Now, Candidate(result, 101).SourceDataTimestamps[RequesterWatchFailures.SeerrUsersSource]);
    }

    [Fact]
    public async Task UnresolvedMovieHistory_LeavesTheSummaryNull()
    {
        var harness = new Harness
        {
            Unresolved = [new() { Title = "Movie 1", Year = 2020 }],
        };

        var result = await harness.GatherAsync();

        Assert.Null(Candidate(result, 101).Input!.Watch);
        Assert.Null(Summary(result, 101));
        Assert.NotNull(Summary(result, 102));
    }

    [Fact]
    public async Task APlayWithNoAccount_LeavesARequestedMovieNull_WithAFailure()
    {
        var harness = new Harness
        {
            UnattributedPlays = new HashSet<int> { 102, 103 },
        };

        var result = await harness.GatherAsync();

        Assert.Null(Summary(result, 102));
        Assert.NotNull(Summary(result, 101));

        // An unrequested movie has no requester to match, so its unattributed play does not matter.
        Assert.Equal(RequesterWatchSummary.NotRequested, Summary(result, 103));

        var failure = Assert.Single(result.Failures);
        Assert.Equal(RequesterWatchFailures.TautulliUsersSource, failure.Source);
        Assert.Equal("Some Tautulli plays carry no user, so the requester rule has insufficient data for 1 requested " +
                     "movie(s).",
            failure.ErrorMessage);

        Assert.Equal(SourceFailureSeverity.Blocking, failure.Severity);
        Assert.Null(Candidate(result, 102).SourceDataTimestamps[failure.Source]);
        Assert.Equal(Now, Candidate(result, 103).SourceDataTimestamps[failure.Source]);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task AFailedUserList_RecordsNoSecondUnattributedPlayFailure(bool seerrUsersFail, bool tautulliUsersFail)
    {
        var harness = new Harness
        {
            UnattributedPlays = new HashSet<int> { 102 },
        };

        if (seerrUsersFail)
            harness.Accounts.SeerrFailure = new InvalidDataException("synthetic");

        if (tautulliUsersFail)
            harness.Accounts.TautulliFailure = new InvalidDataException("synthetic");

        var result = await harness.GatherAsync();

        // The failed list already covers every requested movie; each source records exactly one failure.
        var failure = Assert.Single(result.Failures);
        Assert.Equal(seerrUsersFail
                ? RequesterWatchFailures.SeerrUsersSource
                : RequesterWatchFailures.TautulliUsersSource,
            failure.Source);

        Assert.Null(Summary(result, 102));

        // The unattributed play no longer marks the Tautulli source on its own when only the Seerr list failed.
        Assert.Equal(seerrUsersFail ? Now : null,
            Candidate(result, 102).SourceDataTimestamps[RequesterWatchFailures.TautulliUsersSource]);
    }

    [Fact]
    public async Task WatchUnavailable_LeavesEverySummaryNull()
    {
        var harness = new Harness
        {
            WatchFailure = new HttpRequestException("Tautulli is unreachable."),
        };

        var result = await harness.GatherAsync();

        Assert.All(result.Candidates, candidate => Assert.Null(candidate.Input!.RequesterWatch));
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
        var harness = new Harness();
        harness.Seerr.Failure = new HttpRequestException("Seerr is unreachable.");

        var result = await harness.GatherAsync(requesterRule, requestRule);

        var failure = Assert.Single(result.Failures);
        Assert.Equal(RankingInputGatherer.SourceNames.Seerr, failure.Source);
        Assert.Equal(expected, failure.Severity);

        // No history to match, so no user list is read and every summary is unavailable.
        Assert.Equal(0, harness.Accounts.SeerrCalls);
        Assert.All(result.Candidates, candidate => Assert.Null(candidate.Input!.RequesterWatch));
    }

    [Fact]
    public async Task SeerrNotConfigured_WithOnlyTheRequesterRule_IsABlockingFailure()
    {
        var harness = new Harness();
        harness.Seerr.IsConfigured = false;

        var result = await harness.GatherAsync();

        var failure = Assert.Single(result.Failures);
        Assert.Equal(RankingInputGatherer.SourceNames.Seerr, failure.Source);
        Assert.Equal("Seerr is not configured, so the requester watch signal cannot be computed.", failure.ErrorMessage);
        Assert.Equal(SourceFailureSeverity.Blocking, failure.Severity);
        Assert.All(result.Candidates, candidate => Assert.Null(candidate.Input!.RequesterWatch));
        Assert.All(result.Candidates, candidate => Assert.Null(candidate.SourceDataTimestamps[failure.Source]));
    }

    [Fact]
    public async Task MinimumRequestAge_ComesFromThePolicy()
    {
        var harness = new Harness();

        var result = await harness.GatherAsync(policy: Policy() with
        {
            RequesterWatchMinimumRequestAge = TimeSpan.FromDays(100),
        });

        // B requested movie 102 60 days ago, which is now too recent to count.
        Assert.Equal(new() { Requesters = 1, TooRecent = 1 }, Summary(result, 102));
    }

    /// <summary>
    ///     Design 09 §12.3: with synthetic names and IDs, no Seerr user ID, Plex account ID or name reaches a finding,
    ///     explanation, insufficient-data reason, source failure, log line or metric tag, on success or failure.
    /// </summary>
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task Privacy_NoUserIdOrNameReachesAnyOutput(bool seerrUsersFail, bool tautulliUsersFail)
    {
        var texts = new List<string>();

        // Other tests record to the same meter in parallel, so measurements are collected on their own.
        var measurements = new System.Collections.Concurrent.ConcurrentQueue<string>();
        using var listener = new MeterListener();

        listener.InstrumentPublished = (instrument, meterListener) =>
        {
            if (instrument.Meter == CleanarrTelemetry.Meter)
                meterListener.EnableMeasurementEvents(instrument);
        };

        listener.SetMeasurementEventCallback<long>((_, value, tags, _) => Record(value, tags));
        listener.SetMeasurementEventCallback<int>((_, value, tags, _) => Record(value, tags));
        listener.SetMeasurementEventCallback<double>((_, value, tags, _) => Record(value, tags));
        listener.Start();

        var logger = new CapturingLogger<RankingInputGatherer>();
        var harness = new Harness { Logger = logger };

        if (seerrUsersFail)
            harness.Accounts.SeerrFailure = new InvalidDataException($"{NameA} {RequesterA} {PlexA}");

        if (tautulliUsersFail)
            harness.Accounts.TautulliFailure = new InvalidDataException($"{NameB} {RequesterB} {PlexB}");

        var result = await harness.GatherAsync();

        foreach (var candidate in result.Candidates)
        {
            var aggregation = Aggregate(candidate);
            texts.AddRange(aggregation.InsufficientDataReasons);

            if (aggregation.Breakdown is { } breakdown)
                texts.AddRange(breakdown.Contributions.SelectMany(c => new[] { c.Explanation, c.DisplayName }));

            var protection = new ProtectionEvaluator().Evaluate(candidate.Input!, Policy(), new(), Now);
            texts.AddRange(protection.Findings.Select(f => f.Explanation));
            texts.AddRange(new EligibilityEvaluator().Evaluate(candidate.Input!, Now).Findings.Select(f => f.Explanation));
            texts.Add(candidate.Input!.RequesterWatch?.ToString() ?? string.Empty);
        }

        texts.AddRange(result.Failures.Select(f => $"{f.Source} {f.ErrorMessage}"));
        texts.AddRange(logger.Entries.Select(e => e.Message));
        listener.Dispose();
        texts.AddRange(measurements);

        Assert.Contains(logger.Entries, e => e.Level == LogLevel.Debug && e.Message.StartsWith("Requester watch"));

        var forbidden = new[]
        {
            RequesterA.ToString(CultureInfo.InvariantCulture), RequesterB.ToString(CultureInfo.InvariantCulture),
            PlexA.ToString(CultureInfo.InvariantCulture), PlexB.ToString(CultureInfo.InvariantCulture), NameA, NameB,
            "Synthetic Requester",
        };

        Assert.All(texts,
            text => Assert.DoesNotContain(forbidden, value => text.Contains(value, StringComparison.Ordinal)));

        void Record<T>(T value, ReadOnlySpan<KeyValuePair<string, object?>> tags)
        {
            measurements.Enqueue(Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty);

            foreach (var tag in tags)
                measurements.Enqueue($"{tag.Key}={tag.Value}");
        }
    }

    private static RankingCandidate Candidate(RankingInputGatheringResult result, int tmdbId) =>
        result.Candidates.Single(c => c.Input!.Identity.TmdbId == tmdbId);

    private static RequesterWatchSummary? Summary(RankingInputGatheringResult result, int tmdbId) =>
        Candidate(result, tmdbId)
            .Input!
            .RequesterWatch;

    private static ScoreAggregationResult Aggregate(RankingCandidate candidate) =>
        new ScoreAggregator([new RequesterUnwatchedScoringRule(), new DistinctViewersScoringRule()]).Aggregate(
            candidate.Input!,
            Policy(),
            [
                new() { RuleId = ScoringRuleIds.RequesterUnwatched, Weight = 1 },
                new() { RuleId = ScoringRuleIds.DistinctViewers, Weight = 1 },
            ],
            Now);

    private static ScoringPolicyContext Policy() =>
        new()
        {
            ProtectRadarrListMovies = false,
            PolicyVersion = 1,
            PostReleaseGracePeriod = TimeSpan.Zero,
            WatchLookbackWindow = TimeSpan.FromDays(365),
            DataFreshnessThreshold = TimeSpan.FromDays(1),
            RecentlyAddedGracePeriod = TimeSpan.Zero,
            FreeSpaceBufferBytes = 0,
        };

    private sealed class Harness
    {
        public FakeSeerrRequestHistoryProvider Seerr { get; } = Healthy(
            Movie(1, 101, Now.AddDays(-100), requester: NameA, requesterId: RequesterA),
            Movie(2, 101, Now.AddDays(-90), requester: NameB, requesterId: RequesterB),
            Movie(3, 102, Now.AddDays(-60), requester: NameB, requesterId: RequesterB));

        public FakeAccounts Accounts { get; } = new();

        public IReadOnlyList<UnresolvedMovieWatchHistory> Unresolved { get; init; } = [];

        public IReadOnlySet<int> UnattributedPlays { get; init; } = new HashSet<int>();

        public Exception? WatchFailure { get; init; }

        public ILogger<RankingInputGatherer>? Logger { get; init; }

        public Task<RankingInputGatheringResult> GatherAsync(
            bool requesterWatchEnabled = true,
            bool requestRule = false,
            ScoringPolicyContext? policy = null) =>
            new RankingInputGatherer(new Inventory([MovieRecord(1, 101), MovieRecord(2, 102), MovieRecord(3, 103)]),
                    new NoImportLists(),
                    new Watch(this),
                    new NoCredits(),
                    Seerr,
                    requesterAccounts: Accounts,
                    logger: Logger)
                .GatherAsync((policy ?? Policy()) with
                    {
                        ProtectRecentlyRequestedMovies = requestRule,
                    },
                    Now,
                    requesterWatchEnabled);

        private static RadarrMovie MovieRecord(int id, int tmdbId) =>
            new()
            {
                Id = id,
                Title = $"Movie {id}",
                Year = 2020,
                TmdbId = tmdbId,
                Added = Now.AddYears(-1),
            };

        private sealed class Watch(Harness harness) : ITautulliWatchAggregator
        {
            public Task<MovieWatchAggregation> AggregateAsync(
                ScoringPolicyContext policy,
                DateTimeOffset asOfUtc,
                CancellationToken cancellationToken = default) =>
                harness.WatchFailure is { } failure
                    ? Task.FromException<MovieWatchAggregation>(failure)
                    : Task.FromResult(new MovieWatchAggregation
                    {
                        // A played movie 101 once in the window.
                        Aggregates = new Dictionary<int, MovieWatchAggregate>
                        {
                            [101] = new(1, 1, asOfUtc.AddDays(-3), asOfUtc - policy.WatchLookbackWindow, asOfUtc, asOfUtc),
                        },
                        UnresolvedHistory = harness.Unresolved,
                        ViewerAccounts = new Dictionary<int, IReadOnlySet<long>>
                        {
                            [101] = new HashSet<long> { PlexA },
                        },
                        UnattributedPlayTmdbIds = harness.UnattributedPlays,
                    });
        }
    }

    internal sealed class FakeAccounts : IRequesterAccountSource
    {
        public int SeerrCalls { get; private set; }

        public int TautulliCalls { get; private set; }

        public Exception? SeerrFailure { get; set; }

        public Exception? TautulliFailure { get; set; }

        public Task<SeerrUserList> GetSeerrUsersAsync(CancellationToken cancellationToken = default)
        {
            SeerrCalls++;

            return SeerrFailure is { } failure
                ? Task.FromException<SeerrUserList>(failure)
                : Task.FromResult(new SeerrUserList([
                        new(RequesterA, SeerrUserKind.Plex, PlexA),
                        new(RequesterB, SeerrUserKind.Plex, PlexB),
                    ],
                    Now));
        }

        public Task<IReadOnlyList<TautulliUser>> GetTautulliUsersAsync(CancellationToken cancellationToken = default)
        {
            TautulliCalls++;

            return TautulliFailure is { } failure
                ? Task.FromException<IReadOnlyList<TautulliUser>>(failure)
                : Task.FromResult<IReadOnlyList<TautulliUser>>([new(PlexA, true), new(PlexB, true)]);
        }
    }

    private sealed class Inventory(IReadOnlyList<RadarrMovie> movies) : IRadarrInventoryProvider
    {
        public Task<IReadOnlyList<RadarrMovie>> GetMoviesAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(movies);
    }

    private sealed class NoImportLists : IRadarrImportListProvider
    {
        public Task<IReadOnlySet<int>> GetListedTmdbIdsAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlySet<int>>(new HashSet<int>());
    }

    private sealed class NoCredits : ITmdbMovieMetadataProvider
    {
        public Task<MovieCredits> GetCreditsAsync(int tmdbMovieId, CancellationToken cancellationToken = default) =>
            Task.FromResult(new MovieCredits
            {
                People = [],
                ProductionCompanyTmdbIds = [],
            });
    }
}
