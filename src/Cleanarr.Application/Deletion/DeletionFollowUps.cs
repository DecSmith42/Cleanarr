namespace Cleanarr.Application.Deletion;

/// <summary>What an audited follow-up step after a deletion does (design 09 section 9.3).</summary>
public enum DeletionFollowUpKind
{
    /// <summary>Clear the deleted item's Seerr media record with one <c>DELETE api/v1/media/{id}</c>.</summary>
    ClearSeerrMediaRecord,
}

/// <summary>
///     The state of a Seerr clear. It moves only forward: Planned to Skipped or Failed (nothing sent), or Planned to Sent
///     and Sent to Cleared, Failed or Unknown. A row left Planned was never sent; a row left Sent was sent, or about to
///     be, and its result is unknown.
/// </summary>
public enum SeerrClearState
{
    /// <summary>Recorded by the write-ahead; nothing sent.</summary>
    Planned,

    /// <summary>Recorded as about to be sent, with the media ID. A row left here has an unknown result.</summary>
    Sent,

    /// <summary>Seerr answered 204: the record is gone (Seerr answers the same when it was already gone).</summary>
    Cleared,

    /// <summary>Resolution decided not to send anything; <see cref="SeerrClearSummary.Reason" /> says why.</summary>
    Skipped,

    /// <summary>
    ///     Nothing was sent because resolution failed, or Seerr answered with an error or an unexpected success status.
    ///     <see cref="SeerrClearSummary.FailureCategory" /> says why.
    /// </summary>
    Failed,

    /// <summary>
    ///     The DELETE was sent and no readable answer arrived, or the row cannot be read back; Seerr may or may not have
    ///     removed the record.
    /// </summary>
    Unknown,
}

/// <summary>Why a Seerr clear sent nothing (design 09 section 9.2).</summary>
public enum SeerrClearSkipReason
{
    /// <summary>No request in Seerr's history references the deleted item.</summary>
    NothingToClear,

    /// <summary>The item's requests are on more than one media record, or a TV identity conflict or gap.</summary>
    Ambiguous,

    /// <summary>A request was made at or after the cut-off, so the admin could not have seen it.</summary>
    RequestedSinceRanking,

    /// <summary>The record also holds 4K data: a 4K request, or a 4K status other than unknown or deleted.</summary>
    Shared4k,
}

/// <summary>
///     A coarse, safe Seerr clear failure category (design 09 section 9.4). Raw exception text is never stored.
/// </summary>
public enum SeerrClearFailureCategory
{
    /// <summary>
    ///     The key lacks <c>ADMIN</c> or <c>MANAGE_REQUESTS</c>, or Seerr answered 403 (or, to a read, 401). A 401 to the
    ///     DELETE is <see cref="InvalidResponse" />, as design 09 section 9.4 maps every other 4xx.
    /// </summary>
    PermissionDenied,

    /// <summary>Seerr could not be reached, or answered a 5xx (or, for a read, another error status).</summary>
    ServiceUnavailable,

    /// <summary>A request timed out.</summary>
    Timeout,

    /// <summary>Seerr's answer could not be read, was a redirect, or was a status the clear does not expect.</summary>
    InvalidResponse,

    /// <summary>Seerr is not configured.</summary>
    NotConfigured,

    /// <summary>The caller cancelled before the DELETE was sent.</summary>
    Cancelled,

    /// <summary>Any other error.</summary>
    Unexpected,
}

/// <summary>The write-ahead of one follow-up step: a <see cref="SeerrClearState.Planned" /> row.</summary>
/// <param name="AuditEntryId">The audit entry whose <c>Deleted</c> outcome the step follows.</param>
/// <param name="Kind">The step's kind; one row per entry and kind.</param>
/// <param name="PolicyVersion">The library policy version whose flag asked for the step.</param>
/// <param name="PlannedUtc">When the row was written.</param>
public sealed record DeletionAuditFollowUp(
    Guid AuditEntryId,
    DeletionFollowUpKind Kind,
    int PolicyVersion,
    DateTimeOffset PlannedUtc
);

/// <summary>
///     How a Seerr clear ended: Skipped with a reason, Failed or Unknown with a category, or Cleared with neither.
///     <see cref="IsValidFrom" /> is the one statement of which result may follow which state.
/// </summary>
public sealed record SeerrClearResult
{
    private SeerrClearResult(
        SeerrClearState state,
        SeerrClearSkipReason? reason,
        SeerrClearFailureCategory? failureCategory)
    {
        State = state;
        Reason = reason;
        FailureCategory = failureCategory;
    }

    public SeerrClearState State { get; }

    public SeerrClearSkipReason? Reason { get; }

    public SeerrClearFailureCategory? FailureCategory { get; }

    public static SeerrClearResult Cleared { get; } = new(SeerrClearState.Cleared, null, null);

    public static SeerrClearResult Skipped(SeerrClearSkipReason reason) =>
        new(SeerrClearState.Skipped, Defined(reason), null);

    public static SeerrClearResult Failed(SeerrClearFailureCategory category) =>
        new(SeerrClearState.Failed, null, Defined(category));

    public static SeerrClearResult Unknown(SeerrClearFailureCategory category) =>
        new(SeerrClearState.Unknown, null, Defined(category));

    /// <summary>
    ///     Whether this result may follow <paramref name="state" />: Skipped or Failed after Planned (nothing sent), and
    ///     Cleared, Failed or Unknown after Sent.
    /// </summary>
    public bool IsValidFrom(SeerrClearState state) =>
        (state, State) switch
        {
            (SeerrClearState.Planned, SeerrClearState.Skipped or SeerrClearState.Failed) => true,
            (SeerrClearState.Sent, SeerrClearState.Cleared or SeerrClearState.Failed or SeerrClearState.Unknown) => true,
            _ => false,
        };

    private static T Defined<T>(T value)
        where T : struct, Enum =>
        Enum.IsDefined(value)
            ? value
            : throw new ArgumentOutOfRangeException(nameof(value), value, "Unknown value.");
}

/// <summary>
///     The Seerr clear that followed one deletion, for <c>/deletions</c>. It holds Seerr's internal media ID and fixed
///     codes only: never a title, requester, request ID, URL or exception text.
/// </summary>
public sealed record SeerrClearSummary
{
    public required SeerrClearState State { get; init; }

    /// <summary>Set for <see cref="SeerrClearState.Skipped" /> only.</summary>
    public SeerrClearSkipReason? Reason { get; init; }

    /// <summary>Set for <see cref="SeerrClearState.Failed" /> and, when known, <see cref="SeerrClearState.Unknown" />.</summary>
    public SeerrClearFailureCategory? FailureCategory { get; init; }

    /// <summary>Seerr's media record ID, set once the row reached Sent.</summary>
    public int? SeerrMediaId { get; init; }

    /// <summary>The library policy version that asked for the clear.</summary>
    public required int PolicyVersion { get; init; }

    public required DateTimeOffset PlannedUtc { get; init; }

    public DateTimeOffset? SentUtc { get; init; }

    public DateTimeOffset? CompletedUtc { get; init; }
}
