namespace Cleanarr.Application.Deletion;

/// <summary>
///     What an admin found when checking Radarr or Sonarr after an attempt whose outcome is unknown or may be partial.
///     A review never changes the audit entry: the entry keeps the outcome Cleanarr recorded.
/// </summary>
public enum DeletionAuditResolution
{
    /// <summary>The media was deleted. For a movie or whole series this counts as deleted for automation.</summary>
    ConfirmedDeleted,

    /// <summary>The attempt was partly applied: some of the media was deleted and some remains.</summary>
    ConfirmedPartial,

    /// <summary>Nothing was deleted.</summary>
    ConfirmedNotDeleted,
}

/// <summary>
///     An admin's review of one unresolved deletion attempt. It has no free-text field, so nothing unsafe can be typed
///     into the audit trail. At most one review exists per audit entry.
/// </summary>
public sealed record DeletionAuditReview(Guid AuditId, DeletionAuditResolution Resolution, DateTimeOffset ReviewedUtc);

/// <summary>Which audit entries need an admin's review.</summary>
public static class DeletionAttemptResolution
{
    /// <summary>
    ///     True for an outcome that may have been applied without Cleanarr knowing the result: a Pending entry (the
    ///     DELETE was sent or about to be, and no outcome was recorded), any Incomplete entry (a season attempt that
    ///     deleted some files, or whose outcome for a file is unknown), or a Failed entry with the DELETE sent. Such an
    ///     entry is unresolved until it has a review, except that a Pending entry still held by a live attempt in this
    ///     process is in flight, not unresolved. A Failed or Refused season entry with no file DELETE sent is resolved,
    ///     even when its unmonitor step went out. <c>DeletionAuditRepository.GetUnresolvedSentAttemptsAsync</c>
    ///     applies the same rule in SQL; keep the two in step.
    /// </summary>
    public static bool MayNeedReview(DeletionAuditOutcome outcome, bool deleteRequestSent) =>
        outcome is DeletionAuditOutcome.Pending or DeletionAuditOutcome.Incomplete ||
        (outcome == DeletionAuditOutcome.Failed && deleteRequestSent);

    /// <summary>
    ///     The media kinds one library's unresolved attempts cover: movies are Movie entries, and TV is Series and
    ///     Season entries.
    /// </summary>
    public static IReadOnlySet<DeletionMediaKind> KindsFor(Automation.AutomationLibrary library) =>
        library switch
        {
            Automation.AutomationLibrary.Movies => MovieKinds,
            Automation.AutomationLibrary.Television => TelevisionKinds,
            _ => throw new ArgumentOutOfRangeException(nameof(library), library, "Unknown automation library."),
        };

    private static readonly IReadOnlySet<DeletionMediaKind> MovieKinds =
        new HashSet<DeletionMediaKind> { DeletionMediaKind.Movie };

    private static readonly IReadOnlySet<DeletionMediaKind> TelevisionKinds =
        new HashSet<DeletionMediaKind> { DeletionMediaKind.Series, DeletionMediaKind.Season };
}
