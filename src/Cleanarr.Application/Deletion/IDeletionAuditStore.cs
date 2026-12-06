namespace Cleanarr.Application.Deletion;

/// <summary>Read-only access to the deletion audit trail.</summary>
public interface IDeletionAuditHistory
{
    /// <summary>Returns up to <paramref name="limit" /> entries, most recent attempt first.</summary>
    Task<IReadOnlyList<DeletionAuditEntry>> GetRecentAsync(int limit, CancellationToken cancellationToken = default);

    /// <summary>
    ///     Returns the most recent entry, with its steps, of every season that has a <see cref="DeletionMediaKind.Season" />
    ///     entry: one per Sonarr series ID and season number.
    /// </summary>
    Task<IReadOnlyList<DeletionAuditEntry>> GetLatestSeasonAttemptsAsync(CancellationToken cancellationToken = default);

    /// <summary>
    ///     Returns the manager IDs of entries of <paramref name="kinds" /> that may have changed their media since
    ///     <paramref name="since" />, by the rule in <see cref="DeletionChanges.Classify" />: an unreviewed Pending entry
    ///     of any age, or an entry that sent a DELETE and completed (or a Pending entry reviewed) at or after
    ///     <paramref name="since" />. The TV and movie previews exclude these (design 06 D17).
    /// </summary>
    Task<DeletionChangedTargets> GetSentSinceAsync(
        DateTimeOffset since,
        IReadOnlySet<DeletionMediaKind> kinds,
        CancellationToken cancellationToken = default);
}

/// <summary>
///     Persists deletion audit entries. Implemented by infrastructure (EF Core/SQLite). Entries are append-only. The
///     only permitted changes, each one way and each enforced by a single conditional write, are:
///     <list type="bullet">
///         <item>a new entry: Pending with every step Planned (<see cref="AddWithStepsAsync" />), or any entry with no
///         steps (<see cref="AddAsync" />);</item>
///         <item>a step from Planned to Sent, which for the first file step also sets the entry's
///         <see cref="DeletionAuditEntry.DeleteRequestSent" /> from false to true (<see cref="MarkStepSentAsync" />);</item>
///         <item>a step from Sent to Succeeded, AlreadyAbsent, Failed, or Unknown (<see cref="RecordStepResultAsync" />);</item>
///         <item>a step from Planned to NotAttempted (<see cref="MarkStepsNotAttemptedAsync" />);</item>
///         <item>a Pending entry to its outcome, once: Deleted or Failed with no steps (<see cref="CompleteAsync" />);
///         Deleted, Incomplete, or Failed with steps (<see cref="CompleteStepsAsync" />); or Refused with steps while
///         no file DELETE was sent (<see cref="CompleteRefusedAsync" />);</item>
///         <item>a review, once (<see cref="AddReviewAsync" />), which never changes the entry;</item>
///         <item>a follow-up row after a Deleted movie or series entry (design 09), one per entry and kind, which never
///         changes the entry: inserted Planned (<see cref="AddFollowUpAsync" />), then Planned to Sent
///         (<see cref="MarkFollowUpSentAsync" />), then to its result once (<see cref="CompleteFollowUpAsync" />).</item>
///     </list>
/// </summary>
public interface IDeletionAuditStore : IDeletionAuditHistory
{
    /// <summary>Saves a new entry with no steps, throwing when it cannot be persisted.</summary>
    Task AddAsync(DeletionAuditEntry entry, CancellationToken cancellationToken = default);

    /// <summary>
    ///     The write-ahead of a multi-step attempt: saves a <see cref="DeletionAuditOutcome.Pending" /> entry with
    ///     <see cref="DeletionAuditEntry.DeleteRequestSent" /> false and every step
    ///     <see cref="DeletionStepState.Planned" />, in one transaction. Throws when it cannot be persisted.
    /// </summary>
    Task AddWithStepsAsync(DeletionAuditEntry entry, CancellationToken cancellationToken = default);

    /// <summary>
    ///     Moves one step from Planned to Sent while its entry is Pending. For a
    ///     <see cref="DeletionStepKind.DeleteEpisodeFile" /> step on an entry whose
    ///     <see cref="DeletionAuditEntry.DeleteRequestSent" /> is still false, the same transaction sets it to true;
    ///     nothing ever clears it. Throws unless exactly that step changed.
    /// </summary>
    Task MarkStepSentAsync(
        Guid auditId,
        int position,
        DateTimeOffset updatedUtc,
        CancellationToken cancellationToken = default);

    /// <summary>
    ///     Moves one step from Sent to <paramref name="state" />, which must be Succeeded, AlreadyAbsent, Failed, or
    ///     Unknown. Throws unless exactly that step changed.
    /// </summary>
    Task RecordStepResultAsync(
        Guid auditId,
        int position,
        DeletionStepState state,
        DeletionFailureCategory? failureCategory,
        DateTimeOffset updatedUtc,
        CancellationToken cancellationToken = default);

    /// <summary>
    ///     Moves every Planned step at or after <paramref name="fromPosition" /> to NotAttempted, and returns how many
    ///     changed. Steps in any other state are left alone.
    /// </summary>
    Task<int> MarkStepsNotAttemptedAsync(
        Guid auditId,
        int fromPosition,
        DeletionFailureCategory? failureCategory,
        DateTimeOffset updatedUtc,
        CancellationToken cancellationToken = default);

    /// <summary>
    ///     Records the outcome of a <see cref="DeletionAuditOutcome.Pending" /> entry with no steps: Deleted or Failed.
    ///     Throws when the entry does not exist, has steps, or already has an outcome.
    /// </summary>
    Task CompleteAsync(
        Guid id,
        DeletionAuditOutcome outcome,
        DeletionFailureCategory? failureCategory,
        DateTimeOffset completedUtc,
        CancellationToken cancellationToken = default);

    /// <summary>
    ///     Records the outcome of a <see cref="DeletionAuditOutcome.Pending" /> entry with steps, Deleted, Incomplete,
    ///     or Failed, with the post-check counts in the same update. Throws when the entry does not exist, has no
    ///     steps, or already has an outcome.
    /// </summary>
    Task CompleteStepsAsync(
        Guid id,
        DeletionAuditOutcome outcome,
        DeletionFailureCategory? failureCategory,
        DeletionPostCheck? postCheck,
        DateTimeOffset completedUtc,
        CancellationToken cancellationToken = default);

    /// <summary>
    ///     Records a <see cref="DeletionAuditOutcome.Refused" /> outcome for a Pending entry with steps whose
    ///     <see cref="DeletionAuditEntry.DeleteRequestSent" /> is still false (a step recheck or the duration cap
    ///     stopped it before any file DELETE), and inserts its one refusal reason, in one transaction. Throws when the
    ///     entry does not exist, has no steps, already has an outcome, or sent a file DELETE.
    /// </summary>
    Task CompleteRefusedAsync(
        Guid id,
        DeletionFailureCategory failureCategory,
        string reason,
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

    /// <summary>
    ///     The write-ahead of a follow-up step: inserts its <see cref="SeerrClearState.Planned" /> row. Throws unless the
    ///     entry exists, is a <see cref="DeletionMediaKind.Movie" /> or <see cref="DeletionMediaKind.Series" /> entry,
    ///     and is <see cref="DeletionAuditOutcome.Deleted" />, or when the entry already has a row of that kind. The check
    ///     and the insert are one transaction.
    /// </summary>
    Task AddFollowUpAsync(DeletionAuditFollowUp followUp, CancellationToken cancellationToken = default);

    /// <summary>
    ///     Moves a follow-up row from Planned to Sent, recording Seerr's media ID and the send time. Throws unless exactly
    ///     that row changed.
    /// </summary>
    Task MarkFollowUpSentAsync(
        Guid auditEntryId,
        DeletionFollowUpKind kind,
        int seerrMediaId,
        DateTimeOffset sentUtc,
        CancellationToken cancellationToken = default);

    /// <summary>
    ///     Moves a follow-up row from <paramref name="expectedState" /> to <paramref name="result" />, once: Planned to
    ///     Skipped or Failed, or Sent to Cleared, Failed or Unknown (<see cref="SeerrClearResult.IsValidFrom" />). Throws
    ///     for any other pair, or unless exactly that row changed.
    /// </summary>
    Task CompleteFollowUpAsync(
        Guid auditEntryId,
        DeletionFollowUpKind kind,
        SeerrClearState expectedState,
        SeerrClearResult result,
        DateTimeOffset completedUtc,
        CancellationToken cancellationToken = default);
}

/// <summary>A review that cannot be recorded. The message is fixed text and names no media.</summary>
public sealed class DeletionReviewRejectedException(string message) : InvalidOperationException(message);
