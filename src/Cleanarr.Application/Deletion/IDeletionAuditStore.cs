namespace Cleanarr.Application.Deletion;

/// <summary>Read-only access to the deletion audit trail.</summary>
public interface IDeletionAuditHistory
{
    /// <summary>Returns up to <paramref name="limit" /> entries, most recent attempt first.</summary>
    Task<IReadOnlyList<DeletionAuditEntry>> GetRecentAsync(int limit, CancellationToken cancellationToken = default);

    /// <summary>
    ///     Returns the manager IDs of entries of <paramref name="kinds" /> that may have changed their media since
    ///     <paramref name="since" />, by the rule in <see cref="DeletionChanges.Classify" />: an unreviewed Pending entry
    ///     of any age, or an entry that sent a DELETE and completed (or a Pending entry reviewed) at or after
    ///     <paramref name="since" />. Previews exclude these (design 06 D17).
    /// </summary>
    Task<DeletionChangedTargets> GetSentSinceAsync(
        DateTimeOffset since,
        IReadOnlySet<DeletionMediaKind> kinds,
        CancellationToken cancellationToken = default);
}

/// <summary>
///     Persists deletion audit entries. Implemented by infrastructure (EF Core/SQLite). Entries are append-only: the
///     only permitted change is recording the outcome of a pending entry, once.
/// </summary>
public interface IDeletionAuditStore : IDeletionAuditHistory
{
    /// <summary>Saves a new entry, throwing when it cannot be persisted.</summary>
    Task AddAsync(DeletionAuditEntry entry, CancellationToken cancellationToken = default);

    /// <summary>
    ///     Records the outcome of a <see cref="DeletionAuditOutcome.Pending" /> entry. Throws when the entry does not
    ///     exist or already has an outcome.
    /// </summary>
    Task CompleteAsync(
        Guid id,
        DeletionAuditOutcome outcome,
        DeletionFailureCategory? failureCategory,
        DateTimeOffset completedUtc,
        CancellationToken cancellationToken = default);

    /// <summary>
    ///     Returns every entry, of any age and with no row limit, whose outcome
    ///     <see cref="DeletionAttemptResolution.MayNeedReview" /> and that has no review, oldest first, limited to
    ///     <paramref name="kinds" /> when given. It does not know which attempts are live in this process: callers drop
    ///     Pending entries held by a live attempt (<see cref="IDeletionReviewService" /> does).
    /// </summary>
    Task<IReadOnlyList<DeletionAuditEntry>> GetUnresolvedSentAttemptsAsync(
        IReadOnlySet<DeletionMediaKind>? kinds,
        CancellationToken cancellationToken = default);

    /// <summary>
    ///     True when an entry of <paramref name="kind" /> with the given stable identity was deleted: its outcome is
    ///     Deleted, or its review is <see cref="DeletionAuditResolution.ConfirmedDeleted" />. An identity matches on
    ///     TMDb ID or TVDb ID; a null ID matches nothing.
    /// </summary>
    Task<bool> HasDeletedIdentityAsync(
        DeletionMediaKind kind,
        int? tmdbId,
        int? tvdbId,
        CancellationToken cancellationToken = default);

    /// <summary>
    ///     Appends a review. Throws <see cref="DeletionReviewRejectedException" /> when the entry does not exist, its
    ///     outcome needs no review, or it already has one. The check and the insert are one transaction.
    /// </summary>
    Task AddReviewAsync(DeletionAuditReview review, CancellationToken cancellationToken = default);
}

/// <summary>A review that cannot be recorded. The message is fixed text and names no media.</summary>
public sealed class DeletionReviewRejectedException(string message) : InvalidOperationException(message);
