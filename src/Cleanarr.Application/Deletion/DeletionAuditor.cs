using System.Text.Json;

namespace Cleanarr.Application.Deletion;

/// <summary>
///     Runs one explicitly confirmed deletion attempt so that it leaves exactly one audit entry.
///     <para>
///         A DELETE request is never sent without an audit record. Once revalidation passes, a pending entry is
///         saved first; if that write fails the deletion is blocked with
///         <see cref="DeletionAuditUnavailableException" />. After the request is sent its outcome is recorded, and if
///         that final write fails the entry stays pending, marking the media as possibly deleted rather than claiming
///         either result.
///     </para>
///     <para>
///         Attempts that stop before the DELETE (refused, identity changed, or failed) are recorded best-effort.
///         Their original exception always propagates, and a failed audit write is logged rather than allowed to mask
///         it. Nothing was deleted on those paths, so a lost entry cannot hide a deletion, and no audit failure can
///         turn into permission to delete.
///     </para>
///     <para>
///         Each attempt holds its target's <see cref="DeletionTargetLocks" /> lock from before revalidation until its
///         final audit write, so attempts on one target run one at a time and the later one revalidates against what
///         the earlier one left. An attempt that cannot get the lock in time is refused with
///         <see cref="DeletionTargetBusyException" /> and nothing is sent. From just before the pending entry until
///         the final audit write the attempt is registered in <see cref="ILiveDeletionAttempts" />.
///     </para>
/// </summary>
public sealed class DeletionAuditor
{
    private readonly IClock _clock;
    private readonly ILiveDeletionAttempts _liveAttempts;
    private readonly ILogger<DeletionAuditor> _logger;
    private readonly IDeletionSessionGate _sessionGate;
    private readonly IDeletionAuditStore _store;
    private readonly DeletionTargetLocks _targetLocks;

    internal DeletionAuditor(
        IDeletionAuditStore store,
        IDeletionSessionGate sessionGate,
        DeletionTargetLocks targetLocks,
        ILiveDeletionAttempts liveAttempts,
        IClock clock,
        ILogger<DeletionAuditor> logger)
    {
        _store = store;
        _sessionGate = sessionGate;
        _targetLocks = targetLocks;
        _liveAttempts = liveAttempts;
        _clock = clock;
        _logger = logger;
    }

    /// <param name="audit">The attempt's audit facts, which <paramref name="revalidateAsync" /> may fill in.</param>
    /// <param name="revalidateAsync">
    ///     Execution-time revalidation. It completes only when the deletion may proceed and otherwise throws, e.g.
    ///     <see cref="DeletionRefusedException" /> or <see cref="DeletionIdentityChangedException" />.
    /// </param>
    /// <param name="deleteAsync">Sends the DELETE request to Radarr or Sonarr.</param>
    /// <param name="cancellationToken">The caller's cancellation token, used to recognize cancelled attempts.</param>
    public async Task ExecuteAsync(
        DeletionAuditContext audit,
        Func<Task> revalidateAsync,
        Func<Task> deleteAsync,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(audit);
        ArgumentNullException.ThrowIfNull(revalidateAsync);
        ArgumentNullException.ThrowIfNull(deleteAsync);

        // The manual path passes the session gate; an automated attempt must never use it, or claim to be manual.
        if (audit.Trigger == DeletionTrigger.Automated || audit.AutomationRunId is not null)
            throw new ArgumentException("An automated deletion attempt cannot use the manual deletion path.",
                nameof(audit));

        var id = Guid.NewGuid();
        var attemptedUtc = _clock.UtcNow;
        IAsyncDisposable targetLock;

        try
        {
            // Before revalidation, so a later attempt on the same target revalidates only after this one has ended.
            targetLock = await _targetLocks
                .AcquireAsync(DeletionTargetKey.For(audit.MediaKind, audit.ManagerId), cancellationToken)
                .ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            await TryAddAsync(DescribeStoppedAttempt(audit.ToEntry(id, attemptedUtc, DeletionAuditOutcome.Failed),
                    exception,
                    cancellationToken))
                .ConfigureAwait(false);

            throw;
        }

        // Released only after the attempt's final audit write.
        await using (targetLock.ConfigureAwait(false))
        {
            await ExecuteLockedAsync(audit, id, attemptedUtc, revalidateAsync, deleteAsync, cancellationToken)
                .ConfigureAwait(false);
        }
    }

    private async Task ExecuteLockedAsync(
        DeletionAuditContext audit,
        Guid id,
        DateTimeOffset attemptedUtc,
        Func<Task> revalidateAsync,
        Func<Task> deleteAsync,
        CancellationToken cancellationToken)
    {
        try
        {
            await revalidateAsync()
                .ConfigureAwait(false);

            // After revalidation, which can take a while, and before the pending entry, so that a session that ended
            // is audited as a refusal with no DELETE recorded as sent.
            await _sessionGate
                .EnsureActiveAsync(cancellationToken)
                .ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            await TryAddAsync(DescribeStoppedAttempt(audit.ToEntry(id, attemptedUtc, DeletionAuditOutcome.Failed),
                    exception,
                    cancellationToken))
                .ConfigureAwait(false);

            throw;
        }

        // Live from before the pending entry exists until after its outcome is recorded, so a pending entry that is not
        // live always belongs to an attempt that has ended.
        using var live = _liveAttempts.Register(id);

        var pending = audit.ToEntry(id, attemptedUtc, DeletionAuditOutcome.Pending) with
        {
            DeleteRequestSent = true,
        };

        try
        {
            await _store
                .AddAsync(pending, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            var cancelled = exception is OperationCanceledException && cancellationToken.IsCancellationRequested;

            // Reusing the ID keeps one entry per attempt even if the interrupted write was in fact committed.
            await TryAddAsync(pending with
                {
                    Outcome = DeletionAuditOutcome.Failed,
                    DeleteRequestSent = false,
                    FailureCategory = cancelled
                        ? DeletionFailureCategory.Cancelled
                        : DeletionFailureCategory.AuditUnavailable,
                    CompletedUtc = _clock.UtcNow,
                })
                .ConfigureAwait(false);

            if (cancelled)
                throw;

            _logger.LogError("Deletion audit entry {AuditId} could not be saved ({ExceptionType}); deletion blocked.",
                id,
                exception.GetType()
                    .Name);

            throw new DeletionAuditUnavailableException(exception);
        }

        try
        {
            await deleteAsync()
                .ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            await TryCompleteAsync(id, DeletionAuditOutcome.Failed, Categorize(exception, cancellationToken))
                .ConfigureAwait(false);

            throw;
        }

        await TryCompleteAsync(id, DeletionAuditOutcome.Deleted, null)
            .ConfigureAwait(false);
    }

    private DeletionAuditEntry DescribeStoppedAttempt(
        DeletionAuditEntry entry,
        Exception exception,
        CancellationToken cancellationToken) =>
        exception switch
        {
            DeletionRefusedException refused => entry with
            {
                Outcome = DeletionAuditOutcome.Refused,
                RefusalReasons = refused.Reasons,
                CompletedUtc = _clock.UtcNow,
            },
            DeletionIdentityChangedException => entry with
            {
                Outcome = DeletionAuditOutcome.IdentityChanged,
                CompletedUtc = _clock.UtcNow,
            },
            _ => entry with
            {
                Outcome = DeletionAuditOutcome.Failed,
                FailureCategory = Categorize(exception, cancellationToken),
                CompletedUtc = _clock.UtcNow,
            },
        };

    private static DeletionFailureCategory Categorize(Exception exception, CancellationToken cancellationToken) =>
        exception switch
        {
            OperationCanceledException when cancellationToken.IsCancellationRequested =>
                DeletionFailureCategory.Cancelled,

            // HttpClient reports its own timeout as a cancellation the caller did not request.
            OperationCanceledException or TimeoutException => DeletionFailureCategory.Timeout,
            JsonException or InvalidDataException => DeletionFailureCategory.InvalidResponse,
            HttpRequestException or IOException => DeletionFailureCategory.ServiceUnavailable,
            _ => DeletionFailureCategory.Unexpected,
        };

    /// <summary>
    ///     Audit writes after the decision use no cancellation token, so a cancelled caller cannot leave the attempt
    ///     unrecorded.
    /// </summary>
    private async Task TryAddAsync(DeletionAuditEntry entry)
    {
        try
        {
            await _store
                .AddAsync(entry, CancellationToken.None)
                .ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            _logger.LogError("Deletion audit entry {AuditId} ({Outcome}) could not be saved ({ExceptionType}).",
                entry.Id,
                entry.Outcome,
                exception.GetType()
                    .Name);
        }
    }

    private async Task TryCompleteAsync(Guid id, DeletionAuditOutcome outcome, DeletionFailureCategory? category)
    {
        try
        {
            await _store
                .CompleteAsync(id, outcome, category, _clock.UtcNow, CancellationToken.None)
                .ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            // The entry stays pending, which records the DELETE as sent with an unknown outcome.
            _logger.LogError("Deletion audit entry {AuditId} could not record outcome {Outcome} ({ExceptionType}); " +
                            "it remains pending.",
                id,
                outcome,
                exception.GetType()
                    .Name);
        }
    }
}
