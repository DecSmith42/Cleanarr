namespace Cleanarr.Persistence.Tests;

public sealed class RankingSnapshotRepositoryTests : IDisposable
{
    private readonly SqliteDatabaseFixture _fixture = new();

    public void Dispose() =>
        _fixture.Dispose();

    private RankingSnapshotRepository CreateRepository() =>
        new(_fixture.CreateContext());

    [Fact]
    public async Task GetLatestAsync_WhenNoSnapshotsSaved_ReturnsEmpty()
    {
        var repository = CreateRepository();

        var result = await repository.GetLatestAsync();

        Assert.Empty(result);
    }

    [Fact]
    public async Task SaveAsync_ThenGetLatestAsync_RoundTripsFullSnapshot()
    {
        var repository = CreateRepository();
        var runId = Guid.NewGuid();
        var calculatedAt = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

        var rankable = new RankingSnapshot
        {
            RunId = runId,
            Movie = new()
            {
                TmdbId = 603,
                ImdbId = "tt0133093",
                RadarrId = 10,
                PlexRatingKey = "pk-1",
            },
            MovieTitle = "The Matrix",
            ReleaseYear = 1999,
            People =
            [
                new()
                {
                    TmdbPersonId = 6384,
                    DisplayName = "Keanu Reeves",
                    Role = CreditRole.Cast,
                },
                new()
                {
                    TmdbPersonId = 9340,
                    DisplayName = "The Wachowskis",
                    Role = CreditRole.Director,
                },
            ],
            Eligibility = EligibilityResult.Eligible(),
            Protection = ProtectionResult.NotProtected(),
            Score = new()
            {
                PolicyVersion = 1,
                CalculatedAtUtc = calculatedAt,
                Contributions =
                [
                    new()
                    {
                        RuleId = "critic-rating",
                        DisplayName = "Critic rating",
                        NormalizedValue = 0.2,
                        Weight = 1.0,
                        Explanation = "Low critic score",
                    },
                ],
            },
            ReclaimableBytes = 12_000_000_000,
            LastWatchedUtc = new DateTimeOffset(2025, 6, 15, 8, 30, 0, TimeSpan.Zero),
            DistinctViewersInLookback = 3,
            SourceDataTimestamps = new Dictionary<string, DateTimeOffset?>
            {
                ["Radarr"] = calculatedAt,
                ["Tautulli"] = null,
            },
            PolicyVersion = 1,
            CalculatedAtUtc = calculatedAt,
        };

        var protectedSnapshot = new RankingSnapshot
        {
            RunId = runId,
            Movie = new()
            {
                TmdbId = 27205,
            },
            Eligibility = EligibilityResult.Eligible(),
            Protection = ProtectionResult.Protect(new ProtectionFinding
            {
                Reason = ProtectionReason.RadarrList,
                Explanation = "Present on an enabled Radarr import list.",
            }),
            Score = null,
            ReclaimableBytes = null,
            SourceDataTimestamps = new Dictionary<string, DateTimeOffset?>(),
            PolicyVersion = 1,
            CalculatedAtUtc = calculatedAt,
        };

        await AddCompletedRunAsync(runId, calculatedAt);
        await repository.SaveAsync(runId, [rankable, protectedSnapshot]);

        var freshRepository = CreateRepository();
        var latest = await freshRepository.GetLatestAsync();

        Assert.Equal(2, latest.Count);

        var reloadedRankable = Assert.Single(latest, s => s.Movie.TmdbId == 603);
        Assert.True(reloadedRankable.IsRankable);
        Assert.Equal("tt0133093", reloadedRankable.Movie.ImdbId);
        Assert.Equal("The Matrix", reloadedRankable.MovieTitle);
        Assert.Equal(1999, reloadedRankable.ReleaseYear);

        Assert.Collection(reloadedRankable.People,
            credit =>
            {
                Assert.Equal(6384, credit.TmdbPersonId);
                Assert.Equal("Keanu Reeves", credit.DisplayName);
                Assert.Equal(CreditRole.Cast, credit.Role);
            },
            credit =>
            {
                Assert.Equal(9340, credit.TmdbPersonId);
                Assert.Equal("The Wachowskis", credit.DisplayName);
                Assert.Equal(CreditRole.Director, credit.Role);
            });

        Assert.Equal(12_000_000_000, reloadedRankable.ReclaimableBytes);
        Assert.Equal(new DateTimeOffset(2025, 6, 15, 8, 30, 0, TimeSpan.Zero), reloadedRankable.LastWatchedUtc);
        Assert.Equal(3, reloadedRankable.DistinctViewersInLookback);
        Assert.NotNull(reloadedRankable.Score);
        var contribution = Assert.Single(reloadedRankable.Score.Contributions);
        Assert.Equal("critic-rating", contribution.RuleId);
        Assert.Equal(0.2, contribution.NormalizedValue);
        Assert.Equal(calculatedAt, reloadedRankable.SourceDataTimestamps["Radarr"]);
        Assert.Null(reloadedRankable.SourceDataTimestamps["Tautulli"]);

        var reloadedProtected = Assert.Single(latest, s => s.Movie.TmdbId == 27205);
        Assert.False(reloadedProtected.IsRankable);
        Assert.True(reloadedProtected.Protection.IsProtected);
        Assert.Equal(ProtectionReason.RadarrList, reloadedProtected.Protection.Findings[0].Reason);
        Assert.Null(reloadedProtected.Score);
        Assert.Null(reloadedProtected.LastWatchedUtc);
        Assert.Null(reloadedProtected.DistinctViewersInLookback);
    }

    [Fact]
    public async Task
        SaveAsync_ThenGetLatestAsync_RoundTripsWatchActivityAcrossAllStatesAndPreservesRecommendationEligibility()
    {
        var repository = CreateRepository();
        var runId = Guid.NewGuid();
        var calculatedAt = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        var lastWatchedUtc = new DateTimeOffset(2025, 12, 25, 20, 0, 0, TimeSpan.Zero);

        RankingSnapshot CreateRankableSnapshot(int tmdbId, DateTimeOffset? lastWatched, int? distinctViewers)
        {
            return new()
            {
                RunId = runId,
                Movie = new()
                {
                    TmdbId = tmdbId,
                },
                Eligibility = EligibilityResult.Eligible(),
                Protection = ProtectionResult.NotProtected(),
                Score = new()
                {
                    PolicyVersion = 1,
                    CalculatedAtUtc = calculatedAt,
                    Contributions = [],
                },
                ReclaimableBytes = 1_000_000_000,
                LastWatchedUtc = lastWatched,
                DistinctViewersInLookback = distinctViewers,
                SourceDataTimestamps = new Dictionary<string, DateTimeOffset?>(),
                PolicyVersion = 1,
                CalculatedAtUtc = calculatedAt,
            };
        }

        // Watch data entirely unavailable: both fields null.
        var unavailable = CreateRankableSnapshot(1, null, null);

        // Never watched: a known, distinct state - zero viewers but no last-watched instant.
        var neverWatched = CreateRankableSnapshot(2, null, 0);

        // Watched: both a last-watched instant and a positive viewer count.
        var watched = CreateRankableSnapshot(3, lastWatchedUtc, 5);

        await AddCompletedRunAsync(runId, calculatedAt);
        await repository.SaveAsync(runId, [unavailable, neverWatched, watched]);

        var latest = await repository.GetLatestAsync();
        Assert.Equal(3, latest.Count);

        var reloadedUnavailable = Assert.Single(latest, s => s.Movie.TmdbId == 1);
        Assert.Null(reloadedUnavailable.LastWatchedUtc);
        Assert.Null(reloadedUnavailable.DistinctViewersInLookback);

        var reloadedNeverWatched = Assert.Single(latest, s => s.Movie.TmdbId == 2);
        Assert.Null(reloadedNeverWatched.LastWatchedUtc);
        Assert.Equal(0, reloadedNeverWatched.DistinctViewersInLookback);

        var reloadedWatched = Assert.Single(latest, s => s.Movie.TmdbId == 3);
        Assert.Equal(lastWatchedUtc, reloadedWatched.LastWatchedUtc);
        Assert.Equal(5, reloadedWatched.DistinctViewersInLookback);

        // The selector conservatively excludes a rankable snapshot whose distinct-viewer count is
        // unknown, but must select both the never-watched and watched candidates once round-tripped.
        var selector = new StorageRecommendationSelector();
        var recommendations = selector.Select(latest, 0, long.MaxValue, calculatedAt);

        var selectedTmdbIds = recommendations
            .Items
            .Select(i => i.Movie.TmdbId)
            .ToHashSet();

        Assert.DoesNotContain(1, selectedTmdbIds);
        Assert.Contains(2, selectedTmdbIds);
        Assert.Contains(3, selectedTmdbIds);
    }

    [Fact]
    public async Task GetLatestAsync_ReturnsOnlyMostRecentRun()
    {
        var repository = CreateRepository();
        var olderRun = Guid.NewGuid();
        var newerRun = Guid.NewGuid();

        await AddCompletedRunAsync(olderRun, new(2025, 1, 1, 0, 0, 0, TimeSpan.Zero));

        await repository.SaveAsync(olderRun,
            [CreateMinimalSnapshot(olderRun, 1, new(2025, 1, 1, 0, 0, 0, TimeSpan.Zero))]);

        await AddCompletedRunAsync(newerRun, new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));

        await repository.SaveAsync(newerRun,
            [CreateMinimalSnapshot(newerRun, 2, new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero))]);

        var latest = await repository.GetLatestAsync();

        var snapshot = Assert.Single(latest);
        Assert.Equal(2, snapshot.Movie.TmdbId);
        Assert.Equal(newerRun, snapshot.RunId);
    }

    [Fact]
    public async Task SaveAsync_CalledTwiceForSameRun_ReplacesPreviousSnapshotsAtomically()
    {
        var repository = CreateRepository();
        var runId = Guid.NewGuid();
        var calculatedAt = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

        await AddCompletedRunAsync(runId, calculatedAt);
        await repository.SaveAsync(runId, [CreateMinimalSnapshot(runId, 1, calculatedAt)]);
        await repository.SaveAsync(runId, [CreateMinimalSnapshot(runId, 2, calculatedAt)]);

        var latest = await repository.GetLatestAsync();

        var snapshot = Assert.Single(latest);
        Assert.Equal(2, snapshot.Movie.TmdbId);
    }

    [Fact]
    public async Task GetLatestAsync_IgnoresSnapshotsFromNewerIncompleteRuns()
    {
        var repository = CreateRepository();
        var completedRun = Guid.NewGuid();
        var runningRun = Guid.NewGuid();
        var failedRun = Guid.NewGuid();
        var completedAt = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

        await AddCompletedRunAsync(completedRun, completedAt);
        await AddRunAsync(runningRun, completedAt.AddDays(1), RankingRunStatus.Running);
        await AddRunAsync(failedRun, completedAt.AddDays(2), RankingRunStatus.Failed);

        await repository.SaveAsync(completedRun, [CreateMinimalSnapshot(completedRun, 1, completedAt)]);
        await repository.SaveAsync(runningRun, [CreateMinimalSnapshot(runningRun, 2, completedAt.AddDays(1))]);
        await repository.SaveAsync(failedRun, [CreateMinimalSnapshot(failedRun, 3, completedAt.AddDays(2))]);

        var latest = await repository.GetLatestAsync();

        var snapshot = Assert.Single(latest);
        Assert.Equal(1, snapshot.Movie.TmdbId);
        Assert.Equal(completedRun, snapshot.RunId);
    }

    [Fact]
    public async Task GetLatestForMovieAsync_ReturnsTheMovieFromTheLatestCompletedRunOnly()
    {
        var repository = CreateRepository();
        var olderRun = Guid.NewGuid();
        var newerRun = Guid.NewGuid();
        var runningRun = Guid.NewGuid();
        var newerAt = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

        await AddCompletedRunAsync(olderRun, newerAt.AddDays(-1));
        await AddCompletedRunAsync(newerRun, newerAt);
        await AddRunAsync(runningRun, newerAt.AddDays(1), RankingRunStatus.Running);

        await repository.SaveAsync(olderRun,
            [CreateMinimalSnapshot(olderRun, 1, newerAt.AddDays(-1)), CreateMinimalSnapshot(olderRun, 2, newerAt.AddDays(-1))]);

        var lastWatched = newerAt.AddDays(-40);

        await repository.SaveAsync(newerRun,
        [
            CreateMinimalSnapshot(newerRun, 1, newerAt) with
            {
                Movie = new()
                {
                    TmdbId = 1,
                    RadarrId = 42,
                },
                LastWatchedUtc = lastWatched,
                DistinctViewersInLookback = 2,
                SourceDataTimestamps = new Dictionary<string, DateTimeOffset?>
                {
                    ["Tautulli"] = newerAt,
                    ["Tmdb"] = null,
                },
            },
        ]);

        await repository.SaveAsync(runningRun, [CreateMinimalSnapshot(runningRun, 1, newerAt.AddDays(1))]);

        var latest = await repository.GetLatestForMovieAsync(1);
        var droppedFromLatestRun = await repository.GetLatestForMovieAsync(2);

        // Deletion revalidation reads these fields from the snapshot.
        Assert.NotNull(latest);
        Assert.Equal(newerRun, latest.RunId);
        Assert.Equal(newerAt, latest.CalculatedAtUtc);
        Assert.Equal(42, latest.Movie.RadarrId);
        Assert.Equal(lastWatched, latest.LastWatchedUtc);
        Assert.Equal(2, latest.DistinctViewersInLookback);
        Assert.Equal(newerAt, latest.SourceDataTimestamps["Tautulli"]);
        Assert.Null(latest.SourceDataTimestamps["Tmdb"]);
        Assert.Null(droppedFromLatestRun);
    }

    [Fact]
    public async Task GetLatestForMovieAsync_WhenNoRunHasCompleted_ReturnsNull()
    {
        var repository = CreateRepository();
        var runningRun = Guid.NewGuid();
        var startedAt = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

        await AddRunAsync(runningRun, startedAt, RankingRunStatus.Running);
        await repository.SaveAsync(runningRun, [CreateMinimalSnapshot(runningRun, 1, startedAt)]);

        Assert.Null(await repository.GetLatestForMovieAsync(1));
    }

    private Task AddCompletedRunAsync(Guid runId, DateTimeOffset startedUtc) =>
        AddRunAsync(runId, startedUtc, RankingRunStatus.Completed);

    private async Task AddRunAsync(Guid runId, DateTimeOffset startedUtc, RankingRunStatus status)
    {
        await using var context = _fixture.CreateContext();

        context.RankingRuns.Add(new()
        {
            Id = runId,
            StartedUtc = startedUtc,
            CompletedUtc = status == RankingRunStatus.Running
                ? null
                : startedUtc.AddMinutes(1),
            Status = status.ToString(),
            PolicyVersion = 1,
        });

        await context.SaveChangesAsync();
    }

    private static RankingSnapshot CreateMinimalSnapshot(Guid runId, int tmdbId, DateTimeOffset calculatedAt) =>
        new()
        {
            RunId = runId,
            Movie = new()
            {
                TmdbId = tmdbId,
            },
            Eligibility = EligibilityResult.Eligible(),
            Protection = ProtectionResult.NotProtected(),
            Score = null,
            ReclaimableBytes = null,
            SourceDataTimestamps = new Dictionary<string, DateTimeOffset?>(),
            PolicyVersion = 1,
            CalculatedAtUtc = calculatedAt,
        };
}
