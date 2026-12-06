using System.Globalization;
using Cleanarr.Application.Deletion;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Cleanarr.Persistence.Tests;

/// <summary>
///     Design 09 sections 9.3 and 12.4: the Seerr clear follow-up rows. Each transition is one conditional write that
///     refuses every out-of-order write, an unreadable code reads as unknown, and a row never changes its audit entry.
/// </summary>
public sealed class DeletionAuditFollowUpTests : IDisposable
{
    private const DeletionFollowUpKind Clear = DeletionFollowUpKind.ClearSeerrMediaRecord;
    private static readonly DateTimeOffset Now = new(2026, 12, 6, 9, 0, 0, TimeSpan.Zero);
    private readonly SqliteDatabaseFixture _fixture = new();

    private DeletionAuditRepository Repository => new(new TestDbContextFactory(_fixture.CreateContext));

    public void Dispose() =>
        _fixture.Dispose();

    [Fact]
    public async Task AClearedRow_RoundTripsThroughEveryTransition_AndLeavesTheEntryUnchanged()
    {
        var id = await DeletedAsync();
        var before = await SingleAsync();

        await Repository.AddFollowUpAsync(new(id, Clear, 4, Now));
        Assert.Equal(SeerrClearState.Planned, (await SingleAsync()).SeerrClear!.State);

        await Repository.MarkFollowUpSentAsync(id, Clear, 77, Now.AddSeconds(1));
        await Repository.CompleteFollowUpAsync(id, Clear, SeerrClearState.Sent, SeerrClearResult.Cleared, Now.AddSeconds(2));

        var stored = await SingleAsync();

        Assert.Equal(new SeerrClearSummary
            {
                State = SeerrClearState.Cleared,
                SeerrMediaId = 77,
                PolicyVersion = 4,
                PlannedUtc = Now,
                SentUtc = Now.AddSeconds(1),
                CompletedUtc = Now.AddSeconds(2),
            },
            stored.SeerrClear);

        Assert.Equivalent(before with { SeerrClear = stored.SeerrClear }, stored, strict: true);
        Assert.Empty(await Repository.GetUnresolvedSentAttemptsAsync(null));
        Assert.True(await Repository.HasDeletedIdentityAsync(DeletionMediaKind.Movie, 603, null));
    }

    [Fact]
    public async Task ASkippedOrFailedRow_IsRecordedStraightFromPlanned()
    {
        var skipped = await DeletedAsync();
        var failed = await DeletedAsync(tmdbId: 604);

        await Repository.AddFollowUpAsync(new(skipped, Clear, 4, Now));
        await Repository.AddFollowUpAsync(new(failed, Clear, 4, Now));

        await Repository.CompleteFollowUpAsync(skipped,
            Clear,
            SeerrClearState.Planned,
            SeerrClearResult.Skipped(SeerrClearSkipReason.Shared4k),
            Now);

        await Repository.CompleteFollowUpAsync(failed,
            Clear,
            SeerrClearState.Planned,
            SeerrClearResult.Failed(SeerrClearFailureCategory.PermissionDenied),
            Now);

        var entries = (await Repository.GetRecentAsync(10)).ToDictionary(entry => entry.Id);

        Assert.Equal(SeerrClearState.Skipped, entries[skipped].SeerrClear!.State);
        Assert.Equal(SeerrClearSkipReason.Shared4k, entries[skipped].SeerrClear!.Reason);
        Assert.Null(entries[skipped].SeerrClear!.SeerrMediaId);
        Assert.Equal(SeerrClearState.Failed, entries[failed].SeerrClear!.State);
        Assert.Equal(SeerrClearFailureCategory.PermissionDenied, entries[failed].SeerrClear!.FailureCategory);
    }

    [Fact]
    public async Task AnUnknownRow_KeepsItsCategory()
    {
        var id = await DeletedAsync();

        await Repository.AddFollowUpAsync(new(id, Clear, 4, Now));
        await Repository.MarkFollowUpSentAsync(id, Clear, 77, Now);

        await Repository.CompleteFollowUpAsync(id,
            Clear,
            SeerrClearState.Sent,
            SeerrClearResult.Unknown(SeerrClearFailureCategory.Timeout),
            Now);

        var clear = (await SingleAsync()).SeerrClear!;
        Assert.Equal(SeerrClearState.Unknown, clear.State);
        Assert.Equal(SeerrClearFailureCategory.Timeout, clear.FailureCategory);
    }

    public static TheoryData<string> RefusedInserts => new() { "missing", "pending", "failed", "refused", "season", "duplicate" };

    [Theory]
    [MemberData(nameof(RefusedInserts))]
    public async Task AddFollowUpAsync_RefusesAnythingButOneRowAfterADeletedMovieOrSeries(string kind)
    {
        var id = kind switch
        {
            "missing" => Guid.NewGuid(),
            "pending" => await AddAsync(Entry() with { Outcome = DeletionAuditOutcome.Pending }),
            "failed" => await AddAsync(Entry() with { Outcome = DeletionAuditOutcome.Failed }),
            "refused" => await AddAsync(Entry() with
            {
                Outcome = DeletionAuditOutcome.Refused,
                DeleteRequestSent = false,
            }),
            "season" => await AddAsync(Entry() with
            {
                MediaKind = DeletionMediaKind.Season,
                SeasonNumber = 1,
            }),
            _ => await DeletedAsync(),
        };

        if (kind == "duplicate")
            await Repository.AddFollowUpAsync(new(id, Clear, 4, Now));

        await Assert.ThrowsAsync<InvalidOperationException>(() => Repository.AddFollowUpAsync(new(id, Clear, 4, Now)));

        await using var db = _fixture.CreateContext();
        Assert.Equal(kind == "duplicate" ? 1 : 0, await db.Set<DeletionAuditFollowUpEntity>().CountAsync());
    }

    [Fact]
    public async Task ASeriesEntry_TakesARow()
    {
        var id = await AddAsync(Entry() with
        {
            MediaKind = DeletionMediaKind.Series,
            TmdbId = null,
            TvdbId = 900,
        });

        await Repository.AddFollowUpAsync(new(id, Clear, 2, Now));

        Assert.Equal(SeerrClearState.Planned, (await SingleAsync()).SeerrClear!.State);
    }

    [Fact]
    public async Task MarkFollowUpSentAsync_RefusesEveryRowThatIsNotPlanned()
    {
        var id = await DeletedAsync();

        // No row yet.
        await Assert.ThrowsAsync<InvalidOperationException>(() => Repository.MarkFollowUpSentAsync(id, Clear, 77, Now));

        await Repository.AddFollowUpAsync(new(id, Clear, 4, Now));
        await Repository.MarkFollowUpSentAsync(id, Clear, 77, Now);

        // Already Sent: a second send is refused, and the first media ID is kept.
        await Assert.ThrowsAsync<InvalidOperationException>(() => Repository.MarkFollowUpSentAsync(id, Clear, 78, Now));

        await Repository.CompleteFollowUpAsync(id, Clear, SeerrClearState.Sent, SeerrClearResult.Cleared, Now);

        // Final: refused too.
        await Assert.ThrowsAsync<InvalidOperationException>(() => Repository.MarkFollowUpSentAsync(id, Clear, 78, Now));

        Assert.Equal(77, (await SingleAsync()).SeerrClear!.SeerrMediaId);
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => Repository.MarkFollowUpSentAsync(id, Clear, 0, Now));
    }

    [Fact]
    public async Task MarkFollowUpSentAsync_RefusesASkippedRow()
    {
        var id = await DeletedAsync();
        await Repository.AddFollowUpAsync(new(id, Clear, 4, Now));

        await Repository.CompleteFollowUpAsync(id,
            Clear,
            SeerrClearState.Planned,
            SeerrClearResult.Skipped(SeerrClearSkipReason.NothingToClear),
            Now);

        await Assert.ThrowsAsync<InvalidOperationException>(() => Repository.MarkFollowUpSentAsync(id, Clear, 77, Now));
        Assert.Equal(SeerrClearState.Skipped, (await SingleAsync()).SeerrClear!.State);
    }

    public static TheoryData<SeerrClearState, string> InvalidPairs =>
        new()
        {
            { SeerrClearState.Planned, "cleared" },
            { SeerrClearState.Planned, "unknown" },
            { SeerrClearState.Sent, "skipped" },
            { SeerrClearState.Cleared, "failed" },
            { SeerrClearState.Skipped, "failed" },
            { SeerrClearState.Failed, "unknown" },
            { SeerrClearState.Unknown, "cleared" },
        };

    [Theory]
    [MemberData(nameof(InvalidPairs))]
    public async Task CompleteFollowUpAsync_RefusesAResultThatCannotFollowTheState(SeerrClearState from, string to)
    {
        var id = await DeletedAsync();
        await Repository.AddFollowUpAsync(new(id, Clear, 4, Now));

        var result = to switch
        {
            "cleared" => SeerrClearResult.Cleared,
            "unknown" => SeerrClearResult.Unknown(SeerrClearFailureCategory.Timeout),
            "skipped" => SeerrClearResult.Skipped(SeerrClearSkipReason.Ambiguous),
            _ => SeerrClearResult.Failed(SeerrClearFailureCategory.ServiceUnavailable),
        };

        await Assert.ThrowsAsync<ArgumentException>(() =>
            Repository.CompleteFollowUpAsync(id, Clear, from, result, Now));

        Assert.Equal(SeerrClearState.Planned, (await SingleAsync()).SeerrClear!.State);
    }

    [Fact]
    public async Task CompleteFollowUpAsync_RefusesAnExpectedStateTheRowIsNotIn_AndASecondResult()
    {
        var id = await DeletedAsync();

        // No row yet.
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Repository.CompleteFollowUpAsync(id, Clear, SeerrClearState.Sent, SeerrClearResult.Cleared, Now));

        await Repository.AddFollowUpAsync(new(id, Clear, 4, Now));

        // Planned, not Sent: a send result cannot land before the send was recorded.
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Repository.CompleteFollowUpAsync(id, Clear, SeerrClearState.Sent, SeerrClearResult.Cleared, Now));

        await Repository.MarkFollowUpSentAsync(id, Clear, 77, Now);

        // Sent, not Planned: a resolution result cannot land after the send.
        await Assert.ThrowsAsync<InvalidOperationException>(() => Repository.CompleteFollowUpAsync(id,
            Clear,
            SeerrClearState.Planned,
            SeerrClearResult.Failed(SeerrClearFailureCategory.Cancelled),
            Now));

        await Repository.CompleteFollowUpAsync(id,
            Clear,
            SeerrClearState.Sent,
            SeerrClearResult.Unknown(SeerrClearFailureCategory.Timeout),
            Now);

        // Final: never changes again.
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Repository.CompleteFollowUpAsync(id, Clear, SeerrClearState.Sent, SeerrClearResult.Cleared, Now));

        Assert.Equal(SeerrClearState.Unknown, (await SingleAsync()).SeerrClear!.State);
    }

    [Theory]
    [InlineData(0, null, null, SeerrClearState.Unknown, null, null)]
    [InlineData(99, null, null, SeerrClearState.Unknown, null, null)]
    [InlineData(4, 99, null, SeerrClearState.Unknown, null, null)]
    [InlineData(4, null, null, SeerrClearState.Unknown, null, null)]
    [InlineData(4, 3, null, SeerrClearState.Skipped, SeerrClearSkipReason.RequestedSinceRanking, null)]
    [InlineData(5, null, 99, SeerrClearState.Failed, null, SeerrClearFailureCategory.Unexpected)]
    [InlineData(6, null, 0, SeerrClearState.Unknown, null, SeerrClearFailureCategory.Unexpected)]
    [InlineData(3, 2, null, SeerrClearState.Cleared, null, null)]
    public async Task AStoredCode_ReadsBackExactlyOrAsTheLeastClaim(
        int state,
        int? reason,
        int? category,
        SeerrClearState expectedState,
        SeerrClearSkipReason? expectedReason,
        SeerrClearFailureCategory? expectedCategory)
    {
        var id = await DeletedAsync();
        await Repository.AddFollowUpAsync(new(id, Clear, 4, Now));

        await using (var db = _fixture.CreateContext())
            await db.Database.ExecuteSqlRawAsync(
                "UPDATE DeletionAuditFollowUps SET State = {0}, Reason = {1}, FailureCategory = {2} WHERE AuditEntryId = {3}",
                state,
                reason,
                category,
                id);

        var clear = (await SingleAsync()).SeerrClear!;

        Assert.Equal(expectedState, clear.State);
        Assert.Equal(expectedReason, clear.Reason);
        Assert.Equal(expectedCategory, clear.FailureCategory);
    }

    [Fact]
    public async Task TheStoredCodes_AreFixedAndNeverZero()
    {
        var id = await DeletedAsync();
        await Repository.AddFollowUpAsync(new(id, Clear, 4, Now));

        await Repository.CompleteFollowUpAsync(id,
            Clear,
            SeerrClearState.Planned,
            SeerrClearResult.Skipped(SeerrClearSkipReason.NothingToClear),
            Now);

        await using var db = _fixture.CreateContext();
        var row = await db.Set<DeletionAuditFollowUpEntity>().SingleAsync();

        Assert.Equal(1, row.Kind);
        Assert.Equal(4, row.State);
        Assert.Equal(1, row.Reason);
        Assert.Null(row.FailureCategory);
    }

    [Fact]
    public async Task TheMigration_UpgradesADatabaseWithPoliciesAndAuditRows()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<CleanarrDbContext>().UseSqlite(connection).Options;
        var auditId = Guid.NewGuid();

        await using (var db = new CleanarrDbContext(options))
        {
            await db
                .GetService<IMigrator>()
                .MigrateAsync("20261206052821_AddRequesterWatchSignal");

            await db.Database.ExecuteSqlRawAsync(
                "INSERT INTO ScoringPolicies (Version, PostReleaseGracePeriodTicks, WatchLookbackWindowTicks, " +
                "DataFreshnessThresholdTicks, RecentlyAddedGracePeriodTicks, FreeSpaceBufferBytes, " +
                "ProtectRadarrListMovies, CreatedUtc, ProtectRecentlyRequestedMovies, " +
                "RecentlyRequestedGracePeriodTicks) VALUES (1, 25920000000000, 315360000000000, 6048000000000, " +
                "25920000000000, 0, 1, {0}, 0, 77760000000000)",
                SqliteText(Now));

            await db.Database.ExecuteSqlRawAsync(
                "INSERT INTO TvPolicies (Version, CreatedUtc, ProtectContinuingSeries, LatestAiringGracePeriodTicks, " +
                "RecentlyAddedGracePeriodTicks, WatchLookbackWindowTicks, DataFreshnessThresholdTicks, " +
                "StorageMeasurementFreshnessThresholdTicks, FreeSpaceBufferBytes, " +
                "MinimumVoteCountForRatingConfidence, EpisodePlaysNormalizationCap, DistinctViewersNormalizationCap, " +
                "NoPlaysNormalizedValue, MaxTimeSinceLastWatchedForNormalizationTicks, " +
                "MaxTimeSinceAddedForNormalizationTicks, StorageImpactNormalizationCapBytes) VALUES (1, {0}, 1, " +
                "25920000000000, 25920000000000, 315360000000000, 6048000000000, 36000000000, 0, 100, 20, 5, 1, " +
                "315360000000000, 630720000000000, 50000000000)",
                SqliteText(Now));

            // The audit table is unchanged by this migration, so the current entity writes a row as the old code did.
            db.Add(new DeletionAuditEntity
            {
                Id = auditId,
                MediaKind = nameof(DeletionMediaKind.Movie),
                ManagerId = 42,
                TmdbId = 603,
                Trigger = nameof(DeletionTrigger.SingleRow),
                AttemptedUtc = Now,
                CompletedUtc = Now,
                Outcome = nameof(DeletionAuditOutcome.Deleted),
                DeleteRequestSent = true,
            });

            await db.SaveChangesAsync();
        }

        await using (var db = new CleanarrDbContext(options))
        {
            await db.Database.MigrateAsync();

            Assert.False((await db.ScoringPolicies.SingleAsync()).ClearSeerrRecordAfterDeletion);
            Assert.False((await db.Set<TvPolicyEntity>().SingleAsync()).ClearSeerrRecordAfterDeletion);
            Assert.Empty(await db.Set<DeletionAuditFollowUpEntity>().ToListAsync());
        }

        await using (var db = new CleanarrDbContext(options))
            Assert.False((await new ScoringPolicyRepository(db, new FrozenClock(Now)).GetCurrentAsync())
                .ClearSeerrRecordAfterDeletion);

        var factory = new TestDbContextFactory(() => new(options));

        Assert.False((await new TvPolicyRepository(factory, new FrozenClock(Now)).GetCurrentAsync())
            .ClearSeerrRecordAfterDeletion);

        // An old audit row reads with no clear, and still takes one, since it is a deleted movie entry.
        var repository = new DeletionAuditRepository(factory);
        var old = Assert.Single(await repository.GetRecentAsync(10));
        Assert.Equal(auditId, old.Id);
        Assert.Null(old.SeerrClear);

        await repository.AddFollowUpAsync(new(auditId, Clear, 1, Now));
        Assert.Equal(SeerrClearState.Planned, Assert.Single(await repository.GetRecentAsync(10)).SeerrClear!.State);
    }

    [Fact]
    public async Task TheFlag_RoundTripsThroughBothPolicyRepositories()
    {
        await using (var db = _fixture.CreateContext())
        {
            var movies = new ScoringPolicyRepository(db, new FrozenClock(Now));
            var current = await movies.GetCurrentDefinitionAsync();

            var saved = await movies.SaveNewVersionAsync(current.Policy with
                {
                    ClearSeerrRecordAfterDeletion = true,
                },
                current.RuleSettings);

            Assert.True(saved.Policy.ClearSeerrRecordAfterDeletion);
        }

        await using (var db = _fixture.CreateContext())
            Assert.True((await new ScoringPolicyRepository(db, new FrozenClock(Now)).GetCurrentAsync())
                .ClearSeerrRecordAfterDeletion);

        var tv = new TvPolicyRepository(new TestDbContextFactory(_fixture.CreateContext), new FrozenClock(Now));
        var policy = await tv.GetCurrentAsync();

        Assert.False(policy.ClearSeerrRecordAfterDeletion);

        await tv.SaveNewVersionAsync(policy with
        {
            ClearSeerrRecordAfterDeletion = true,
        });

        Assert.True((await tv.GetCurrentAsync()).ClearSeerrRecordAfterDeletion);
    }

    private async Task<Guid> DeletedAsync(int tmdbId = 603) =>
        await AddAsync(Entry() with
        {
            TmdbId = tmdbId,
        });

    private async Task<Guid> AddAsync(DeletionAuditEntry entry)
    {
        await Repository.AddAsync(entry);

        return entry.Id;
    }

    private async Task<DeletionAuditEntry> SingleAsync() =>
        Assert.Single(await Repository.GetRecentAsync(10));

    private static DeletionAuditEntry Entry() =>
        new()
        {
            Id = Guid.NewGuid(),
            MediaKind = DeletionMediaKind.Movie,
            ManagerId = 42,
            TmdbId = 603,
            Trigger = DeletionTrigger.SingleRow,
            AttemptedUtc = Now,
            CompletedUtc = Now,
            RevalidationPolicyVersion = 4,
            Outcome = DeletionAuditOutcome.Deleted,
            DeleteRequestSent = true,
        };

    private static string SqliteText(DateTimeOffset value) =>
        value.ToString("yyyy-MM-dd HH:mm:ss.FFFFFFFzzz", CultureInfo.InvariantCulture);
}
