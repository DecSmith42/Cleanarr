using Cleanarr.Sonarr;

namespace Cleanarr.Application.Television;

public interface ISonarrSeriesManagementService
{
    /// <summary>
    ///     Deletes a whole Sonarr series and its files. Throws <see cref="DeletionIdentityChangedException" /> when the
    ///     series no longer exists, its stable identity changed, or no stable identity was supplied,
    ///     <see cref="DeletionRefusedException" /> when execution-time revalidation finds it ineligible, protected, or
    ///     unverifiable, and <see cref="DeletionAuditUnavailableException" /> when the attempt cannot be audited before
    ///     the DELETE. Nothing is deleted in any of those cases. Every attempt is recorded through
    ///     <see cref="DeletionAuditor" />. <see cref="DeletionTrigger.Automated" /> throws
    ///     <see cref="ArgumentException" /> before any source call or audit entry.
    ///     <para>
    ///         Pass <c>seerrClearConfirmed</c> only when the confirmation the admin accepted said the item's Seerr record
    ///         will also be cleared (design 09 section 10). Only then may the attempt clear it, and only while the
    ///         policy revalidation loads still asks for it; a policy turned on after the confirmation opened clears
    ///         nothing.
    ///     </para>
    /// </summary>
    Task DeleteSeriesAsync(
        int sonarrId,
        int? tvdbId,
        int? tmdbId,
        DeletionTrigger trigger,
        bool seerrClearConfirmed = false,
        CancellationToken cancellationToken = default);
}

/// <summary>
///     Default <see cref="ISonarrSeriesManagementService" />. Execution-time revalidation is delegated to
///     <see cref="SeriesDeletionRevalidator" />; only the write-ahead audit entry is saved between its last Sonarr
///     read and the DELETE. An automated attempt, and a manual one whose confirmation said so, carries the Seerr clear
///     (design 09 section 9); the auditor runs it only after a recorded deletion, when the policy revalidation loaded
///     asks for it and Seerr is configured.
/// </summary>
public sealed class SonarrSeriesManagementService(
    ISonarrClient client,
    ISonarrInventoryProvider inventory,
    ITvMetadataProvider metadata,
    ITvPolicyStore policies,
    ITvProtectionStore protections,
    ITvRankingStore rankings,
    ISeerrRequestHistoryProvider requests,
    IClock clock,
    DeletionAuditor auditor,
    ISeerrClient seerr
) : ISonarrSeriesManagementService
{
    private readonly ISeriesDeletionRevalidator _revalidator =
        new SeriesDeletionRevalidator(inventory, metadata, policies, protections, rankings, requests, clock);

    public Task DeleteSeriesAsync(
        int sonarrId,
        int? tvdbId,
        int? tmdbId,
        DeletionTrigger trigger,
        bool seerrClearConfirmed = false,
        CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(sonarrId);

        var audit = new DeletionAuditContext(DeletionMediaKind.Series, sonarrId, trigger)
        {
            TvdbId = tvdbId,
            TmdbId = tmdbId,
        };

        return auditor.ExecuteAsync(audit,
            () => _revalidator.RevalidateAsync(sonarrId, tvdbId, tmdbId, audit, cancellationToken),
            () => client.DeleteSeriesAsync(sonarrId, cancellationToken),
            seerrClearConfirmed
                ? SeerrClearFollowUp.For(seerr)
                : null,
            cancellationToken);
    }

    /// <summary>
    ///     The automated entry point (design 08 PR 4). Only the automation runner can call it, because only it can create
    ///     a lease. It runs the same revalidator as <see cref="DeleteSeriesAsync" />, with the lease in the gate slot,
    ///     and sends the DELETE with no cancellation token. It returns what the auditor did rather than throwing.
    /// </summary>
    internal Task<AutomatedAttemptResult> DeleteSeriesAutomatedAsync(
        int sonarrId,
        int? tvdbId,
        int? tmdbId,
        AutomationRunLease lease)
    {
        ArgumentNullException.ThrowIfNull(lease);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(sonarrId);

        var audit = new DeletionAuditContext(DeletionMediaKind.Series, sonarrId, lease.RunId, lease.AutomationPolicyVersion)
        {
            TvdbId = tvdbId,
            TmdbId = tmdbId,
        };

        return auditor.ExecuteAutomatedAsync(audit,
            lease,
            token => _revalidator.RevalidateAsync(sonarrId, tvdbId, tmdbId, audit, token),
            () => client.DeleteSeriesAsync(sonarrId, CancellationToken.None),
            SeerrClearFollowUp.For(seerr));
    }
}
