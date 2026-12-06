using Cleanarr.Domain.Television;

namespace Cleanarr.Application.Deletion;

/// <summary>
///     The facts one deletion attempt's audit entry records. The requested target is known up front; execution-time
///     revalidation fills in the title, ranking snapshot, and current policy version as it loads them, so an attempt
///     that stops early is still audited with whatever was known.
/// </summary>
public sealed class DeletionAuditContext
{
    /// <summary>A context for a manual attempt. <see cref="DeletionTrigger.Automated" /> is refused.</summary>
    public DeletionAuditContext(DeletionMediaKind mediaKind, int managerId, DeletionTrigger trigger)
    {
        if (!Enum.IsDefined(trigger))
            throw new ArgumentOutOfRangeException(nameof(trigger), trigger, "Unknown deletion trigger.");

        if (trigger == DeletionTrigger.Automated)
            throw new ArgumentException("Only an automation run can record an automated deletion attempt.",
                nameof(trigger));

        MediaKind = mediaKind;
        ManagerId = managerId;
        Trigger = trigger;
    }

    /// <summary>A context for an automated attempt, pinned to its run and automation policy version.</summary>
    internal DeletionAuditContext(
        DeletionMediaKind mediaKind,
        int managerId,
        Guid automationRunId,
        int automationPolicyVersion)
    {
        if (automationRunId == Guid.Empty)
            throw new ArgumentException("An automation run ID is required.", nameof(automationRunId));

        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(automationPolicyVersion);

        MediaKind = mediaKind;
        ManagerId = managerId;
        Trigger = DeletionTrigger.Automated;
        AutomationRunId = automationRunId;
        AutomationPolicyVersion = automationPolicyVersion;
    }

    public DeletionMediaKind MediaKind { get; }

    /// <summary>The Radarr movie ID or Sonarr series ID the DELETE request targets.</summary>
    public int ManagerId { get; }

    public DeletionTrigger Trigger { get; }

    /// <summary>The automation run that made the attempt; set only for an automated attempt.</summary>
    public Guid? AutomationRunId { get; }

    /// <summary>The automation policy version the run was pinned to; set only for an automated attempt.</summary>
    public int? AutomationPolicyVersion { get; }

    public int? TmdbId { get; init; }

    public int? TvdbId { get; init; }

    public string? Title { get; set; }

    public DeletionAuditRanking? Ranking { get; set; }

    public int? RevalidationPolicyVersion { get; set; }

    /// <summary>
    ///     Whether the policy version revalidation loaded (<see cref="RevalidationPolicyVersion" />) asks for the Seerr
    ///     record to be cleared after a deletion (design 09 section 9.1). Set by revalidation from the same policy object;
    ///     not part of the audit entry.
    /// </summary>
    public bool ClearSeerrRecordAfterDeletion { get; set; }

    /// <summary>
    ///     When the ranking run the target was revalidated against started, as revalidation read it: the input of the
    ///     Seerr clear's cut-off (design 09 section 9.2). Not part of the audit entry.
    /// </summary>
    public DateTimeOffset? RankingStartedUtc { get; set; }

    /// <summary>
    ///     For a series, every series identity revalidation saw, the target under its metadata-resolved identity, so the
    ///     Seerr clear judges TV request conflicts as request protection does. Not part of the audit entry.
    /// </summary>
    public IReadOnlyList<SeriesIdentity>? SeriesCatalog { get; set; }

    /// <summary>The Sonarr season number, for a season attempt.</summary>
    public int? SeasonNumber { get; set; }

    /// <summary>The confirmed monitoring choice, for a season attempt.</summary>
    public DeletionMonitoringChoice? MonitoringChoice { get; set; }

    /// <summary>Sonarr's "unmonitor deleted episodes" setting as revalidation read it, for a season attempt.</summary>
    public bool? SonarrAutoUnmonitor { get; set; }

    /// <summary>Whether Sonarr has a recycle bin as revalidation read it, for a season attempt.</summary>
    public bool? RecycleBinConfigured { get; set; }

    internal DeletionAuditEntry ToEntry(Guid id, DateTimeOffset attemptedUtc, DeletionAuditOutcome outcome) =>
        new()
        {
            Id = id,
            MediaKind = MediaKind,
            ManagerId = ManagerId,
            TmdbId = TmdbId,
            TvdbId = TvdbId,
            Title = Title,
            Trigger = Trigger,
            AttemptedUtc = attemptedUtc,
            Ranking = Ranking,
            RevalidationPolicyVersion = RevalidationPolicyVersion,
            AutomationRunId = AutomationRunId,
            AutomationPolicyVersion = AutomationPolicyVersion,
            Outcome = outcome,
            SeasonNumber = SeasonNumber,
            MonitoringChoice = MonitoringChoice,
            SonarrAutoUnmonitor = SonarrAutoUnmonitor,
            RecycleBinConfigured = RecycleBinConfigured,
        };
}
