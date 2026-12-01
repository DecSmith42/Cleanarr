using Cleanarr.Application.Automation;
using Cleanarr.Application.Deletion;

namespace Cleanarr.Persistence.Tests;

/// <summary>
///     The audit store's unresolved-attempt query, anti-churn lookup, reviews, and automated audit fields.
/// </summary>
public sealed class DeletionAuditReviewTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 9, 0, 0, TimeSpan.Zero);
    private readonly SqliteDatabaseFixture _fixture = new();

    private DeletionAuditRepository Repository => new(new TestDbContextFactory(_fixture.CreateContext));

    public void Dispose() =>
        _fixture.Dispose();

    [Fact]
    public async Task GetUnresolvedSentAttemptsAsync_ReturnsRowsOlderThanTheLatestTwoHundred()
    {
        var oldPending = Entry(Now.AddDays(-400), DeletionAuditOutcome.Pending, true);

        var oldFailed = Entry(Now.AddDays(-300), DeletionAuditOutcome.Failed, true) with
        {
            FailureCategory = DeletionFailureCategory.Timeout,
        };

        await Repository.AddAsync(oldPending);
        await Repository.AddAsync(oldFailed);

        for (var i = 0; i < 201; i++)
            await Repository.AddAsync(Entry(Now.AddMinutes(-i), DeletionAuditOutcome.Deleted, true) with
            {
                ManagerId = 1_000 + i,
            });

        var recent = await Repository.GetRecentAsync(200);
        Assert.DoesNotContain(recent, entry => entry.Id == oldPending.Id || entry.Id == oldFailed.Id);

        Assert.Equal([oldPending.Id, oldFailed.Id],
            (await Repository.GetUnresolvedSentAttemptsAsync(null)).Select(entry => entry.Id));
    }

    [Fact]
    public async Task GetUnresolvedSentAttemptsAsync_ReturnsUnreviewedPendingAndSentFailuresOldestFirst()
    {
        // Just written: no age threshold applies.
        var pendingMovie = Entry(Now, DeletionAuditOutcome.Pending, true);
        var failedSentMovie = Entry(Now.AddMinutes(-30), DeletionAuditOutcome.Failed, true);
        var pendingSeries = Series(Now.AddMinutes(-20), DeletionAuditOutcome.Pending, true);
        var failedSentSeries = Series(Now.AddMinutes(-10), DeletionAuditOutcome.Failed, true);
        var reviewedPending = Entry(Now.AddMinutes(-40), DeletionAuditOutcome.Pending, true);
        var reviewedFailed = Series(Now.AddMinutes(-50), DeletionAuditOutcome.Failed, true);

        DeletionAuditEntry[] resolved =
        [
            Entry(Now.AddMinutes(-60), DeletionAuditOutcome.Failed, false),
            Series(Now.AddMinutes(-61), DeletionAuditOutcome.Failed, false),
            Entry(Now.AddMinutes(-62), DeletionAuditOutcome.Deleted, true),
            Entry(Now.AddMinutes(-63), DeletionAuditOutcome.Refused, false),
            Series(Now.AddMinutes(-64), DeletionAuditOutcome.IdentityChanged, false),
        ];

        foreach (var entry in new[]
                     {
                         pendingMovie, failedSentMovie, pendingSeries, failedSentSeries, reviewedPending,
                         reviewedFailed,
                     }
                     .Concat(resolved))
            await Repository.AddAsync(entry);

        await Repository.AddReviewAsync(new(reviewedPending.Id, DeletionAuditResolution.ConfirmedNotDeleted, Now));
        await Repository.AddReviewAsync(new(reviewedFailed.Id, DeletionAuditResolution.ConfirmedPartial, Now));

        Assert.Equal([failedSentMovie.Id, pendingSeries.Id, failedSentSeries.Id, pendingMovie.Id],
            (await Repository.GetUnresolvedSentAttemptsAsync(null)).Select(entry => entry.Id));

        Assert.Equal([failedSentMovie.Id, pendingMovie.Id],
            (await Repository.GetUnresolvedSentAttemptsAsync(
                DeletionAttemptResolution.KindsFor(AutomationLibrary.Movies))).Select(entry => entry.Id));

        Assert.Equal([pendingSeries.Id, failedSentSeries.Id],
            (await Repository.GetUnresolvedSentAttemptsAsync(
                DeletionAttemptResolution.KindsFor(AutomationLibrary.Television))).Select(entry => entry.Id));

        Assert.Empty(await Repository.GetUnresolvedSentAttemptsAsync(new HashSet<DeletionMediaKind>()));

        Assert.All(await Repository.GetUnresolvedSentAttemptsAsync(null), entry => Assert.Null(entry.Review));
    }

    [Fact]
    public async Task GetUnresolvedSentAttemptsAsync_ReturnsTheWholeEntry()
    {
        var entry = Entry(Now, DeletionAuditOutcome.Pending, true) with
        {
            Title = "Synthetic Movie",
            Ranking = new()
            {
                RunId = Guid.NewGuid(),
                PolicyVersion = 2,
                TotalScore = 0.5,
                Contributions = [new("audience-rating", "Audience rating", 0.5, 1, 0.5)],
            },
            RevalidationPolicyVersion = 3,
        };

        await Repository.AddAsync(entry);

        Assert.Equivalent(entry, Assert.Single(await Repository.GetUnresolvedSentAttemptsAsync(null)), strict: true);
    }

    [Fact]
    public async Task HasDeletedIdentityAsync_IsTrueAfterADeletedRow()
    {
        await Repository.AddAsync(Entry(Now, DeletionAuditOutcome.Deleted, true));

        Assert.True(await Repository.HasDeletedIdentityAsync(DeletionMediaKind.Movie, 603, null));
        Assert.False(await Repository.HasDeletedIdentityAsync(DeletionMediaKind.Movie, 604, null));

        // Another media kind with the same TMDb number is other media.
        Assert.False(await Repository.HasDeletedIdentityAsync(DeletionMediaKind.Series, 603, null));
    }

    [Theory]
    [InlineData(DeletionAuditOutcome.Pending, true)]
    [InlineData(DeletionAuditOutcome.Failed, true)]
    public async Task HasDeletedIdentityAsync_CountsOnlyAConfirmedDeletedReview(
        DeletionAuditOutcome outcome,
        bool sent)
    {
        var confirmedDeleted = Entry(Now, outcome, sent) with
        {
            TmdbId = 1,
        };

        var confirmedPartial = Entry(Now, outcome, sent) with
        {
            TmdbId = 2,
        };

        var confirmedNotDeleted = Entry(Now, outcome, sent) with
        {
            TmdbId = 3,
        };

        var unreviewed = Entry(Now, outcome, sent) with
        {
            TmdbId = 4,
        };

        foreach (var entry in new[] { confirmedDeleted, confirmedPartial, confirmedNotDeleted, unreviewed })
            await Repository.AddAsync(entry);

        await Repository.AddReviewAsync(new(confirmedDeleted.Id, DeletionAuditResolution.ConfirmedDeleted, Now));
        await Repository.AddReviewAsync(new(confirmedPartial.Id, DeletionAuditResolution.ConfirmedPartial, Now));

        await Repository.AddReviewAsync(new(confirmedNotDeleted.Id,
            DeletionAuditResolution.ConfirmedNotDeleted,
            Now));

        Assert.True(await Repository.HasDeletedIdentityAsync(DeletionMediaKind.Movie, 1, null));
        Assert.False(await Repository.HasDeletedIdentityAsync(DeletionMediaKind.Movie, 2, null));
        Assert.False(await Repository.HasDeletedIdentityAsync(DeletionMediaKind.Movie, 3, null));
        Assert.False(await Repository.HasDeletedIdentityAsync(DeletionMediaKind.Movie, 4, null));
        Assert.False(await Repository.HasDeletedIdentityAsync(DeletionMediaKind.Series, 1, null));
    }

    [Theory]
    [InlineData(DeletionAuditOutcome.Refused, false)]
    [InlineData(DeletionAuditOutcome.IdentityChanged, false)]
    [InlineData(DeletionAuditOutcome.Failed, false)]
    [InlineData(DeletionAuditOutcome.Failed, true)]
    [InlineData(DeletionAuditOutcome.Pending, true)]
    public async Task HasDeletedIdentityAsync_IsFalseForAnyOtherOutcome(DeletionAuditOutcome outcome, bool sent)
    {
        await Repository.AddAsync(Entry(Now, outcome, sent));

        Assert.False(await Repository.HasDeletedIdentityAsync(DeletionMediaKind.Movie, 603, null));
    }

    [Fact]
    public async Task HasDeletedIdentityAsync_MatchesASeriesOnEitherTvdbOrTmdb()
    {
        await Repository.AddAsync(Series(Now, DeletionAuditOutcome.Deleted, true) with
        {
            TvdbId = 101,
            TmdbId = 201,
        });

        await Repository.AddAsync(Series(Now, DeletionAuditOutcome.Deleted, true) with
        {
            TvdbId = 102,
            TmdbId = null,
        });

        Assert.True(await Repository.HasDeletedIdentityAsync(DeletionMediaKind.Series, null, 101));
        Assert.True(await Repository.HasDeletedIdentityAsync(DeletionMediaKind.Series, 201, null));
        Assert.True(await Repository.HasDeletedIdentityAsync(DeletionMediaKind.Series, 999, 101));
        Assert.True(await Repository.HasDeletedIdentityAsync(DeletionMediaKind.Series, 201, 999));
        Assert.True(await Repository.HasDeletedIdentityAsync(DeletionMediaKind.Series, null, 102));
        Assert.False(await Repository.HasDeletedIdentityAsync(DeletionMediaKind.Series, 999, 998));

        // A TVDb number is not a TMDb number.
        Assert.False(await Repository.HasDeletedIdentityAsync(DeletionMediaKind.Series, 101, null));
        Assert.False(await Repository.HasDeletedIdentityAsync(DeletionMediaKind.Movie, 201, 101));
    }

    [Fact]
    public async Task HasDeletedIdentityAsync_WithBothIdsNull_IsFalse()
    {
        // A row with no stable identity at all must not match a lookup with none either.
        await Repository.AddAsync(Series(Now, DeletionAuditOutcome.Deleted, true) with
        {
            TvdbId = null,
            TmdbId = null,
        });

        await Repository.AddAsync(Entry(Now, DeletionAuditOutcome.Deleted, true));

        Assert.False(await Repository.HasDeletedIdentityAsync(DeletionMediaKind.Series, null, null));
        Assert.False(await Repository.HasDeletedIdentityAsync(DeletionMediaKind.Movie, null, null));
    }

    [Theory]
    [InlineData(DeletionAuditOutcome.Pending, DeletionAuditResolution.ConfirmedDeleted)]
    [InlineData(DeletionAuditOutcome.Pending, DeletionAuditResolution.ConfirmedPartial)]
    [InlineData(DeletionAuditOutcome.Pending, DeletionAuditResolution.ConfirmedNotDeleted)]
    [InlineData(DeletionAuditOutcome.Failed, DeletionAuditResolution.ConfirmedDeleted)]
    [InlineData(DeletionAuditOutcome.Failed, DeletionAuditResolution.ConfirmedPartial)]
    [InlineData(DeletionAuditOutcome.Failed, DeletionAuditResolution.ConfirmedNotDeleted)]
    public async Task AddReviewAsync_AcceptsEveryResolutionOnAnUnresolvedRow(
        DeletionAuditOutcome outcome,
        DeletionAuditResolution resolution)
    {
        var entry = Entry(Now.AddDays(-1), outcome, true);
        await Repository.AddAsync(entry);

        await Repository.AddReviewAsync(new(entry.Id, resolution, Now));

        var stored = Assert.Single(await Repository.GetRecentAsync(10));

        Assert.Equal(new DeletionAuditReview(entry.Id, resolution, Now), stored.Review);

        // The review never changes what Cleanarr recorded.
        Assert.Equal(outcome, stored.Outcome);
        Assert.True(stored.DeleteRequestSent);
        Assert.Empty(await Repository.GetUnresolvedSentAttemptsAsync(null));
    }

    [Fact]
    public async Task AddReviewAsync_UnknownAuditId_Throws()
    {
        await Assert.ThrowsAsync<DeletionReviewRejectedException>(() =>
            Repository.AddReviewAsync(new(Guid.NewGuid(), DeletionAuditResolution.ConfirmedDeleted, Now)));

        await AssertNoReviewsAsync();
    }

    [Theory]
    [InlineData(DeletionAuditOutcome.Deleted, true)]
    [InlineData(DeletionAuditOutcome.Refused, false)]
    [InlineData(DeletionAuditOutcome.IdentityChanged, false)]
    [InlineData(DeletionAuditOutcome.Failed, false)]
    public async Task AddReviewAsync_ResolvedRow_Throws(DeletionAuditOutcome outcome, bool sent)
    {
        var entry = Entry(Now, outcome, sent);
        await Repository.AddAsync(entry);

        await Assert.ThrowsAsync<DeletionReviewRejectedException>(() =>
            Repository.AddReviewAsync(new(entry.Id, DeletionAuditResolution.ConfirmedDeleted, Now)));

        await AssertNoReviewsAsync();
        Assert.Null(Assert.Single(await Repository.GetRecentAsync(10)).Review);
    }

    [Fact]
    public async Task AddReviewAsync_SecondReview_Throws()
    {
        var entry = Entry(Now, DeletionAuditOutcome.Pending, true);
        await Repository.AddAsync(entry);
        await Repository.AddReviewAsync(new(entry.Id, DeletionAuditResolution.ConfirmedNotDeleted, Now));

        await Assert.ThrowsAsync<DeletionReviewRejectedException>(() =>
            Repository.AddReviewAsync(new(entry.Id, DeletionAuditResolution.ConfirmedDeleted, Now.AddMinutes(1))));

        Assert.Equal(new DeletionAuditReview(entry.Id, DeletionAuditResolution.ConfirmedNotDeleted, Now),
            Assert.Single(await Repository.GetRecentAsync(10)).Review);

        Assert.False(await Repository.HasDeletedIdentityAsync(DeletionMediaKind.Movie, 603, null));
    }

    [Fact]
    public async Task AddReviewAsync_UndefinedResolution_Throws()
    {
        var entry = Entry(Now, DeletionAuditOutcome.Pending, true);
        await Repository.AddAsync(entry);

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
            Repository.AddReviewAsync(new(entry.Id, (DeletionAuditResolution)99, Now)));

        await AssertNoReviewsAsync();
    }

    [Fact]
    public async Task AutomatedTrigger_RoundTripsWithItsRunAndPolicyVersion()
    {
        var runId = Guid.NewGuid();

        var entry = Entry(Now, DeletionAuditOutcome.Deleted, true) with
        {
            Trigger = DeletionTrigger.Automated,
            AutomationRunId = runId,
            AutomationPolicyVersion = 7,
            CompletedUtc = Now.AddSeconds(3),
        };

        await Repository.AddAsync(entry);

        var stored = Assert.Single(await Repository.GetRecentAsync(10));

        Assert.Equivalent(entry, stored, strict: true);
        Assert.Equal(DeletionTrigger.Automated, stored.Trigger);
        Assert.Equal(runId, stored.AutomationRunId);
        Assert.Equal(7, stored.AutomationPolicyVersion);

        await using var db = _fixture.CreateContext();
        Assert.Equal(nameof(DeletionTrigger.Automated), (await db.Set<DeletionAuditEntity>().SingleAsync()).Trigger);
    }

    [Fact]
    public async Task ManualEntry_RoundTripsNullAutomationFields()
    {
        await Repository.AddAsync(Entry(Now, DeletionAuditOutcome.Deleted, true));

        var stored = Assert.Single(await Repository.GetRecentAsync(10));
        Assert.Null(stored.AutomationRunId);
        Assert.Null(stored.AutomationPolicyVersion);
        Assert.Null(stored.Review);
    }

    private async Task AssertNoReviewsAsync()
    {
        await using var db = _fixture.CreateContext();
        Assert.Equal(0, await db.Set<DeletionAuditReviewEntity>().CountAsync());
    }

    private static DeletionAuditEntry Entry(DateTimeOffset attemptedUtc, DeletionAuditOutcome outcome, bool sent) =>
        new()
        {
            Id = Guid.NewGuid(),
            MediaKind = DeletionMediaKind.Movie,
            ManagerId = 42,
            TmdbId = 603,
            Trigger = DeletionTrigger.SingleRow,
            AttemptedUtc = attemptedUtc,
            CompletedUtc = outcome == DeletionAuditOutcome.Pending
                ? null
                : attemptedUtc.AddSeconds(1),
            Outcome = outcome,
            DeleteRequestSent = sent,
        };

    private static DeletionAuditEntry Series(DateTimeOffset attemptedUtc, DeletionAuditOutcome outcome, bool sent) =>
        Entry(attemptedUtc, outcome, sent) with
        {
            MediaKind = DeletionMediaKind.Series,
            ManagerId = 7,
            TvdbId = 101,
            TmdbId = 201,
        };
}
