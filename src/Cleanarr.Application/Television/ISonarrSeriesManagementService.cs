using Cleanarr.Domain.Television;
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
    ///     <see cref="DeletionAuditor" />.
    /// </summary>
    Task DeleteSeriesAsync(
        int sonarrId,
        int? tvdbId,
        int? tmdbId,
        DeletionTrigger trigger,
        CancellationToken cancellationToken = default);
}

/// <summary>
///     Default <see cref="ISonarrSeriesManagementService" />. Execution-time revalidation rebuilds the series input
///     from the current Sonarr series, episodes, and files plus TMDb TV metadata, and evaluates it with the ranking
///     run's <see cref="SeriesEvaluator" /> against the current TV policy and active TV protection rules. Episode watch
///     activity comes from the latest completed TV ranking: its watch findings are carried forward, and missing or
///     stale watch data refuses deletion. Ambiguity is checked against the identifiers Sonarr reports for the rest of
///     the catalog. Current Sonarr state is read last to keep the gap before the DELETE short; only the write-ahead
///     audit entry is saved in between.
/// </summary>
public sealed class SonarrSeriesManagementService(
    ISonarrClient client,
    ISonarrInventoryProvider inventory,
    ITvMetadataProvider metadata,
    ITvPolicyStore policies,
    ITvProtectionStore protections,
    ITvRankingStore rankings,
    IClock clock,
    DeletionAuditor auditor
) : ISonarrSeriesManagementService
{
    public Task DeleteSeriesAsync(
        int sonarrId,
        int? tvdbId,
        int? tmdbId,
        DeletionTrigger trigger,
        CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(sonarrId);

        var audit = new DeletionAuditContext(DeletionMediaKind.Series, sonarrId, trigger)
        {
            TvdbId = tvdbId,
            TmdbId = tmdbId,
        };

        return auditor.ExecuteAsync(audit,
            () => RevalidateAsync(sonarrId, tvdbId, tmdbId, audit, cancellationToken),
            () => client.DeleteSeriesAsync(sonarrId, cancellationToken),
            cancellationToken);
    }

    /// <summary>Completes only when the series may still be deleted, recording what it learns in the audit.</summary>
    private async Task RevalidateAsync(
        int sonarrId,
        int? tvdbId,
        int? tmdbId,
        DeletionAuditContext audit,
        CancellationToken cancellationToken)
    {
        if (tvdbId is not > 0 && tmdbId is not > 0)
            throw new DeletionIdentityChangedException(
                "A stable TVDb or TMDb identity is required; refresh ranking before deleting.");

        var settings = await policies
            .GetCurrentAsync(cancellationToken)
            .ConfigureAwait(false);

        audit.RevalidationPolicyVersion = settings.PolicyVersion;
        var policy = TvMapping.ToDomain(settings);

        var rules = (await protections
                .GetActiveAsync(cancellationToken)
                .ConfigureAwait(false))
            .Select(TvMapping.ToDomain)
            .ToArray();

        var ranked = await GetLatestRankedItemAsync(sonarrId, cancellationToken)
            .ConfigureAwait(false);

        if (ranked is { } snapshot)
        {
            audit.Title = snapshot.Item.Title;
            audit.Ranking = ToAuditRanking(snapshot.RunId, snapshot.Item);
        }

        var catalog = await inventory
            .GetSeriesAsync(cancellationToken)
            .ConfigureAwait(false);

        var series = catalog.SingleOrDefault(item => item.Id == sonarrId) ??
                     throw new DeletionIdentityChangedException("The series no longer exists in Sonarr.");

        if ((tvdbId is > 0 && series.TvdbId is > 0 && series.TvdbId != tvdbId) ||
            (tmdbId is > 0 && series.TmdbId is > 0 && series.TmdbId != tmdbId))
            throw IdentityChanged();

        audit.Title ??= series.Title;

        var vetoes = await GetCurrentVetoesAsync(series,
                catalog,
                tvdbId,
                tmdbId,
                ranked?.Item,
                policy,
                rules,
                cancellationToken)
            .ConfigureAwait(false);

        if (vetoes.Count > 0)
            throw new DeletionRefusedException(vetoes);
    }

    private async Task<(Guid RunId, TvRankingItem Item)?> GetLatestRankedItemAsync(
        int sonarrId,
        CancellationToken cancellationToken)
    {
        var run = await rankings
            .GetLatestCompletedRunAsync(cancellationToken)
            .ConfigureAwait(false);

        if (run is null)
            return null;

        var item = await rankings
            .GetSnapshotAsync(run.RunId, sonarrId, cancellationToken)
            .ConfigureAwait(false);

        return item is null
            ? null
            : (run.RunId, item);
    }

    private static DeletionAuditRanking ToAuditRanking(Guid runId, TvRankingItem item) =>
        new()
        {
            RunId = runId,
            PolicyVersion = item.PolicyVersion,
            TotalScore = item.TotalScore,
            Contributions = item
                .Contributions
                .Select(contribution => new DeletionAuditScoreContribution(contribution.RuleId,
                    contribution.DisplayName,
                    contribution.NormalizedValue,
                    contribution.Weight,
                    contribution.WeightedValue))
                .ToList(),
        };

    private async Task<IReadOnlyList<string>> GetCurrentVetoesAsync(
        SonarrSeries series,
        IReadOnlyList<SonarrSeries> catalog,
        int? tvdbId,
        int? tmdbId,
        TvRankingItem? ranked,
        SeriesPolicy policy,
        IReadOnlyList<SeriesProtectionRule> rules,
        CancellationToken cancellationToken)
    {
        if (ranked is null)
            return
            [
                "ranking-missing: The series is not part of the latest completed TV ranking; run TV ranking again " +
                "before deleting it.",
            ];

        var now = clock.UtcNow;

        var input = await inventory
            .GetInputAsync(series, now, cancellationToken)
            .ConfigureAwait(false);

        try
        {
            var data = await metadata
                .GetAsync(input.Identity, policy.DataFreshnessThreshold, now, cancellationToken)
                .ConfigureAwait(false);

            input = TvInputEnrichment.WithMetadata(input, data);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (TvSourceFailure.IsExpected(ex))
        {
            input = TvInputEnrichment.WithMetadataUnavailable(input);
        }

        // Sonarr may not report a TVDb or TMDb ID itself; the ranked ID is then the metadata-resolved one.
        if (input.IdentityResolved &&
            ((tvdbId is > 0 && input.Identity.TvdbId != tvdbId) || (tmdbId is > 0 && input.Identity.TmdbId != tmdbId)))
            throw IdentityChanged();

        var identity = input.Identity;

        if (catalog.Any(other => other.Id != series.Id &&
                                 ((identity.TvdbId is > 0 && other.TvdbId == identity.TvdbId) ||
                                  (identity.TmdbId is > 0 && other.TmdbId == identity.TmdbId))))
            input = TvInputEnrichment.AsAmbiguous(input);

        input = TvInputEnrichment.WithRankedWatch(input, ranked);

        var evaluation = new SeriesEvaluator().Evaluate(input, policy, rules, now);

        var vetoes = evaluation
            .EligibilityFindings
            .Concat(evaluation.ProtectionFindings)
            .Select(finding => $"{finding.Code}: {finding.Message}")
            .ToList();

        if (input.Watch is not { } watch || watch.AsOfUtc > now || now - watch.AsOfUtc > policy.DataFreshnessThreshold)
            vetoes.Add("watch-stale: Episode watch activity from the latest TV ranking is unavailable or older than " +
                       $"the {policy.DataFreshnessThreshold.TotalDays:0}-day freshness threshold; run TV ranking again " +
                       "before deleting.");

        return vetoes;
    }

    private static DeletionIdentityChangedException IdentityChanged() =>
        new("The Sonarr series identity changed; refresh ranking before deleting.");
}
