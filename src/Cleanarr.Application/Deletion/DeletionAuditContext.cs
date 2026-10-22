namespace Cleanarr.Application.Deletion;

/// <summary>
///     The facts one deletion attempt's audit entry records. The requested target is known up front; execution-time
///     revalidation fills in the title, ranking snapshot, and current policy version as it loads them, so an attempt
///     that stops early is still audited with whatever was known.
/// </summary>
public sealed class DeletionAuditContext(DeletionMediaKind mediaKind, int managerId, DeletionTrigger trigger)
{
    public DeletionMediaKind MediaKind { get; } = mediaKind;

    /// <summary>The Radarr movie ID or Sonarr series ID the DELETE request targets.</summary>
    public int ManagerId { get; } = managerId;

    public DeletionTrigger Trigger { get; } = trigger;

    public int? TmdbId { get; init; }

    public int? TvdbId { get; init; }

    public string? Title { get; set; }

    public DeletionAuditRanking? Ranking { get; set; }

    public int? RevalidationPolicyVersion { get; set; }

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
            Outcome = outcome,
        };
}
