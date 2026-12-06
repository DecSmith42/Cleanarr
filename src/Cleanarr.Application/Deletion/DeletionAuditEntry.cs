namespace Cleanarr.Application.Deletion;

public enum DeletionMediaKind
{
    Movie,
    Series,

    /// <summary>
    ///     The owned episode files of one season of a Sonarr series (design 06). <see cref="DeletionAuditEntry.ManagerId" />
    ///     is the series ID, and the entry's steps name the files.
    /// </summary>
    Season,
}

/// <summary>What requested a deletion.</summary>
public enum DeletionTrigger
{
    /// <summary>The delete button on a single ranking row.</summary>
    SingleRow,

    /// <summary>"Delete recommendations" through a selected rank.</summary>
    Bulk,

    /// <summary>
    ///     A scheduled automation run under an Execute-mode automation policy, while the pinned
    ///     <c>Automation:AllowExecution</c> switch is on. Only the automation runner records it: its
    ///     <c>MovieAutomationExecutor</c> and <c>TvAutomationExecutor</c> send a run's movies and whole series through
    ///     their management services' internal automated entry points to <c>DeletionAuditor.ExecuteAutomatedAsync</c>.
    ///     The public <c>DeletionAuditContext</c> constructor, the public delete methods,
    ///     <c>DeletionAuditor.ExecuteAsync</c> and <c>DeletionAuditor.ExecuteStepsAsync</c> refuse it.
    /// </summary>
    Automated,
}

public enum DeletionAuditOutcome
{
    /// <summary>
    ///     Revalidation passed and the DELETE request was about to be sent, but its outcome was never recorded. The
    ///     media may or may not have been deleted. For a season entry the steps say which requests were sent.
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

    /// <summary>
    ///     A season attempt that sent at least one file DELETE but did not end with every targeted file confirmed
    ///     gone: some files were deleted and some were not, or a request's outcome is unknown. Its
    ///     <see cref="DeletionAuditEntry.DeleteRequestSent" /> is always true, and it needs review.
    /// </summary>
    Incomplete,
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

    /// <summary>
    ///     A season attempt's step recheck found that Sonarr, the TV policy, or a TV protection rule changed after
    ///     revalidation, so no further file was deleted.
    /// </summary>
    ConditionsChanged,

    /// <summary>
    ///     A season attempt reached <see cref="DeletionAuditor.SeasonAttemptMaxDuration" /> after revalidation began, so no
    ///     further request was sent.
    /// </summary>
    TimeLimitReached,
}

/// <summary>What a season attempt does to the monitoring of the season's episodes.</summary>
public enum DeletionMonitoringChoice
{
    /// <summary>Unmonitor every episode of the season before any file is deleted.</summary>
    UnmonitorSeasonEpisodes,

    /// <summary>Leave monitoring as it is. Sonarr may download the episodes again.</summary>
    LeaveUnchanged,
}

/// <summary>One write request of a multi-step (season) attempt.</summary>
public enum DeletionStepKind
{
    /// <summary><c>PUT api/v3/episode/monitor</c> for every episode of the season.</summary>
    UnmonitorEpisodes,

    /// <summary><c>DELETE api/v3/episodefile/{id}</c> for one owned file.</summary>
    DeleteEpisodeFile,
}

/// <summary>
///     The state of one step. A step moves only forward: Planned to Sent or NotAttempted, and Sent to one result.
/// </summary>
public enum DeletionStepState
{
    /// <summary>Recorded by the write-ahead; never sent.</summary>
    Planned,

    /// <summary>Recorded as about to be sent. A step left here was sent, or about to be, and its result is unknown.</summary>
    Sent,

    /// <summary>Sonarr accepted the request.</summary>
    Succeeded,

    /// <summary>Sonarr answered 404 and a fresh read confirmed the file was gone.</summary>
    AlreadyAbsent,

    /// <summary>Sonarr answered with an error.</summary>
    Failed,

    /// <summary>No readable answer arrived; Sonarr may or may not have applied the request.</summary>
    Unknown,

    /// <summary>The attempt stopped before this step; it was never sent.</summary>
    NotAttempted,
}

/// <summary>
///     The audit record of one step of a season attempt. It holds a Sonarr file ID and size or an episode count only:
///     never a path, a title, or episode IDs.
/// </summary>
public sealed record DeletionAuditStep
{
    /// <summary>The step's place in the attempt, from 0. Steps run in this order.</summary>
    public required int Position { get; init; }

    public required DeletionStepKind Kind { get; init; }

    /// <summary>The Sonarr episode-file ID, for a <see cref="DeletionStepKind.DeleteEpisodeFile" /> step.</summary>
    public int? EpisodeFileId { get; init; }

    /// <summary>How many episodes, for a <see cref="DeletionStepKind.UnmonitorEpisodes" /> step.</summary>
    public int? EpisodeCount { get; init; }

    /// <summary>The file's size from the revalidated inventory, for a delete step.</summary>
    public long? SizeBytes { get; init; }

    public required DeletionStepState State { get; init; }

    public DeletionFailureCategory? FailureCategory { get; init; }

    /// <summary>When the step last changed state.</summary>
    public required DateTimeOffset UpdatedUtc { get; init; }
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
    ///     entry with this flag may have been applied by Radarr or Sonarr. A season entry sets it, one way, with its
    ///     first file step, never for the unmonitor step, so it says whether any file DELETE went out. Which writes
    ///     were sent comes from <see cref="Steps" />.
    /// </summary>
    public bool DeleteRequestSent { get; init; }

    public DeletionFailureCategory? FailureCategory { get; init; }

    /// <summary>
    ///     The revalidation vetoes when <see cref="Outcome" /> is <see cref="DeletionAuditOutcome.Refused" />.
    /// </summary>
    public IReadOnlyList<string> RefusalReasons { get; init; } = [];

    /// <summary>The admin's review of an unresolved attempt; null when it has none. Reading only.</summary>
    public DeletionAuditReview? Review { get; init; }

    /// <summary>The Sonarr season number, for a season entry.</summary>
    public int? SeasonNumber { get; init; }

    /// <summary>The confirmed monitoring choice, for a season entry that got that far.</summary>
    public DeletionMonitoringChoice? MonitoringChoice { get; init; }

    /// <summary>Sonarr's "unmonitor deleted episodes" setting as revalidation read it, for a season entry.</summary>
    public bool? SonarrAutoUnmonitor { get; init; }

    /// <summary>Whether Sonarr had a recycle bin as revalidation read it, for a season entry.</summary>
    public bool? RecycleBinConfigured { get; init; }

    /// <summary>
    ///     How many targeted files Sonarr still reported after the steps; null when there was no post-check or it
    ///     failed.
    /// </summary>
    public int? PostCheckRemainingFileCount { get; init; }

    /// <summary>
    ///     How many owned files of the season Sonarr reported after the steps that were not planned (imported during
    ///     the attempt); null when there was no post-check or it failed.
    /// </summary>
    public int? PostCheckNewFileCount { get; init; }

    /// <summary>
    ///     The steps of a season attempt, in order. Empty for every other entry, and for a season attempt that stopped
    ///     before its write-ahead.
    /// </summary>
    public IReadOnlyList<DeletionAuditStep> Steps { get; init; } = [];

    /// <summary>
    ///     The Seerr clear that followed a <see cref="DeletionAuditOutcome.Deleted" /> movie or series entry (design 09),
    ///     or null when there was none. It never changes <see cref="Outcome" /> or <see cref="DeleteRequestSent" />, and
    ///     no review, D17 exclusion or automation check reads it.
    /// </summary>
    public SeerrClearSummary? SeerrClear { get; init; }
}
