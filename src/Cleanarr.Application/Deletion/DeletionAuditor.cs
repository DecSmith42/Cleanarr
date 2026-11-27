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
/// </summary>
public sealed class DeletionAuditor(
    IDeletionAuditStore store,
    IDeletionSessionGate sessionGate,
    IClock clock,
    ILogger<DeletionAuditor> logger)
{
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

        var id = Guid.NewGuid();
        var attemptedUtc = clock.UtcNow;

        try
        {
            await revalidateAsync()
                .ConfigureAwait(false);

            // After revalidation, which can take a while, and before the pending entry, so that a session that ended
            // is audited as a refusal with no DELETE recorded as sent.
            await sessionGate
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

        var pending = audit.ToEntry(id, attemptedUtc, DeletionAuditOutcome.Pending) with
        {
            DeleteRequestSent = true,
        };

        try
        {
            await store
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
                    CompletedUtc = clock.UtcNow,
                })
                .ConfigureAwait(false);

            if (cancelled)
                throw;

            logger.LogError("Deletion audit entry {AuditId} could not be saved ({ExceptionType}); deletion blocked.",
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
                CompletedUtc = clock.UtcNow,
            },
            DeletionIdentityChangedException => entry with
            {
                Outcome = DeletionAuditOutcome.IdentityChanged,
                CompletedUtc = clock.UtcNow,
            },
            _ => entry with
            {
                Outcome = DeletionAuditOutcome.Failed,
                FailureCategory = Categorize(exception, cancellationToken),
                CompletedUtc = clock.UtcNow,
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
            await store
                .AddAsync(entry, CancellationToken.None)
                .ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            logger.LogError("Deletion audit entry {AuditId} ({Outcome}) could not be saved ({ExceptionType}).",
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
            await store
                .CompleteAsync(id, outcome, category, clock.UtcNow, CancellationToken.None)
                .ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            // The entry stays pending, which records the DELETE as sent with an unknown outcome.
            logger.LogError("Deletion audit entry {AuditId} could not record outcome {Outcome} ({ExceptionType}); " +
                            "it remains pending.",
                id,
                outcome,
                exception.GetType()
                    .Name);
        }
    }
}
