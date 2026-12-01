using System.Text.Json;
using Cleanarr.Application.Deletion;
using Cleanarr.Application.Protection;
using Cleanarr.Domain.Time;
using Microsoft.Extensions.Logging.Abstractions;

namespace Cleanarr.Application.Tests.Deletion;

public sealed class DeletionAuditorTests
{
    private static readonly DateTimeOffset Now = new(2026, 10, 1, 9, 0, 0, TimeSpan.Zero);
    private readonly MemoryDeletionAuditStore _store = new();
    private int _deleteRequests;

    [Fact]
    public async Task ExecuteAsync_WhenRevalidationPasses_SavesAPendingEntryBeforeDeletingAndThenRecordsDeleted()
    {
        DeletionAuditOutcome? outcomeWhileDeleting = null;

        await Auditor()
            .ExecuteAsync(Context(),
                Pass,
                () =>
                {
                    outcomeWhileDeleting = _store
                        .Single()
                        .Outcome;

                    return DeleteAsync();
                },
                CancellationToken.None);

        Assert.Equal(DeletionAuditOutcome.Pending, outcomeWhileDeleting);
        Assert.Equal(1, _deleteRequests);

        var entry = _store.Single();
        Assert.Equal(DeletionAuditOutcome.Deleted, entry.Outcome);
        Assert.True(entry.DeleteRequestSent);
        Assert.Null(entry.FailureCategory);
        Assert.Equal(Now, entry.AttemptedUtc);
        Assert.Equal(Now, entry.CompletedUtc);
    }

    [Fact]
    public async Task ExecuteAsync_RecordsTheTargetAndEverythingRevalidationLearned()
    {
        var context = Context();

        var ranking = new DeletionAuditRanking
        {
            RunId = Guid.NewGuid(),
            PolicyVersion = 3,
            TotalScore = 0.75,
            Contributions = [new("audience-rating", "Audience rating", 0.5, 1.5, 0.75)],
        };

        await Auditor()
            .ExecuteAsync(context,
                () =>
                {
                    context.Title = "Synthetic Movie";
                    context.Ranking = ranking;
                    context.RevalidationPolicyVersion = 4;

                    return Task.CompletedTask;
                },
                DeleteAsync,
                CancellationToken.None);

        var entry = _store.Single();
        Assert.Equal(DeletionMediaKind.Movie, entry.MediaKind);
        Assert.Equal(42, entry.ManagerId);
        Assert.Equal(603, entry.TmdbId);
        Assert.Null(entry.TvdbId);
        Assert.Equal(DeletionTrigger.Bulk, entry.Trigger);
        Assert.Equal("Synthetic Movie", entry.Title);
        Assert.Same(ranking, entry.Ranking);
        Assert.Equal(4, entry.RevalidationPolicyVersion);
    }

    [Fact]
    public async Task ExecuteAsync_WhenRefused_RecordsTheReasonsAndRethrowsWithoutDeleting()
    {
        var refusal = new DeletionRefusedException(["AllowlistedMovie: Protected", "RecentlyAdded: Too new"]);

        var thrown = await Assert.ThrowsAsync<DeletionRefusedException>(() => Auditor()
            .ExecuteAsync(Context(), () => Task.FromException(refusal), DeleteAsync, CancellationToken.None));

        Assert.Same(refusal, thrown);
        Assert.Equal(0, _deleteRequests);

        var entry = _store.Single();
        Assert.Equal(DeletionAuditOutcome.Refused, entry.Outcome);
        Assert.Equal(refusal.Reasons, entry.RefusalReasons);
        Assert.False(entry.DeleteRequestSent);
        Assert.Null(entry.FailureCategory);
        Assert.Equal(Now, entry.CompletedUtc);
    }

    [Fact]
    public async Task ExecuteAsync_WhenTheIdentityChanged_RecordsItWithoutDeleting()
    {
        await Assert.ThrowsAsync<DeletionIdentityChangedException>(() => Auditor()
            .ExecuteAsync(Context(),
                () => Task.FromException(new DeletionIdentityChangedException("Gone.")),
                DeleteAsync,
                CancellationToken.None));

        Assert.Equal(0, _deleteRequests);

        var entry = _store.Single();
        Assert.Equal(DeletionAuditOutcome.IdentityChanged, entry.Outcome);
        Assert.False(entry.DeleteRequestSent);
        Assert.Empty(entry.RefusalReasons);
    }

    public static TheoryData<Exception, DeletionFailureCategory> RevalidationFailures =>
        new()
        {
            { new HttpRequestException("Unavailable."), DeletionFailureCategory.ServiceUnavailable },
            { new IOException("Connection reset."), DeletionFailureCategory.ServiceUnavailable },
            { new TaskCanceledException("The request timed out."), DeletionFailureCategory.Timeout },
            { new TimeoutException(), DeletionFailureCategory.Timeout },
            { new JsonException("Bad JSON."), DeletionFailureCategory.InvalidResponse },
            { new InvalidDataException("Empty response."), DeletionFailureCategory.InvalidResponse },

            // A plain InvalidOperationException is not evidence of an identity change.
            { new InvalidOperationException("Sequence contains two elements."), DeletionFailureCategory.Unexpected },
            { new ArgumentException("Unexpected."), DeletionFailureCategory.Unexpected },
        };

    [Theory]
    [MemberData(nameof(RevalidationFailures))]
    public async Task ExecuteAsync_WhenRevalidationFails_RecordsASafeCategoryAndRethrows(
        Exception failure,
        DeletionFailureCategory expected)
    {
        var thrown = await Assert.ThrowsAnyAsync<Exception>(() => Auditor()
            .ExecuteAsync(Context(), () => Task.FromException(failure), DeleteAsync, CancellationToken.None));

        Assert.Same(failure, thrown);
        Assert.Equal(0, _deleteRequests);

        var entry = _store.Single();
        Assert.Equal(DeletionAuditOutcome.Failed, entry.Outcome);
        Assert.Equal(expected, entry.FailureCategory);
        Assert.False(entry.DeleteRequestSent);
    }

    [Fact]
    public async Task ExecuteAsync_WhenTheCallerCancelsRevalidation_RecordsACancelledAttempt()
    {
        using var cancellation = new CancellationTokenSource();
        await cancellation.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Auditor()
            .ExecuteAsync(Context(),
                () => Task.FromException(new OperationCanceledException(cancellation.Token)),
                DeleteAsync,
                cancellation.Token));

        Assert.Equal(0, _deleteRequests);
        Assert.Equal(DeletionFailureCategory.Cancelled, _store.Single().FailureCategory);
    }

    [Fact]
    public async Task ExecuteAsync_NeverAuditsExceptionText()
    {
        var failure = new HttpRequestException("GET https://radarr.example/api/v3/movie?apikey=secret-key failed.");

        await Assert.ThrowsAsync<HttpRequestException>(() => Auditor()
            .ExecuteAsync(Context(), () => Task.FromException(failure), DeleteAsync, CancellationToken.None));

        var serialized = JsonSerializer.Serialize(_store.Single());

        Assert.DoesNotContain("secret-key", serialized);
        Assert.DoesNotContain("radarr.example", serialized);
    }

    [Fact]
    public async Task ExecuteAsync_WhenThePendingEntryCannotBeSaved_BlocksTheDeletion()
    {
        _store.AddFailure = entry => entry.Outcome == DeletionAuditOutcome.Pending
            ? new InvalidOperationException("SQLite Error 5: 'database is locked'.")
            : null;

        var thrown = await Assert.ThrowsAsync<DeletionAuditUnavailableException>(() => Auditor()
            .ExecuteAsync(Context(), Pass, DeleteAsync, CancellationToken.None));

        Assert.Contains("nothing was deleted", thrown.Message);
        Assert.Equal(0, _deleteRequests);

        var entry = _store.Single();
        Assert.Equal(DeletionAuditOutcome.Failed, entry.Outcome);
        Assert.Equal(DeletionFailureCategory.AuditUnavailable, entry.FailureCategory);
        Assert.False(entry.DeleteRequestSent);
    }

    [Fact]
    public async Task ExecuteAsync_WhenTheAuditStoreIsDown_StillBlocksTheDeletion()
    {
        _store.AddFailure = _ => new IOException("Disk full.");

        await Assert.ThrowsAsync<DeletionAuditUnavailableException>(() => Auditor()
            .ExecuteAsync(Context(), Pass, DeleteAsync, CancellationToken.None));

        Assert.Equal(0, _deleteRequests);
        Assert.Empty(_store.Entries);
    }

    [Fact]
    public async Task ExecuteAsync_WhenCancelledWhileSavingThePendingEntry_DoesNotDelete()
    {
        using var cancellation = new CancellationTokenSource();

        _store.AddFailure = entry =>
        {
            if (entry.Outcome != DeletionAuditOutcome.Pending)
                return null;

            cancellation.Cancel();

            return new OperationCanceledException(cancellation.Token);
        };

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Auditor()
            .ExecuteAsync(Context(), Pass, DeleteAsync, cancellation.Token));

        Assert.Equal(0, _deleteRequests);

        var entry = _store.Single();
        Assert.Equal(DeletionAuditOutcome.Failed, entry.Outcome);
        Assert.Equal(DeletionFailureCategory.Cancelled, entry.FailureCategory);
    }

    [Fact]
    public async Task ExecuteAsync_WhenTheDeleteRequestFails_RecordsThatTheRequestWasSent()
    {
        await Assert.ThrowsAsync<HttpRequestException>(() => Auditor()
            .ExecuteAsync(Context(),
                Pass,
                () => Task.FromException(new HttpRequestException("Radarr movie deletion failed.")),
                CancellationToken.None));

        var entry = _store.Single();
        Assert.Equal(DeletionAuditOutcome.Failed, entry.Outcome);
        Assert.Equal(DeletionFailureCategory.ServiceUnavailable, entry.FailureCategory);
        Assert.True(entry.DeleteRequestSent);
        Assert.Equal(Now, entry.CompletedUtc);
    }

    [Fact]
    public async Task ExecuteAsync_WhenTheOutcomeCannotBeRecorded_ReportsTheDeletionAndLeavesTheEntryPending()
    {
        _store.CompleteFailure = new IOException("Disk full.");

        await Auditor()
            .ExecuteAsync(Context(), Pass, DeleteAsync, CancellationToken.None);

        Assert.Equal(1, _deleteRequests);

        var entry = _store.Single();
        Assert.Equal(DeletionAuditOutcome.Pending, entry.Outcome);
        Assert.True(entry.DeleteRequestSent);
        Assert.Null(entry.CompletedUtc);
    }

    [Fact]
    public async Task ExecuteAsync_WhenARefusalCannotBeAudited_StillRefuses()
    {
        _store.AddFailure = _ => new IOException("Disk full.");

        await Assert.ThrowsAsync<DeletionRefusedException>(() => Auditor()
            .ExecuteAsync(Context(),
                () => Task.FromException(new DeletionRefusedException(["ManualProtection: Protected."])),
                DeleteAsync,
                CancellationToken.None));

        Assert.Equal(0, _deleteRequests);
        Assert.Empty(_store.Entries);
    }

    [Fact]
    public async Task ExecuteAsync_GateRefuses_RecordsRefusedAndSendsNothing()
    {
        var refusal = new DeletionRefusedException(["The admin session ended before this deletion ran."]);
        var writes = new List<DeletionAuditOutcome>();

        _store.AddFailure = entry =>
        {
            writes.Add(entry.Outcome);

            return null;
        };

        var thrown = await Assert.ThrowsAsync<DeletionRefusedException>(() =>
            Auditor(new CallbackGate(() => throw refusal)).ExecuteAsync(Context(), Pass, DeleteAsync, CancellationToken.None));

        Assert.Same(refusal, thrown);
        Assert.Equal(0, _deleteRequests);

        // A pending row would claim a DELETE was sent, and nothing could clear that claim afterwards.
        Assert.Equal([DeletionAuditOutcome.Refused], writes);

        var entry = _store.Single();
        Assert.Equal(DeletionAuditOutcome.Refused, entry.Outcome);
        Assert.Equal(refusal.Reasons, entry.RefusalReasons);
        Assert.False(entry.DeleteRequestSent);
        Assert.Null(entry.FailureCategory);
    }

    [Fact]
    public async Task ExecuteAsync_GateRunsAfterRevalidation()
    {
        var order = new List<string>();

        _store.AddFailure = entry =>
        {
            order.Add(entry.Outcome.ToString());

            return null;
        };

        await Auditor(new CallbackGate(() => order.Add("gate")))
            .ExecuteAsync(Context(),
                () =>
                {
                    order.Add("revalidate");

                    return Task.CompletedTask;
                },
                () =>
                {
                    order.Add("delete");

                    return Task.CompletedTask;
                },
                CancellationToken.None);

        Assert.Equal(["revalidate", "gate", nameof(DeletionAuditOutcome.Pending), "delete"], order);
    }

    [Fact]
    public async Task ExecuteAsync_WhenRevalidationRefuses_DoesNotReachTheGate()
    {
        var gateCalls = 0;

        await Assert.ThrowsAsync<DeletionRefusedException>(() => Auditor(new CallbackGate(() => gateCalls++))
            .ExecuteAsync(Context(),
                () => Task.FromException(new DeletionRefusedException(["ManualProtection: Protected."])),
                DeleteAsync,
                CancellationToken.None));

        Assert.Equal(0, gateCalls);
    }

    [Fact]
    public async Task ExecuteAsync_GatePassesTheCallersToken()
    {
        using var cancellation = new CancellationTokenSource();
        await cancellation.CancelAsync();
        var gate = new CallbackGate(() => { });

        await Auditor(gate)
            .ExecuteAsync(Context(), Pass, DeleteAsync, cancellation.Token);

        Assert.Equal(cancellation.Token, gate.LastToken);
    }

    [Fact]
    public async Task ExecuteAsync_WhenTheCallerCancelsDuringTheGate_RecordsACancelledAttempt()
    {
        using var cancellation = new CancellationTokenSource();
        await cancellation.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            Auditor(new CallbackGate(() => throw new OperationCanceledException(cancellation.Token)))
                .ExecuteAsync(Context(), Pass, DeleteAsync, cancellation.Token));

        Assert.Equal(0, _deleteRequests);

        var entry = _store.Single();
        Assert.Equal(DeletionAuditOutcome.Failed, entry.Outcome);
        Assert.Equal(DeletionFailureCategory.Cancelled, entry.FailureCategory);
        Assert.False(entry.DeleteRequestSent);
    }

    [Fact]
    public async Task ExecuteAsync_AutomatedContext_ThrowsBeforeTakingTheLockOrDoingAnything()
    {
        // The target's lock is already held with a short wait: taking it would end in a busy refusal instead.
        var locks = new DeletionTargetLocks(TimeSpan.FromMilliseconds(50));
        var live = new LiveDeletionAttempts();

        await using var held = await locks.AcquireAsync(DeletionTargetKey.For(DeletionMediaKind.Movie, 42),
            CancellationToken.None);

        var revalidations = 0;
        var gateCalls = 0;

        var thrown = await Assert.ThrowsAsync<ArgumentException>(() =>
            Auditor(new CallbackGate(() => gateCalls++), locks, live)
                .ExecuteAsync(new(DeletionMediaKind.Movie, 42, Guid.NewGuid(), 3),
                    () =>
                    {
                        revalidations++;

                        return Task.CompletedTask;
                    },
                    DeleteAsync,
                    CancellationToken.None));

        Assert.Equal("audit", thrown.ParamName);
        Assert.Equal(0, revalidations);
        Assert.Equal(0, gateCalls);
        Assert.Equal(0, _deleteRequests);
        Assert.Empty(_store.Entries);
        Assert.Empty(live.Snapshot());
        Assert.Equal(1, locks.TrackedTargetCount);
    }

    [Fact]
    public async Task ExecuteAsync_AutomatedContextOnAnotherTarget_StillThrowsAndAuditsNothing()
    {
        await Assert.ThrowsAsync<ArgumentException>(() => Auditor()
            .ExecuteAsync(new(DeletionMediaKind.Series, 7, Guid.NewGuid(), 1)
                {
                    TvdbId = 101,
                },
                Pass,
                DeleteAsync,
                CancellationToken.None));

        Assert.Equal(0, _deleteRequests);
        Assert.Empty(_store.Entries);
    }

    private DeletionAuditor Auditor(
        IDeletionSessionGate? gate = null,
        DeletionTargetLocks? locks = null,
        LiveDeletionAttempts? live = null) =>
        new(_store,
            gate ?? new AllowingDeletionSessionGate(),
            locks ?? new DeletionTargetLocks(),
            live ?? new LiveDeletionAttempts(),
            new FrozenClock(Now),
            NullLogger<DeletionAuditor>.Instance);

    private sealed class CallbackGate(Action onCheck) : IDeletionSessionGate
    {
        public CancellationToken LastToken { get; private set; }

        public Task EnsureActiveAsync(CancellationToken cancellationToken)
        {
            LastToken = cancellationToken;
            onCheck();

            return Task.CompletedTask;
        }
    }

    private static DeletionAuditContext Context() =>
        new(DeletionMediaKind.Movie, 42, DeletionTrigger.Bulk)
        {
            TmdbId = 603,
        };

    private static Task Pass() =>
        Task.CompletedTask;

    private Task DeleteAsync()
    {
        _deleteRequests++;

        return Task.CompletedTask;
    }
}
