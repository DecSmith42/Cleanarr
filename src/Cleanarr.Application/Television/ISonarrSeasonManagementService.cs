namespace Cleanarr.Application.Television;

/// <summary>
///     Explicitly confirmed deletion of one season's files through Sonarr (design 06 section 11). Every attempt runs
///     through <see cref="DeletionAuditor.ExecuteStepsAsync" />, so it is revalidated, audited step by step, and
///     serialized with every other attempt on the same series.
/// </summary>
public interface ISonarrSeasonManagementService
{
    /// <summary>
    ///     Reads what the delete dialog shows, sending nothing: the season's owned files and bytes as Sonarr reports
    ///     them now and as the latest completed TV ranking saw them, the two Sonarr media-management settings, and the
    ///     latest audit entry for the season. Throws <see cref="SeasonDeletionPreflightException" /> with a fixed reason
    ///     when any of it cannot be read.
    /// </summary>
    Task<SeasonDeletionPreflight> GetDeletionPreflightAsync(
        int sonarrId,
        int seasonNumber,
        CancellationToken cancellationToken = default);

    /// <summary>
    ///     Deletes the season's owned files, after unmonitoring its episodes when the request asks for it. The cases that
    ///     stop before anything is written to the audit as Pending throw, so nothing was sent:
    ///     <see cref="DeletionIdentityChangedException" />, <see cref="DeletionRefusedException" /> (its
    ///     <see cref="DeletionTargetBusyException" /> subtype is not a veto), a source failure during revalidation (its
    ///     original exception), and <see cref="DeletionAuditUnavailableException" />. Once the Pending entry is saved,
    ///     the result is returned, never thrown, because a step may already have been sent.
    ///     <see cref="DeletionTrigger.Automated" /> throws <see cref="ArgumentException" /> before any source call.
    /// </summary>
    Task<SeasonDeletionResult> DeleteSeasonAsync(
        SeasonDeletionRequest request,
        CancellationToken cancellationToken = default);

    /// <summary>
    ///     The latest audit entry of every season that has one, keyed by Sonarr series ID and season number. Reads only
    ///     the audit trail.
    /// </summary>
    Task<IReadOnlyDictionary<SeasonAttemptKey, SeasonDeletionAttemptSummary>> GetLatestAttemptsAsync(
        CancellationToken cancellationToken = default);
}

/// <summary>A season's place in the audit trail: the Sonarr series ID and Sonarr's season number.</summary>
public readonly record struct SeasonAttemptKey(int SonarrId, int SeasonNumber);

/// <summary>
///     What the admin confirmed in the season delete dialog (design 06 section 10.2). The expected settings are the
///     values the dialog showed; revalidation refuses when Sonarr reports anything else. <see cref="ConfirmedFileIds" />
///     are the owned files the dialog counted; revalidation refuses when the season owns any other file, and allows a
///     subset (a retry, or files removed since).
/// </summary>
public sealed record SeasonDeletionRequest(
    int SonarrId,
    int SeriesTvdbId,
    int? SeriesTmdbId,
    int SeasonNumber,
    DeletionTrigger Trigger,
    DeletionMonitoringChoice Monitoring,
    bool ExpectedRecycleBinConfigured,
    bool ExpectedSonarrAutoUnmonitor,
    IReadOnlyList<int> ConfirmedFileIds
);

/// <summary>What the season delete dialog shows. No path or title of a file is ever held.</summary>
public sealed record SeasonDeletionPreflight
{
    public required int SonarrId { get; init; }

    public required int SeriesTvdbId { get; init; }

    public int? SeriesTmdbId { get; init; }

    public required int SeasonNumber { get; init; }

    /// <summary>The series title as Sonarr reports it.</summary>
    public required string SeriesTitle { get; init; }

    /// <summary>The files the season owns now, as Sonarr reports them.</summary>
    public required int CurrentFileCount { get; init; }

    /// <summary>The IDs of the files the season owns now; the request carries them as what was confirmed.</summary>
    public required IReadOnlyList<int> CurrentFileIds { get; init; }

    public required long CurrentBytes { get; init; }

    /// <summary>The files the latest completed TV ranking saw for this season.</summary>
    public required int RankedFileCount { get; init; }

    public required long RankedBytes { get; init; }

    /// <summary>Whether Sonarr has a recycle bin, so deleted files are moved there rather than deleted permanently.</summary>
    public required bool RecycleBinConfigured { get; init; }

    /// <summary>Whether Sonarr unmonitors an episode when its file is deleted.</summary>
    public required bool SonarrAutoUnmonitor { get; init; }

    /// <summary>The latest audit entry for this season, or null when it has none.</summary>
    public SeasonDeletionAttemptSummary? LatestAttempt { get; init; }

    /// <summary>Whether the current files differ from what the ranking saw.</summary>
    public bool DiffersFromRanking => CurrentFileCount != RankedFileCount || CurrentBytes != RankedBytes;
}

/// <summary>Counts of a season attempt's file steps by state. Counts only.</summary>
/// <param name="Planned">The file steps the attempt planned.</param>
/// <param name="Deleted">Files Sonarr deleted, or confirmed were already gone.</param>
/// <param name="Unknown">Files whose request was sent with no recorded answer: Unknown, or left Sent.</param>
/// <param name="Failed">Files Sonarr refused with an error.</param>
/// <param name="NotAttempted">Files never sent: NotAttempted, or still Planned.</param>
public sealed record SeasonFileStepCounts(int Planned, int Deleted, int Unknown, int Failed, int NotAttempted)
{
    /// <summary>Counts the file steps in <paramref name="steps" />; an unmonitor step is not counted.</summary>
    public static SeasonFileStepCounts From(IEnumerable<DeletionAuditStep> steps)
    {
        ArgumentNullException.ThrowIfNull(steps);

        var files = steps
            .Where(step => step.Kind == DeletionStepKind.DeleteEpisodeFile)
            .ToList();

        return new(files.Count,
            files.Count(step => step.State is DeletionStepState.Succeeded or DeletionStepState.AlreadyAbsent),
            files.Count(step => step.State is DeletionStepState.Unknown or DeletionStepState.Sent),
            files.Count(step => step.State == DeletionStepState.Failed),
            files.Count(step => step.State is DeletionStepState.NotAttempted or DeletionStepState.Planned));
    }
}

/// <summary>A count-only summary of one season attempt's audit entry.</summary>
public sealed record SeasonDeletionAttemptSummary
{
    public required Guid AuditId { get; init; }

    public required DeletionAuditOutcome Outcome { get; init; }

    public required DateTimeOffset AttemptedUtc { get; init; }

    public required SeasonFileStepCounts Files { get; init; }

    /// <summary>
    ///     Whether the next attempt is a "Delete remaining files" retry: the entry is Incomplete, or Pending (its outcome
    ///     was never recorded). A retry is a new, fully revalidated attempt and never resolves this entry.
    /// </summary>
    public bool OffersRetry => Outcome is DeletionAuditOutcome.Incomplete or DeletionAuditOutcome.Pending;

    /// <summary>Summarizes an audit entry by its file steps.</summary>
    public static SeasonDeletionAttemptSummary From(DeletionAuditEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);

        return new()
        {
            AuditId = entry.Id,
            Outcome = entry.Outcome,
            AttemptedUtc = entry.AttemptedUtc,
            Files = SeasonFileStepCounts.From(entry.Steps),
        };
    }
}

/// <summary>
///     What a season attempt that passed its write-ahead did (design 06 section 11.3 step 16). Counts only.
/// </summary>
public sealed record SeasonDeletionResult
{
    public required Guid AuditId { get; init; }

    public required DeletionAuditOutcome Outcome { get; init; }

    /// <summary>False when the final audit write failed: the entry stays Pending and its steps are authoritative.</summary>
    public required bool OutcomeRecorded { get; init; }

    /// <summary>The category of the stop, or null when every step ran.</summary>
    public DeletionFailureCategory? FailureCategory { get; init; }

    /// <summary>The unmonitor step's state, or null when monitoring was left unchanged.</summary>
    public DeletionStepState? UnmonitorState { get; init; }

    public required SeasonFileStepCounts Files { get; init; }

    /// <summary>Targeted files Sonarr still reported afterwards; null when no post-check ran or it failed.</summary>
    public int? PostCheckRemainingFileCount { get; init; }

    /// <summary>Files imported into the season during the attempt, which it never touched; null as above.</summary>
    public int? PostCheckNewFileCount { get; init; }
}

/// <summary>The season delete dialog cannot be prepared. The message is fixed text: never a path, URI or key.</summary>
public sealed class SeasonDeletionPreflightException(string message) : Exception(message);
