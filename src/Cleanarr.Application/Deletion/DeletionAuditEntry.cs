namespace Cleanarr.Application.Deletion;

public enum DeletionMediaKind
{
    Movie,
    Series,
}

/// <summary>What requested a deletion.</summary>
public enum DeletionTrigger
{
    /// <summary>The delete button on a single ranking row.</summary>
    SingleRow,

    /// <summary>"Delete recommendations" through a selected rank.</summary>
    Bulk,

    /// <summary>
    ///     A scheduled automation run under an Execute-mode automation policy. The public delete methods and
    ///     <see cref="DeletionAuditor.ExecuteAsync" /> refuse it: only the automation runner may record it, and no
    ///     version of Cleanarr has that runner yet.
    /// </summary>
    Automated,
}

public enum DeletionAuditOutcome
{
    /// <summary>
    ///     Revalidation passed and the DELETE request was about to be sent, but its outcome was never recorded. The
    ///     media may or may not have been deleted.
    /// </summary>
    Pending,

    /// <summary>Radarr or Sonarr accepted the DELETE request.</summary>
    Deleted,

    /// <summary>Execution-time revalidation vetoed the deletion; nothing was sent.</summary>
    Refused,

    /// <summary>
    ///     The record no longer exists, now belongs to other media, or has no stable identity; nothing was sent.
    /// </summary>
    IdentityChanged,

    /// <summary>The attempt failed with an error; <see cref="DeletionAuditEntry.FailureCategory" /> says why.</summary>
    Failed,
}

/// <summary>
///     A coarse, safe failure category. Raw exception text is never audited because it can carry URIs, response
///     bodies, or other source detail.
/// </summary>
public enum DeletionFailureCategory
{
    /// <summary>The caller cancelled the attempt.</summary>
    Cancelled,

    /// <summary>A source request timed out.</summary>
    Timeout,

    /// <summary>Radarr, Sonarr, or TMDb could not be reached or returned an unsuccessful HTTP status.</summary>
    ServiceUnavailable,

    /// <summary>A source returned a response that could not be read.</summary>
    InvalidResponse,

    /// <summary>The write-ahead audit entry could not be saved, so the DELETE request was never sent.</summary>
    AuditUnavailable,

    /// <summary>Any other error.</summary>
    Unexpected,
}

/// <summary>One weighted rule contribution from the ranking that recommended the deleted media.</summary>
public sealed record DeletionAuditScoreContribution(
    string RuleId,
    string DisplayName,
    double NormalizedValue,
    double Weight,
    double WeightedValue
);

/// <summary>The target's snapshot in the latest completed ranking run at the time of the attempt.</summary>
public sealed record DeletionAuditRanking
{
    public required Guid RunId { get; init; }

    public required int PolicyVersion { get; init; }

    /// <summary>Null when the ranking could not score the target.</summary>
    public double? TotalScore { get; init; }

    public IReadOnlyList<DeletionAuditScoreContribution> Contributions { get; init; } = [];
}

/// <summary>
///     The persisted audit record of one explicitly confirmed movie or series deletion attempt. It holds stable
///     identifiers, the display title, ranking context, and a safe outcome only: never credentials, URIs, raw
///     exception text, or individual watch activity.
/// </summary>
public sealed record DeletionAuditEntry
{
    public required Guid Id { get; init; }

    public required DeletionMediaKind MediaKind { get; init; }

    /// <summary>The Radarr movie ID or Sonarr series ID the DELETE request targets.</summary>
    public required int ManagerId { get; init; }

    public int? TmdbId { get; init; }

    public int? TvdbId { get; init; }

    /// <summary>The title from the latest ranking or, failing that, the matching manager record.</summary>
    public string? Title { get; init; }

    public required DeletionTrigger Trigger { get; init; }

    public required DateTimeOffset AttemptedUtc { get; init; }

    /// <summary>
    ///     When the outcome was recorded; null while <see cref="Outcome" /> is
    ///     <see cref="DeletionAuditOutcome.Pending" />.
    /// </summary>
    public DateTimeOffset? CompletedUtc { get; init; }

    /// <summary>Null when the target was not part of the latest completed ranking.</summary>
    public DeletionAuditRanking? Ranking { get; init; }

    /// <summary>The current policy version execution-time revalidation evaluated, when it was loaded.</summary>
    public int? RevalidationPolicyVersion { get; init; }

    /// <summary>The automation run that made the attempt; null unless <see cref="Trigger" /> is Automated.</summary>
    public Guid? AutomationRunId { get; init; }

    /// <summary>
    ///     The automation policy version the run was pinned to; null unless <see cref="Trigger" /> is Automated.
    /// </summary>
    public int? AutomationPolicyVersion { get; init; }

    public required DeletionAuditOutcome Outcome { get; init; }

    /// <summary>
    ///     True once revalidation passed and the DELETE request was sent or about to be sent. A pending or failed
    ///     entry with this flag may have been applied by Radarr or Sonarr.
    /// </summary>
    public bool DeleteRequestSent { get; init; }

    public DeletionFailureCategory? FailureCategory { get; init; }

    /// <summary>
    ///     The revalidation vetoes when <see cref="Outcome" /> is <see cref="DeletionAuditOutcome.Refused" />.
    /// </summary>
    public IReadOnlyList<string> RefusalReasons { get; init; } = [];

    /// <summary>The admin's review of an unresolved attempt; null when it has none. Reading only.</summary>
    public DeletionAuditReview? Review { get; init; }
}
