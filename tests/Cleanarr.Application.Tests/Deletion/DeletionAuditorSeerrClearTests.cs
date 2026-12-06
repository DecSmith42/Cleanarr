using System.Net;
using System.Reflection;
using Cleanarr.Application.Automation;
using Cleanarr.Application.Deletion;
using Cleanarr.Application.Protection;
using Cleanarr.Application.Tests.Automation;
using Cleanarr.Domain.Automation;
using Cleanarr.Domain.Television;
using Cleanarr.Domain.Time;
using Cleanarr.Seerr;
using Cleanarr.Seerr.Models;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using static Cleanarr.Application.Tests.Automation.AutomationTestData;

namespace Cleanarr.Application.Tests.Deletion;

/// <summary>
///     Design 09 section 12.3: the Seerr clear follow-up step in <see cref="DeletionAuditor" />, on the manual path. Every
///     test also checks that the step left the attempt's own entry exactly as a deletion without it leaves it.
/// </summary>
public sealed class DeletionAuditorSeerrClearTests
{
    private static readonly DateTimeOffset AttemptUtc = new(2026, 10, 1, 9, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset RankingUtc = AttemptUtc.AddHours(-2);
    private readonly FakeClear _clear = new();
    private readonly DeletionTargetLocks _locks = new();
    private readonly CapturingLogger<DeletionAuditor> _logger = new();
    private readonly MemoryDeletionAuditStore _store = new();
    private int _deleteRequests;

    [Fact]
    public async Task AClearedRecord_WritesPlannedThenSentThenCleared_AfterTheDeletedOutcome()
    {
        await ExecuteAsync(Context());

        var entry = AssertDeletedUnchanged();
        Assert.Equal(["add", "followup-add", "followup-sent", "followup-complete"], _store.Writes);

        var row = _store.FollowUps[entry.Id];
        Assert.Equal(SeerrClearState.Cleared, row.State);
        Assert.Null(row.Reason);
        Assert.Null(row.FailureCategory);
        Assert.Equal(77, row.SeerrMediaId);
        Assert.Equal(5, row.PolicyVersion);
        Assert.Equal(AttemptUtc, row.PlannedUtc);
        Assert.Equal(AttemptUtc, row.SentUtc);
        Assert.Equal(AttemptUtc, row.CompletedUtc);
        Assert.Equal([77], _clear.Sent);
    }

    [Fact]
    public async Task Resolution_GetsTheAttemptsFacts_AndRunsInsideTheTargetLock()
    {
        var catalog = new[] { new SeriesIdentity(9, 900, 100, null) };

        var context = new DeletionAuditContext(DeletionMediaKind.Series, 9, DeletionTrigger.SingleRow)
        {
            TvdbId = 900,
            TmdbId = 100,
        };

        _clear.OnResolve = async (_, _) =>
        {
            // A contended lock queues, so a cancelled wait throws only while the attempt still holds it.
            using var cancelled = new CancellationTokenSource();
            await cancelled.CancelAsync();

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                _locks.AcquireAsync(DeletionTargetKey.For(DeletionMediaKind.Series, 9), cancelled.Token));
        };

        await ExecuteAsync(context,
            () =>
            {
                Revalidated(context);
                context.SeriesCatalog = catalog;

                return Task.CompletedTask;
            });

        var request = Assert.Single(_clear.Requests);
        Assert.Equal(DeletionMediaKind.Series, request.MediaKind);
        Assert.Equal(9, request.ManagerId);
        Assert.Same(catalog, request.SeriesCatalog);
        Assert.Equal(RankingUtc, request.RankingStartedUtc);
        Assert.Equal(AttemptUtc, request.AttemptedUtc);
        Assert.Equal(SeerrClearState.Cleared, _store.FollowUps[_store.Single().Id].State);
    }

    // Section 9.1: every trigger condition.

    [Fact]
    public async Task WithTheFlagOff_NothingIsWrittenOrSent()
    {
        var context = Context();

        await ExecuteAsync(context,
            () =>
            {
                Revalidated(context);
                context.ClearSeerrRecordAfterDeletion = false;

                return Task.CompletedTask;
            });

        AssertDeletedUnchanged();
        AssertNoClear();
    }

    [Fact]
    public async Task WithNoClearPassed_NothingIsWrittenOrSent()
    {
        var context = Context();

        await Auditor()
            .ExecuteAsync(context, Revalidate(context), DeleteAsync, CancellationToken.None);

        AssertDeletedUnchanged();
        AssertNoClear();
    }

    [Fact]
    public async Task WhenSeerrIsNotConfigured_NothingIsWrittenOrSent()
    {
        var context = Context();

        await Auditor()
            .ExecuteAsync(context, Revalidate(context), DeleteAsync, _clear.Build(false), CancellationToken.None);

        AssertDeletedUnchanged();
        AssertNoClear();
    }

    [Fact]
    public async Task WithoutARevalidatedPolicyVersion_NothingIsWrittenOrSent()
    {
        var context = Context();

        await ExecuteAsync(context,
            () =>
            {
                Revalidated(context);
                context.RevalidationPolicyVersion = null;

                return Task.CompletedTask;
            });

        AssertDeletedUnchanged();
        AssertNoClear();
    }

    [Fact]
    public async Task WhenTheDeletedWriteFails_NothingIsWrittenOrSent()
    {
        _store.CompleteFailure = new InvalidOperationException("Synthetic outcome write failure.");

        await ExecuteAsync(Context());

        var entry = _store.Single();
        Assert.Equal(DeletionAuditOutcome.Pending, entry.Outcome);
        Assert.Equal(1, _deleteRequests);
        AssertNoClear();
    }

    [Fact]
    public async Task WhenTheDeleteFails_NothingIsWrittenOrSent()
    {
        var context = Context();

        await Assert.ThrowsAsync<HttpRequestException>(() => Auditor()
            .ExecuteAsync(context,
                Revalidate(context),
                () => Task.FromException(new HttpRequestException("Synthetic.", null, HttpStatusCode.BadGateway)),
                _clear.Build(),
                CancellationToken.None));

        Assert.Equal(DeletionAuditOutcome.Failed, _store.Single().Outcome);
        AssertNoClear();
    }

    [Fact]
    public async Task WhenRevalidationRefuses_NothingIsWrittenOrSent()
    {
        var context = Context();

        await Assert.ThrowsAsync<DeletionRefusedException>(() => Auditor()
            .ExecuteAsync(context,
                () =>
                {
                    Revalidated(context);

                    throw new DeletionRefusedException(["synthetic: refused"]);
                },
                DeleteAsync,
                _clear.Build(),
                CancellationToken.None));

        Assert.Equal(DeletionAuditOutcome.Refused, _store.Single().Outcome);
        Assert.Equal(0, _deleteRequests);
        AssertNoClear();
    }

    [Fact]
    public async Task ASeasonAttempt_CannotCarryAClear()
    {
        // The stepped path has no slot for a clear, and the single-request path refuses a season before anything.
        Assert.DoesNotContain(typeof(DeletionAuditor)
                .GetMethod(nameof(DeletionAuditor.ExecuteStepsAsync))!
                .GetParameters(),
            parameter => parameter.ParameterType == typeof(SeerrClearFollowUp));

        var context = new DeletionAuditContext(DeletionMediaKind.Season, 9, DeletionTrigger.SingleRow);

        await Assert.ThrowsAsync<ArgumentException>(() => Auditor()
            .ExecuteAsync(context, Revalidate(context), DeleteAsync, _clear.Build(), CancellationToken.None));

        Assert.Empty(_store.Entries);
        AssertNoClear();
    }

    // Section 9.2: skips, failures and the write-ahead.

    [Theory]
    [InlineData(SeerrClearSkipReason.NothingToClear)]
    [InlineData(SeerrClearSkipReason.Ambiguous)]
    [InlineData(SeerrClearSkipReason.RequestedSinceRanking)]
    [InlineData(SeerrClearSkipReason.Shared4k)]
    public async Task ASkip_IsRecordedFromPlannedWithItsReason_AndSendsNothing(SeerrClearSkipReason reason)
    {
        _clear.Resolution = SeerrClearResolution.Skip(reason);

        await ExecuteAsync(Context());

        var entry = AssertDeletedUnchanged();
        var row = _store.FollowUps[entry.Id];
        Assert.Equal(SeerrClearState.Skipped, row.State);
        Assert.Equal(reason, row.Reason);
        Assert.Null(row.SeerrMediaId);
        Assert.Null(row.SentUtc);
        Assert.Empty(_clear.Sent);
    }

    public static TheoryData<Exception, SeerrClearFailureCategory> ResolveFailures =>
        new()
        {
            { new SeerrNotConfiguredException(), SeerrClearFailureCategory.NotConfigured },
            { new HttpRequestException("Synthetic.", null, HttpStatusCode.Forbidden), SeerrClearFailureCategory.PermissionDenied },
            { new HttpRequestException("Synthetic.", null, HttpStatusCode.Unauthorized), SeerrClearFailureCategory.PermissionDenied },
            { new HttpRequestException("Synthetic.", null, HttpStatusCode.InternalServerError), SeerrClearFailureCategory.ServiceUnavailable },
            { new HttpRequestException("Synthetic."), SeerrClearFailureCategory.ServiceUnavailable },
            { new HttpRequestException("Synthetic.", new TimeoutException()), SeerrClearFailureCategory.Timeout },
            { new InvalidDataException("Synthetic."), SeerrClearFailureCategory.InvalidResponse },
            { new InvalidOperationException("Synthetic."), SeerrClearFailureCategory.Unexpected },
        };

    [Theory]
    [MemberData(nameof(ResolveFailures))]
    public async Task AResolutionFailure_IsFailedWithItsCategory_AndSendsNothing(
        Exception failure,
        SeerrClearFailureCategory category)
    {
        _clear.OnResolve = (_, _) => throw failure;

        await ExecuteAsync(Context());

        var entry = AssertDeletedUnchanged();
        var row = _store.FollowUps[entry.Id];
        Assert.Equal(SeerrClearState.Failed, row.State);
        Assert.Equal(category, row.FailureCategory);
        Assert.Empty(_clear.Sent);
    }

    [Fact]
    public async Task AFailedResolution_IsRecordedAsReturned()
    {
        _clear.Resolution = SeerrClearResolution.Fail(SeerrClearFailureCategory.PermissionDenied);

        await ExecuteAsync(Context());

        var row = _store.FollowUps[AssertDeletedUnchanged().Id];
        Assert.Equal(SeerrClearState.Failed, row.State);
        Assert.Equal(SeerrClearFailureCategory.PermissionDenied, row.FailureCategory);
        Assert.Empty(_clear.Sent);
    }

    [Fact]
    public async Task ACancellationBeforeResolution_IsFailedCancelled_AndSendsNothing()
    {
        using var cancellation = new CancellationTokenSource();
        var context = Context();

        // The caller cancels after the DELETE; the deletion is still recorded, and the clear stops before resolving.
        await Auditor()
            .ExecuteAsync(context,
                Revalidate(context),
                async () =>
                {
                    await DeleteAsync();
                    await cancellation.CancelAsync();
                },
                _clear.Build(),
                cancellation.Token);

        var row = _store.FollowUps[AssertDeletedUnchanged().Id];
        Assert.Equal(SeerrClearState.Failed, row.State);
        Assert.Equal(SeerrClearFailureCategory.Cancelled, row.FailureCategory);
        Assert.Empty(_clear.Requests);
        Assert.Empty(_clear.Sent);
    }

    [Fact]
    public async Task ResolutionGetsTheCallersToken()
    {
        using var cancellation = new CancellationTokenSource();
        var context = Context();
        CancellationToken seen = default;

        _clear.OnResolve = (_, token) =>
        {
            seen = token;

            return Task.CompletedTask;
        };

        await Auditor()
            .ExecuteAsync(context, Revalidate(context), DeleteAsync, _clear.Build(), cancellation.Token);

        Assert.Equal(cancellation.Token, seen);
    }

    [Fact]
    public async Task AWriteAheadFailure_SendsNothing_AndLeavesNoRow()
    {
        _store.AddFollowUpFailure = new InvalidOperationException("Synthetic follow-up write failure.");

        await ExecuteAsync(Context());

        AssertDeletedUnchanged();
        AssertNoClear();
        Assert.Empty(_clear.Requests);
    }

    [Fact]
    public async Task APlannedToSentFailure_SendsNothing_AndLeavesTheRowPlanned()
    {
        _store.MarkFollowUpSentFailure = new InvalidOperationException("Synthetic follow-up write failure.");

        await ExecuteAsync(Context());

        var row = _store.FollowUps[AssertDeletedUnchanged().Id];
        Assert.Equal(SeerrClearState.Planned, row.State);
        Assert.Null(row.SeerrMediaId);
        Assert.Empty(_clear.Sent);
    }

    [Fact]
    public async Task AResultWriteFailure_LeavesTheRowSent()
    {
        _store.CompleteFollowUpFailure = new InvalidOperationException("Synthetic follow-up write failure.");

        await ExecuteAsync(Context());

        var row = _store.FollowUps[AssertDeletedUnchanged().Id];
        Assert.Equal(SeerrClearState.Sent, row.State);
        Assert.Equal(77, row.SeerrMediaId);
        Assert.Equal([77], _clear.Sent);
    }

    // Section 9.4: every answer.

    public static TheoryData<Exception?, SeerrMediaRecordDeleteResult, SeerrClearState, SeerrClearFailureCategory?> Answers =>
        new()
        {
            { null, SeerrMediaRecordDeleteResult.Deleted, SeerrClearState.Cleared, null },
            {
                null, SeerrMediaRecordDeleteResult.UnexpectedSuccess, SeerrClearState.Failed,
                SeerrClearFailureCategory.InvalidResponse
            },
            {
                new HttpRequestException("Synthetic.", null, HttpStatusCode.Forbidden), default, SeerrClearState.Failed,
                SeerrClearFailureCategory.PermissionDenied
            },
            {
                new HttpRequestException("Synthetic.", null, HttpStatusCode.InternalServerError), default,
                SeerrClearState.Failed, SeerrClearFailureCategory.ServiceUnavailable
            },
            {
                new HttpRequestException("Synthetic.", null, HttpStatusCode.NotFound), default, SeerrClearState.Failed,
                SeerrClearFailureCategory.InvalidResponse
            },
            {
                new HttpRequestException("Synthetic.", null, HttpStatusCode.TooManyRequests), default,
                SeerrClearState.Failed, SeerrClearFailureCategory.InvalidResponse
            },
            {
                new HttpRequestException("Synthetic.", new TimeoutException()), default, SeerrClearState.Unknown,
                SeerrClearFailureCategory.Timeout
            },
            {
                new TaskCanceledException("Synthetic."), default, SeerrClearState.Unknown,
                SeerrClearFailureCategory.Timeout
            },
            {
                new HttpRequestException("Synthetic."), default, SeerrClearState.Unknown,
                SeerrClearFailureCategory.ServiceUnavailable
            },
            {
                new InvalidDataException("Seerr redirected the request, so its outcome is unknown."), default,
                SeerrClearState.Unknown, SeerrClearFailureCategory.InvalidResponse
            },
            {
                new InvalidOperationException("Synthetic."), default, SeerrClearState.Unknown,
                SeerrClearFailureCategory.Unexpected
            },
            {
                new SeerrNotConfiguredException(), default, SeerrClearState.Failed,
                SeerrClearFailureCategory.NotConfigured
            },
        };

    [Theory]
    [MemberData(nameof(Answers))]
    public async Task EachAnswer_IsRecordedFromSent(
        Exception? failure,
        SeerrMediaRecordDeleteResult answer,
        SeerrClearState state,
        SeerrClearFailureCategory? category)
    {
        _clear.SendFailure = failure;
        _clear.Answer = answer;

        await ExecuteAsync(Context());

        var entry = AssertDeletedUnchanged();
        var row = _store.FollowUps[entry.Id];
        Assert.Equal(state, row.State);
        Assert.Equal(category, row.FailureCategory);
        Assert.Null(row.Reason);
        Assert.Equal([77], _clear.Sent);
        await AssertNotUnresolvedAndDeletedAsync(entry);
    }

    [Fact]
    public async Task ACancellationAfterTheSend_DoesNotStopTheResultWrite()
    {
        using var cancellation = new CancellationTokenSource();
        var context = Context();
        _clear.OnSend = () => cancellation.Cancel();

        await Auditor()
            .ExecuteAsync(context, Revalidate(context), DeleteAsync, _clear.Build(), cancellation.Token);

        var row = _store.FollowUps[AssertDeletedUnchanged().Id];
        Assert.Equal(SeerrClearState.Cleared, row.State);
    }

    [Fact]
    public async Task AResolutionReturningNull_IsFailedUnexpected()
    {
        _clear.ReturnNull = true;

        await ExecuteAsync(Context());

        var row = _store.FollowUps[AssertDeletedUnchanged().Id];
        Assert.Equal(SeerrClearState.Failed, row.State);
        Assert.Equal(SeerrClearFailureCategory.Unexpected, row.FailureCategory);
    }

    [Fact]
    public async Task AnUnknownClear_LeavesTheUnresolvedSetAndAntiChurnUnchanged()
    {
        _clear.SendFailure = new HttpRequestException("Synthetic.", new TimeoutException());

        await ExecuteAsync(Context());

        var entry = AssertDeletedUnchanged();
        Assert.Equal(SeerrClearState.Unknown, _store.FollowUps[entry.Id].State);
        await AssertNotUnresolvedAndDeletedAsync(entry);
    }

    [Fact]
    public async Task TheStep_LogsOnlyTheAuditIdAndExceptionTypes()
    {
        _clear.OnResolve = (_, _) => throw new HttpRequestException("Synthetic https://seerr.example/?apikey=secret");
        _store.CompleteFollowUpFailure = new InvalidOperationException("Synthetic row text that must not be logged.");

        await ExecuteAsync(Context());

        var id = _store
            .Single()
            .Id
            .ToString();

        Assert.NotEmpty(_logger.Entries);

        foreach (var (_, message) in _logger.Entries)
        {
            Assert.Contains(id, message, StringComparison.Ordinal);
            Assert.DoesNotContain("seerr.example", message, StringComparison.Ordinal);
            Assert.DoesNotContain("secret", message, StringComparison.Ordinal);
            Assert.DoesNotContain("must not be logged", message, StringComparison.Ordinal);
        }
    }

    private async Task AssertNotUnresolvedAndDeletedAsync(DeletionAuditEntry entry)
    {
        Assert.Empty(await _store.GetUnresolvedSentAttemptsAsync(null));
        Assert.True(await _store.HasDeletedIdentityAsync(DeletionMediaKind.Movie, entry.TmdbId, null));
    }

    private Task ExecuteAsync(DeletionAuditContext context, Func<Task>? revalidate = null) =>
        Auditor()
            .ExecuteAsync(context, revalidate ?? Revalidate(context), DeleteAsync, _clear.Build(), CancellationToken.None);

    private DeletionAuditEntry AssertDeletedUnchanged()
    {
        var entry = _store.Single();
        Assert.Equal(DeletionAuditOutcome.Deleted, entry.Outcome);
        Assert.True(entry.DeleteRequestSent);
        Assert.Null(entry.FailureCategory);
        Assert.Empty(entry.RefusalReasons);
        Assert.Equal(1, _deleteRequests);

        return entry;
    }

    private void AssertNoClear()
    {
        Assert.Empty(_store.FollowUps);
        Assert.Empty(_clear.Sent);
        Assert.DoesNotContain(_store.Writes, write => write.StartsWith("followup", StringComparison.Ordinal));
    }

    private static Func<Task> Revalidate(DeletionAuditContext context) =>
        () =>
        {
            Revalidated(context);

            return Task.CompletedTask;
        };

    private static void Revalidated(DeletionAuditContext context)
    {
        context.RevalidationPolicyVersion = 5;
        context.ClearSeerrRecordAfterDeletion = true;
        context.RankingStartedUtc = RankingUtc;
    }

    private static DeletionAuditContext Context() =>
        new(DeletionMediaKind.Movie, 42, DeletionTrigger.SingleRow)
        {
            TmdbId = 603,
        };

    private DeletionAuditor Auditor() =>
        new(_store,
            new AllowingDeletionSessionGate(),
            _locks,
            new LiveDeletionAttempts(),
            new FrozenClock(AttemptUtc),
            _logger);

    private Task DeleteAsync()
    {
        _deleteRequests++;

        return Task.CompletedTask;
    }
}

/// <summary>
///     Design 09 section 9.7 and the automated bullet of section 12.3: on <see cref="DeletionAuditor.ExecuteAutomatedAsync" />
///     the clear runs on the same terms, and a failed or unknown clear does not stop, latch or count against the run.
/// </summary>
public sealed class DeletionAuditorAutomatedSeerrClearTests
{
    private readonly FakeClear _clear = new();
    private readonly MemoryAutomationControlStore _control = new();
    private readonly LiveDeletionAttempts _live = new();
    private readonly AutomationRunControl _runControl = new();
    private readonly Guid _runId = Guid.NewGuid();
    private readonly FakeAutomationSource _source = new();
    private readonly CancellationTokenSource _stop = new();
    private readonly MemoryDeletionAuditStore _store = new();

    public DeletionAuditorAutomatedSeerrClearTests()
    {
        _source.Policy = DryRunPolicy() with
        {
            Mode = AutomationMode.Execute,
        };

        _source.UseRun(CleanRun());
    }

    [Fact]
    public async Task AClearedRecord_ReturnsTheResultOfAPlainDeletion()
    {
        var (lease, result) = await RunAsync();

        Assert.Equal(DeletionAuditOutcome.Deleted, result.Outcome);
        Assert.True(result.DeleteRequestSent);
        Assert.Null(result.Error);
        Assert.Equal(SeerrClearState.Cleared, _store.FollowUps[result.AuditId].State);
        Assert.Equal([77], _clear.Sent);
        Assert.Null(lease.TakeLastRefusal());
    }

    public static TheoryData<string> Faults => new() { "failed", "unknown", "resolve-throws", "skipped", "write-fails" };

    [Theory]
    [MemberData(nameof(Faults))]
    public async Task AFailedOrUnknownClear_DoesNotStopLatchOrCountAgainstTheRun(string fault)
    {
        switch (fault)
        {
            case "failed":
                _clear.SendFailure = new HttpRequestException("Synthetic.", null, HttpStatusCode.Forbidden);

                break;
            case "unknown":
                _clear.SendFailure = new HttpRequestException("Synthetic.", new TimeoutException());

                break;
            case "resolve-throws":
                _clear.OnResolve = (_, _) => throw new HttpRequestException("Synthetic.");

                break;
            case "skipped":
                _clear.Resolution = SeerrClearResolution.Skip(SeerrClearSkipReason.RequestedSinceRanking);

                break;
            case "write-fails":
                _store.CompleteFollowUpFailure = new InvalidOperationException("Synthetic.");

                break;
        }

        var (lease, result) = await RunAsync();

        // Exactly what a deletion without a clear returns: no error, no stop input.
        Assert.Equal(DeletionAuditOutcome.Deleted, result.Outcome);
        Assert.True(result.DeleteRequestSent);
        Assert.Null(result.Error);
        Assert.Null(lease.TakeLastRefusal());

        var entry = _store.Single();
        Assert.Equal(DeletionAuditOutcome.Deleted, entry.Outcome);
        Assert.True(entry.DeleteRequestSent);

        // Nothing for the next lease check to find: no unresolved attempt, and the next item still passes.
        Assert.Empty(await _store.GetUnresolvedSentAttemptsAsync(null));
        Assert.Null(await lease.CheckItemAsync(Movie(2)));
    }

    [Fact]
    public async Task ResolutionGetsTheLeasesStopToken()
    {
        CancellationToken seen = default;

        _clear.OnResolve = (_, token) =>
        {
            seen = token;

            return Task.CompletedTask;
        };

        var (lease, _) = await RunAsync();

        Assert.Equal(lease.StopToken, seen);
    }

    [Fact]
    public async Task AStopAfterTheDelete_RecordsTheClearAsCancelled_AndTheDeletionStillReturnsDeleted()
    {
        _clear.OnResolve = null;

        var (_, result) = await RunAsync(async () => await _stop.CancelAsync());

        Assert.Equal(DeletionAuditOutcome.Deleted, result.Outcome);
        Assert.Null(result.Error);

        var row = _store.FollowUps[result.AuditId];
        Assert.Equal(SeerrClearState.Failed, row.State);
        Assert.Equal(SeerrClearFailureCategory.Cancelled, row.FailureCategory);
        Assert.Empty(_clear.Sent);
    }

    private async Task<(AutomationRunLease Lease, AutomatedAttemptResult Result)> RunAsync(Func<Task>? afterDelete = null)
    {
        var lease = new AutomationRunLease(_runId,
            _source,
            1,
            _source.LatestCompletedRun!.RunId,
            3,
            _source.Policy.Limits,
            _stop.Token,
            CancellationToken.None,
            _control,
            new FixedMasterSwitch(true),
            new StoreDeletionReviewService(_store, _live),
            _store,
            _runControl);

        Assert.Null(await lease.CheckItemAsync(Movie(1)));

        var context = new DeletionAuditContext(DeletionMediaKind.Movie, 1, lease.RunId, lease.AutomationPolicyVersion)
        {
            TmdbId = 601,
        };

        var auditor = new DeletionAuditor(_store,
            new AllowingDeletionSessionGate(),
            new DeletionTargetLocks(),
            _live,
            new FrozenClock(Now),
            NullLogger<DeletionAuditor>.Instance);

        var result = await auditor.ExecuteAutomatedAsync(context,
            lease,
            _ =>
            {
                context.RevalidationPolicyVersion = 3;
                context.ClearSeerrRecordAfterDeletion = true;
                context.RankingStartedUtc = Now.AddHours(-1);

                return Task.CompletedTask;
            },
            async () =>
            {
                if (afterDelete is not null)
                    await afterDelete();
            },
            _clear.Build());

        return (lease, result);
    }
}

/// <summary>A scripted Seerr clear: records every resolution and send, and answers as each test sets it up.</summary>
internal sealed class FakeClear
{
    private readonly List<SeerrClearRequest> _requests = [];
    private readonly List<int> _sent = [];

    public SeerrClearResolution Resolution { get; set; } = SeerrClearResolution.Plan(77);

    public bool ReturnNull { get; set; }

    /// <summary>Runs first in every resolution; a throw is the resolution's throw.</summary>
    public Func<SeerrClearRequest, CancellationToken, Task>? OnResolve { get; set; }

    public SeerrMediaRecordDeleteResult Answer { get; set; } = SeerrMediaRecordDeleteResult.Deleted;

    public Exception? SendFailure { get; set; }

    public Action? OnSend { get; set; }

    public IReadOnlyList<SeerrClearRequest> Requests => [.. _requests];

    public IReadOnlyList<int> Sent => [.. _sent];

    public SeerrClearFollowUp Build(bool configured = true) =>
        new(configured,
            async (request, token) =>
            {
                _requests.Add(request);

                if (OnResolve is not null)
                    await OnResolve(request, token);

                return ReturnNull
                    ? null!
                    : Resolution;
            },
            mediaId =>
            {
                _sent.Add(mediaId);
                OnSend?.Invoke();

                return SendFailure is null
                    ? Task.FromResult(Answer)
                    : Task.FromException<SeerrMediaRecordDeleteResult>(SendFailure);
            });
}
