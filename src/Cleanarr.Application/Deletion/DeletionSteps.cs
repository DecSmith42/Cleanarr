namespace Cleanarr.Application.Deletion;

/// <summary>
///     One planned write of a multi-step (season) attempt. Episode IDs stay in memory for the step recheck and the
///     unmonitor request; the audit stores only a count.
/// </summary>
public sealed record DeletionStep
{
    private DeletionStep(DeletionStepKind kind, int? episodeFileId, long? sizeBytes, IReadOnlyList<int> episodeIds)
    {
        Kind = kind;
        EpisodeFileId = episodeFileId;
        SizeBytes = sizeBytes;
        EpisodeIds = episodeIds;
    }

    public DeletionStepKind Kind { get; }

    /// <summary>The Sonarr episode-file ID of a delete step; null for an unmonitor step.</summary>
    public int? EpisodeFileId { get; }

    /// <summary>The file's size from the revalidated inventory, for a delete step.</summary>
    public long? SizeBytes { get; }

    /// <summary>
    ///     For an unmonitor step, the episodes to unmonitor. For a delete step, the revalidated episodes that reference
    ///     the file, which the step recheck compares against.
    /// </summary>
    public IReadOnlyList<int> EpisodeIds { get; }

    /// <summary>A step that unmonitors exactly <paramref name="episodeIds" />.</summary>
    public static DeletionStep UnmonitorEpisodes(IReadOnlyList<int> episodeIds)
    {
        ArgumentNullException.ThrowIfNull(episodeIds);

        if (episodeIds.Count == 0 || episodeIds.Any(id => id <= 0) || episodeIds.Distinct().Count() != episodeIds.Count)
            throw new ArgumentException("An unmonitor step needs distinct, positive episode IDs.", nameof(episodeIds));

        return new(DeletionStepKind.UnmonitorEpisodes, null, null, episodeIds.ToArray());
    }

    /// <summary>A step that deletes one episode file referenced by <paramref name="episodeIds" />.</summary>
    public static DeletionStep DeleteEpisodeFile(int episodeFileId, long sizeBytes, IReadOnlyList<int> episodeIds)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(episodeFileId);
        ArgumentOutOfRangeException.ThrowIfNegative(sizeBytes);
        ArgumentNullException.ThrowIfNull(episodeIds);

        if (episodeIds.Any(id => id <= 0) || episodeIds.Distinct().Count() != episodeIds.Count)
            throw new ArgumentException("A file's episode IDs must be distinct and positive.", nameof(episodeIds));

        return new(DeletionStepKind.DeleteEpisodeFile, episodeFileId, sizeBytes, episodeIds.ToArray());
    }
}

/// <summary>What revalidation of a multi-step attempt returns when the attempt may proceed.</summary>
/// <param name="RevalidationStartedUtc">
///     When revalidation began. The step rechecks and <see cref="DeletionAuditor.SeasonAttemptMaxDuration" /> are
///     measured from it.
/// </param>
/// <param name="Steps">
///     The ordered steps: at most one <see cref="DeletionStepKind.UnmonitorEpisodes" /> step, first, then at least one
///     <see cref="DeletionStepKind.DeleteEpisodeFile" /> step, each for a different file.
/// </param>
public sealed record DeletionPlan(DateTimeOffset RevalidationStartedUtc, IReadOnlyList<DeletionStep> Steps);

/// <summary>
///     The classified result of one sent step. The delegate that sends the step returns it; a delegate that throws
///     instead leaves the step <see cref="DeletionStepState.Unknown" />, because the request may have been applied.
/// </summary>
public sealed record DeletionStepResult
{
    private DeletionStepResult(DeletionStepState state, DeletionFailureCategory? failureCategory)
    {
        State = state;
        FailureCategory = failureCategory;
    }

    public DeletionStepState State { get; }

    public DeletionFailureCategory? FailureCategory { get; }

    public static DeletionStepResult Succeeded { get; } = new(DeletionStepState.Succeeded, null);

    /// <summary>A 404 that a fresh read confirmed: the file was already gone.</summary>
    public static DeletionStepResult AlreadyAbsent { get; } = new(DeletionStepState.AlreadyAbsent, null);

    /// <summary>Sonarr answered with an error, so the request was not applied.</summary>
    public static DeletionStepResult Failed(DeletionFailureCategory failureCategory) =>
        new(DeletionStepState.Failed, failureCategory);

    /// <summary>No readable answer arrived, so the request may or may not have been applied.</summary>
    public static DeletionStepResult Unknown(DeletionFailureCategory failureCategory) =>
        new(DeletionStepState.Unknown, failureCategory);
}

/// <summary>A best-effort, read-only check after the steps.</summary>
/// <param name="RemainingFileCount">How many targeted files Sonarr still reports.</param>
/// <param name="NewFileCount">How many owned files of the season Sonarr reports that were not planned.</param>
public sealed record DeletionPostCheck(int RemainingFileCount, int NewFileCount)
{
    public int RemainingFileCount { get; } = RemainingFileCount >= 0
        ? RemainingFileCount
        : throw new ArgumentOutOfRangeException(nameof(RemainingFileCount));

    public int NewFileCount { get; } = NewFileCount >= 0
        ? NewFileCount
        : throw new ArgumentOutOfRangeException(nameof(NewFileCount));
}

/// <summary>
///     What a multi-step attempt that passed its write-ahead did. Stops after the write-ahead are returned here, not
///     thrown, because a step may already have been sent.
/// </summary>
/// <param name="AuditId">The attempt's audit entry.</param>
/// <param name="Outcome">The outcome by <see cref="DeletionStepOutcomes.Decide" />.</param>
/// <param name="OutcomeRecorded">
///     False when the final audit write failed, so the entry stays Pending and its steps are authoritative.
/// </param>
/// <param name="FailureCategory">The category of the stop, or null when every step ran.</param>
/// <param name="Steps">The steps as this attempt left them.</param>
/// <param name="PostCheck">The post-check, or null when none ran or it failed.</param>
public sealed record DeletionStepsResult(
    Guid AuditId,
    DeletionAuditOutcome Outcome,
    bool OutcomeRecorded,
    DeletionFailureCategory? FailureCategory,
    IReadOnlyList<DeletionAuditStep> Steps,
    DeletionPostCheck? PostCheck
);

/// <summary>The fixed refusal reasons a stop after the write-ahead can record (design 06 section 12.2).</summary>
public static class DeletionStepRefusals
{
    /// <summary>A step recheck found a change; the entry is Refused only while no file DELETE was sent.</summary>
    public const string ChangedDuringAttempt =
        "season-changed-during-attempt: Sonarr, the TV policy, or a TV protection rule changed during the attempt, " +
        "so no file was deleted; confirm again.";

    /// <summary>The duration cap passed; the entry is Refused only while no file DELETE was sent.</summary>
    public const string TimeLimit =
        "season-attempt-time-limit: The attempt ran longer than its time limit before any file was deleted; confirm " +
        "again.";
}

/// <summary>The one statement of a multi-step attempt's outcome rules (design 06 section 12.3).</summary>
public static class DeletionStepOutcomes
{
    /// <summary>
    ///     Decides the outcome from the steps as the attempt left them, the category that stopped it (null when every
    ///     step ran), and the post-check. The first rule that holds wins:
    ///     <list type="number">
    ///         <item>Refused: stopped by a step recheck (<see cref="DeletionFailureCategory.ConditionsChanged" />) or the
    ///         duration cap (<see cref="DeletionFailureCategory.TimeLimitReached" />) with every file step Planned or
    ///         NotAttempted.</item>
    ///         <item>Deleted: any unmonitor step Succeeded, every file step Succeeded or AlreadyAbsent, and a post-check
    ///         that is missing or reports no remaining targeted file.</item>
    ///         <item>Incomplete: any file step Succeeded, Unknown, or left Sent.</item>
    ///         <item>Failed: otherwise.</item>
    ///     </list>
    /// </summary>
    public static DeletionAuditOutcome Decide(
        IReadOnlyList<DeletionAuditStep> steps,
        DeletionFailureCategory? stopCategory,
        DeletionPostCheck? postCheck)
    {
        ArgumentNullException.ThrowIfNull(steps);

        var files = steps
            .Where(step => step.Kind == DeletionStepKind.DeleteEpisodeFile)
            .ToList();

        var monitor = steps.FirstOrDefault(step => step.Kind == DeletionStepKind.UnmonitorEpisodes);

        if (stopCategory is DeletionFailureCategory.ConditionsChanged or DeletionFailureCategory.TimeLimitReached &&
            files.All(step => step.State is DeletionStepState.Planned or DeletionStepState.NotAttempted))
            return DeletionAuditOutcome.Refused;

        if (files.Count > 0 &&
            monitor is null or { State: DeletionStepState.Succeeded } &&
            files.All(step => step.State is DeletionStepState.Succeeded or DeletionStepState.AlreadyAbsent) &&
            postCheck is null or { RemainingFileCount: 0 })
            return DeletionAuditOutcome.Deleted;

        return files.Any(step => step.State is DeletionStepState.Succeeded
                or DeletionStepState.Unknown
                or DeletionStepState.Sent)
            ? DeletionAuditOutcome.Incomplete
            : DeletionAuditOutcome.Failed;
    }
}
