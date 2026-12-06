namespace Cleanarr.Application.Radarr;

/// <summary>Revalidates and executes explicit Radarr movie-management requests.</summary>
public interface IRadarrMovieManagementService
{
    /// <summary>
    ///     Deletes a Radarr movie record and its files. Throws <see cref="DeletionIdentityChangedException" /> when
    ///     the record no longer exists or now belongs to another movie, <see cref="DeletionRefusedException" /> when
    ///     execution-time revalidation finds the movie ineligible, protected, or unverifiable, and
    ///     <see cref="DeletionAuditUnavailableException" /> when the attempt cannot be audited before the DELETE.
    ///     Nothing is deleted in any of those cases. Every attempt is recorded through <see cref="DeletionAuditor" />.
    ///     <see cref="DeletionTrigger.Automated" /> throws <see cref="ArgumentException" /> before any source call or
    ///     audit entry.
    ///     <para>
    ///         Pass <c>seerrClearConfirmed</c> only when the confirmation the admin accepted said the item's Seerr record
    ///         will also be cleared (design 09 section 10). Only then may the attempt clear it, and only while the
    ///         policy revalidation loads still asks for it; a policy turned on after the confirmation opened clears
    ///         nothing.
    ///     </para>
    /// </summary>
    Task DeleteMovieAsync(
        int radarrId,
        int tmdbId,
        DeletionTrigger trigger,
        bool seerrClearConfirmed = false,
        CancellationToken cancellationToken = default);
}

/// <summary>
///     Default <see cref="IRadarrMovieManagementService" />. Execution-time revalidation is delegated to
///     <see cref="MovieDeletionRevalidator" />; only the write-ahead audit entry is saved between its last Radarr read
///     and the DELETE. An automated attempt, and a manual one whose confirmation said so, carries the Seerr clear
///     (design 09 section 9); the auditor runs it only after a recorded deletion, when the policy revalidation loaded
///     asks for it and Seerr is configured.
/// </summary>
public sealed class RadarrMovieManagementService(
    IRadarrClient client,
    IRankingSnapshotStore snapshotStore,
    IScoringPolicyStore policyStore,
    IProtectionRuleStore protectionRuleStore,
    IRadarrImportListProvider importLists,
    ITmdbMovieMetadataProvider metadataProvider,
    IEligibilityEvaluator eligibilityEvaluator,
    IMovieProtectionEvaluator protectionEvaluator,
    ISeerrRequestHistoryProvider requests,
    IClock clock,
    DeletionAuditor auditor,
    ISeerrClient seerr
) : IRadarrMovieManagementService
{
    private readonly IMovieDeletionRevalidator _revalidator = new MovieDeletionRevalidator(client,
        snapshotStore,
        policyStore,
        protectionRuleStore,
        importLists,
        metadataProvider,
        eligibilityEvaluator,
        protectionEvaluator,
        requests,
        clock);

    public Task DeleteMovieAsync(
        int radarrId,
        int tmdbId,
        DeletionTrigger trigger,
        bool seerrClearConfirmed = false,
        CancellationToken cancellationToken = default)
    {
        if (radarrId <= 0)
            throw new ArgumentOutOfRangeException(nameof(radarrId), radarrId, "Radarr movie ID must be positive.");

        if (tmdbId <= 0)
            throw new ArgumentOutOfRangeException(nameof(tmdbId), tmdbId, "TMDb movie ID must be positive.");

        var audit = new DeletionAuditContext(DeletionMediaKind.Movie, radarrId, trigger)
        {
            TmdbId = tmdbId,
        };

        return auditor.ExecuteAsync(audit,
            () => _revalidator.RevalidateAsync(radarrId, tmdbId, audit, cancellationToken),
            () => client.DeleteMovieAsync(radarrId, cancellationToken),
            seerrClearConfirmed
                ? SeerrClearFollowUp.For(seerr)
                : null,
            cancellationToken);
    }

    /// <summary>
    ///     The automated entry point (design 08 PR 4). Only the automation runner can call it, because only it can create
    ///     a lease. It runs the same revalidator as <see cref="DeleteMovieAsync" />, with the lease in the gate slot, and
    ///     sends the DELETE with no cancellation token. It returns what the auditor did rather than throwing.
    /// </summary>
    internal Task<AutomatedAttemptResult> DeleteMovieAutomatedAsync(int radarrId, int tmdbId, AutomationRunLease lease)
    {
        ArgumentNullException.ThrowIfNull(lease);

        if (radarrId <= 0)
            throw new ArgumentOutOfRangeException(nameof(radarrId), radarrId, "Radarr movie ID must be positive.");

        if (tmdbId <= 0)
            throw new ArgumentOutOfRangeException(nameof(tmdbId), tmdbId, "TMDb movie ID must be positive.");

        var audit = new DeletionAuditContext(DeletionMediaKind.Movie, radarrId, lease.RunId, lease.AutomationPolicyVersion)
        {
            TmdbId = tmdbId,
        };

        return auditor.ExecuteAutomatedAsync(audit,
            lease,
            token => _revalidator.RevalidateAsync(radarrId, tmdbId, audit, token),
            () => client.DeleteMovieAsync(radarrId, CancellationToken.None),
            SeerrClearFollowUp.For(seerr));
    }
}
