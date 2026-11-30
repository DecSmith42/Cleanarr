namespace Cleanarr.Persistence.Tests;

/// <summary>Movie-side persistence of the Seerr request policy fields and snapshot request summaries.</summary>
public sealed class SeerrRequestPersistenceTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 11, 30, 0, 0, 0, TimeSpan.Zero);
    private readonly FrozenClock _clock = new(Now);
    private readonly SqliteDatabaseFixture _fixture = new();

    public void Dispose() =>
        _fixture.Dispose();

    [Fact]
    public async Task MoviePolicy_DefaultsOffWith90Days()
    {
        var policy = await new ScoringPolicyRepository(_fixture.CreateContext(), _clock).GetCurrentAsync();

        Assert.False(policy.ProtectRecentlyRequestedMovies);
        Assert.Equal(TimeSpan.FromDays(90), policy.RecentlyRequestedGracePeriod);
    }

    [Fact]
    public async Task MoviePolicy_FieldsRoundTrip_AndANewVersionKeepsThem()
    {
        var repository = new ScoringPolicyRepository(_fixture.CreateContext(), _clock);
        var defaults = await repository.GetCurrentAsync();

        await repository.SaveNewVersionAsync(defaults with
            {
                ProtectRecentlyRequestedMovies = true,
                RecentlyRequestedGracePeriod = TimeSpan.FromDays(30),
            },
            []);

        var saved = await repository.GetCurrentAsync();

        await repository.SaveNewVersionAsync(saved with
            {
                FreeSpaceBufferBytes = 1,
            },
            []);

        var current = await new ScoringPolicyRepository(_fixture.CreateContext(), _clock).GetCurrentAsync();
        Assert.Equal(3, current.PolicyVersion);
        Assert.True(current.ProtectRecentlyRequestedMovies);
        Assert.Equal(TimeSpan.FromDays(30), current.RecentlyRequestedGracePeriod);
    }

    [Fact]
    public async Task Snapshot_NullSummary_RoundTripsAsNull_WithAnUnavailableSeerrTimestamp()
    {
        var snapshot = Snapshot(1) with
        {
            SourceDataTimestamps = new Dictionary<string, DateTimeOffset?>
            {
                ["Seerr"] = null,
            },
        };

        var read = await SaveAndReadAsync(snapshot);

        Assert.Null(read.Requests);
        Assert.Null(read.SeerrLatestRequesterId);
        Assert.True(read.SourceDataTimestamps.ContainsKey("Seerr"));
        Assert.Null(read.SourceDataTimestamps["Seerr"]);
    }

    [Fact]
    public async Task Snapshot_ZeroCountSummary_RoundTripsSeparatelyFromNull()
    {
        var asOf = Now.AddMinutes(-5);

        var snapshot = Snapshot(2) with
        {
            Requests = new(0, null, asOf),
            SourceDataTimestamps = new Dictionary<string, DateTimeOffset?>
            {
                ["Seerr"] = asOf,
            },
        };

        var read = await SaveAndReadAsync(snapshot);

        Assert.Equal(new(0, null, asOf), read.Requests);
        Assert.Equal(asOf, read.SourceDataTimestamps["Seerr"]);
    }

    [Fact]
    public async Task Snapshot_PositiveSummaryAndRequesterId_RoundTrip()
    {
        var asOf = Now.AddMinutes(-5);
        var latest = Now.AddDays(-12);

        var snapshot = Snapshot(3) with
        {
            Requests = new(4, latest, asOf),
            SeerrLatestRequesterId = 42,
            SourceDataTimestamps = new Dictionary<string, DateTimeOffset?>
            {
                ["Seerr"] = asOf,
                ["Tautulli"] = Now,
            },
        };

        var read = await SaveAndReadAsync(snapshot);

        Assert.Equal(new(4, latest, asOf), read.Requests);
        Assert.Equal(42, read.SeerrLatestRequesterId);
        Assert.Equal(asOf, read.SourceDataTimestamps["Seerr"]);
        Assert.Equal(Now, read.SourceDataTimestamps["Tautulli"]);
    }

    [Fact]
    public async Task Snapshot_SummaryWithoutSeerrTimestamp_StoresTheSummaryReadTime()
    {
        var asOf = Now.AddMinutes(-5);

        var snapshot = Snapshot(4) with
        {
            Requests = new(1, Now.AddDays(-1), asOf),
        };

        var read = await SaveAndReadAsync(snapshot);

        Assert.Equal(snapshot.Requests, read.Requests);
        Assert.Equal(asOf, read.SourceDataTimestamps["Seerr"]);
    }

    [Fact]
    public async Task Snapshot_CountWithoutSeerrTimestamp_ReadsAsUnavailable()
    {
        var runId = await AddCompletedRunAsync();

        await new RankingSnapshotRepository(_fixture.CreateContext()).SaveAsync(runId, [Snapshot(5, runId)]);

        await using (var db = _fixture.CreateContext())
        {
            var entity = await db.RankingSnapshots.SingleAsync();
            entity.SeerrRequestCount = 1;
            entity.SeerrLatestRequestedUtc = Now.AddDays(-1);
            entity.SeerrLatestRequesterId = 42;
            await db.SaveChangesAsync();
        }

        var read = await new RankingSnapshotRepository(_fixture.CreateContext()).GetLatestForMovieAsync(5);

        Assert.Null(read!.Requests);
        Assert.Null(read.SeerrLatestRequesterId);
    }

    private async Task<RankingSnapshot> SaveAndReadAsync(RankingSnapshot snapshot)
    {
        var runId = await AddCompletedRunAsync();

        await new RankingSnapshotRepository(_fixture.CreateContext()).SaveAsync(runId,
            [
                snapshot with
                {
                    RunId = runId,
                },
            ]);

        var read = await new RankingSnapshotRepository(_fixture.CreateContext()).GetLatestForMovieAsync(snapshot
            .Movie
            .TmdbId);

        return Assert.IsType<RankingSnapshot>(read);
    }

    private async Task<Guid> AddCompletedRunAsync()
    {
        await new ScoringPolicyRepository(_fixture.CreateContext(), _clock).GetCurrentAsync();
        var runId = Guid.NewGuid();
        await using var db = _fixture.CreateContext();

        db.RankingRuns.Add(new()
        {
            Id = runId,
            StartedUtc = Now,
            CompletedUtc = Now.AddMinutes(1),
            Status = nameof(RankingRunStatus.Completed),
            PolicyVersion = 1,
        });

        await db.SaveChangesAsync();

        return runId;
    }

    private static RankingSnapshot Snapshot(int tmdbId, Guid runId = default) =>
        new()
        {
            RunId = runId,
            Movie = new()
            {
                TmdbId = tmdbId,
            },
            Eligibility = EligibilityResult.Eligible(),
            Protection = ProtectionResult.NotProtected(),
            SourceDataTimestamps = new Dictionary<string, DateTimeOffset?>(),
            PolicyVersion = 1,
            CalculatedAtUtc = Now,
        };
}
