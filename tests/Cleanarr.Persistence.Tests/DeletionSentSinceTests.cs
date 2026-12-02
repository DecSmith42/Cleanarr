using Cleanarr.Application.Automation;
using Cleanarr.Application.Deletion;

namespace Cleanarr.Persistence.Tests;

/// <summary>Design 06 D17: <see cref="DeletionAuditRepository.GetSentSinceAsync" />.</summary>
public sealed class DeletionSentSinceTests : IDisposable
{
    private static readonly DateTimeOffset RunStart = new(2026, 10, 1, 9, 0, 0, TimeSpan.Zero);
    private static readonly IReadOnlySet<DeletionMediaKind> Tv = DeletionAttemptResolution.KindsFor(AutomationLibrary.Television);
    private readonly SqliteDatabaseFixture _fixture = new();

    private DeletionAuditRepository Repository => new(new TestFactory(_fixture.CreateContext));

    public void Dispose() =>
        _fixture.Dispose();

    [Fact]
    public async Task CompletedAttemptThatSentADeleteCountsFromTheRunStartOn()
    {
        // Started before the run, completed after it: AttemptedUtc is not the key.
        await AddCompletedAsync(1, DeletionAuditOutcome.Deleted, true, RunStart.AddMinutes(-5), RunStart.AddMinutes(1));
        // Completed exactly at the run start: a tie excludes.
        await AddCompletedAsync(2, DeletionAuditOutcome.Failed, true, RunStart.AddMinutes(-5), RunStart);
        // Completed before the run: the run already saw its result.
        await AddCompletedAsync(3, DeletionAuditOutcome.Deleted, true, RunStart.AddMinutes(-5), RunStart.AddTicks(-1));
        // Refused or busy: nothing was sent.
        await AddCompletedAsync(4, DeletionAuditOutcome.Refused, false, RunStart, RunStart.AddMinutes(1));
        // Failed before sending (an unmonitor-only attempt, say): no DELETE was sent.
        await AddCompletedAsync(5, DeletionAuditOutcome.Failed, false, RunStart, RunStart.AddMinutes(1));
        await AddCompletedAsync(6, DeletionAuditOutcome.IdentityChanged, false, RunStart, RunStart.AddMinutes(1));

        var changed = await Repository.GetSentSinceAsync(RunStart, Tv);

        Assert.Equal([1, 2], changed.Completed.Order());
        Assert.Empty(changed.Pending);
    }

    [Fact]
    public async Task PendingAttemptCountsWhateverItsAgeUntilReviewed()
    {
        var old = Entry(7) with
        {
            AttemptedUtc = RunStart.AddYears(-1),
        };

        await Repository.AddAsync(old);
        await Repository.AddAsync(Entry(8));

        var reviewed = Entry(9) with
        {
            AttemptedUtc = RunStart.AddDays(-2),
        };

        await Repository.AddAsync(reviewed);

        await Repository.AddReviewAsync(new(reviewed.Id,
            DeletionAuditResolution.ConfirmedDeleted,
            RunStart.AddDays(-1)));

        var changed = await Repository.GetSentSinceAsync(RunStart, Tv);

        Assert.Equal([7, 8], changed.Pending.Order());
        // Reviewed before the run started: the run already saw what the review confirmed.
        Assert.Empty(changed.Completed);

        // Reviewed after a run started, the attempt counts as completed for that run.
        var later = await Repository.GetSentSinceAsync(RunStart.AddDays(-1), Tv);
        Assert.Equal([9], later.Completed);
    }

    [Fact]
    public async Task PendingWinsWhenTheSameSeriesHasBoth()
    {
        await AddCompletedAsync(10, DeletionAuditOutcome.Deleted, true, RunStart, RunStart.AddMinutes(1));
        await Repository.AddAsync(Entry(10));

        var changed = await Repository.GetSentSinceAsync(RunStart, Tv);

        Assert.Equal([10], changed.Pending);
        Assert.Empty(changed.Completed);
        Assert.True(changed.Contains(10));
    }

    [Fact]
    public async Task OnlyTheAskedKindsCount()
    {
        await Repository.AddAsync(Entry(11) with
        {
            MediaKind = DeletionMediaKind.Movie,
        });

        await AddCompletedAsync(12, DeletionAuditOutcome.Deleted, true, RunStart, RunStart.AddMinutes(1));

        var tv = await Repository.GetSentSinceAsync(RunStart, Tv);
        Assert.Empty(tv.Pending);
        Assert.Equal([12], tv.Completed);

        var movies = await Repository.GetSentSinceAsync(RunStart,
            DeletionAttemptResolution.KindsFor(AutomationLibrary.Movies));

        Assert.Equal([11], movies.Pending);
        Assert.Empty(movies.Completed);
    }

    [Fact]
    public async Task EmptyTrailChangesNothing()
    {
        var changed = await Repository.GetSentSinceAsync(RunStart, Tv);

        Assert.Empty(changed.Completed);
        Assert.Empty(changed.Pending);
    }

    private async Task AddCompletedAsync(
        int sonarrId,
        DeletionAuditOutcome outcome,
        bool sent,
        DateTimeOffset attempted,
        DateTimeOffset completed)
    {
        var entry = Entry(sonarrId) with
        {
            AttemptedUtc = attempted,
            DeleteRequestSent = sent,
        };

        if (sent)
        {
            await Repository.AddAsync(entry);
            await Repository.CompleteAsync(entry.Id, outcome, null, completed);
        }
        else
        {
            // A refusal is written straight as final, with nothing sent.
            await Repository.AddAsync(entry with
            {
                Outcome = outcome,
                CompletedUtc = completed,
            });
        }
    }

    private static DeletionAuditEntry Entry(int sonarrId) =>
        new()
        {
            Id = Guid.NewGuid(),
            MediaKind = DeletionMediaKind.Series,
            ManagerId = sonarrId,
            TvdbId = 100 + sonarrId,
            Trigger = DeletionTrigger.SingleRow,
            AttemptedUtc = RunStart,
            Outcome = DeletionAuditOutcome.Pending,
            DeleteRequestSent = true,
        };

    private sealed class TestFactory(Func<CleanarrDbContext> create) : IDbContextFactory<CleanarrDbContext>
    {
        public CleanarrDbContext CreateDbContext() =>
            create();

        public Task<CleanarrDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(create());
    }
}
