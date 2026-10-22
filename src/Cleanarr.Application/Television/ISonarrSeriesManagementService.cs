using Cleanarr.Domain.Television;
using Cleanarr.Sonarr;

namespace Cleanarr.Application.Television;

public interface ISonarrSeriesManagementService
{
    /// <summary>
    ///     Deletes a whole Sonarr series and its files. Throws <see cref="InvalidOperationException" /> when the series
    ///     no longer exists or its stable identity changed, and <see cref="DeletionRefusedException" /> when
    ///     execution-time revalidation finds it ineligible, protected, or unverifiable. Nothing is deleted in either case.
    /// </summary>
    Task DeleteSeriesAsync(int sonarrId, int? tvdbId, int? tmdbId, CancellationToken cancellationToken = default);
}

/// <summary>
///     Default <see cref="ISonarrSeriesManagementService" />. Execution-time revalidation rebuilds the series input
///     from the current Sonarr series, episodes, and files plus TMDb TV metadata, and evaluates it with the ranking
///     run's <see cref="SeriesEvaluator" /> against the current TV policy and active TV protection rules. Episode watch
///     activity comes from the latest completed TV ranking: its watch findings are carried forward, and missing or
///     stale watch data refuses deletion. Ambiguity is checked against the identifiers Sonarr reports for the rest of
///     the catalog. Current Sonarr state is read last to keep the gap before the DELETE short.
/// </summary>
public sealed class SonarrSeriesManagementService(
    ISonarrClient client,
    ISonarrInventoryProvider inventory,
    ITvMetadataProvider metadata,
    ITvPolicyStore policies,
    ITvProtectionStore protections,
    ITvRankingStore rankings,
    IClock clock
) : ISonarrSeriesManagementService
{
    public async Task DeleteSeriesAsync(
        int sonarrId,
        int? tvdbId,
        int? tmdbId,
        CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(sonarrId);

        if (tvdbId is not > 0 && tmdbId is not > 0)
            throw new InvalidOperationException(
                "A stable TVDb or TMDb identity is required; refresh ranking before deleting.");

        var policy = TvMapping.ToDomain(await policies
            .GetCurrentAsync(cancellationToken)
            .ConfigureAwait(false));

        var rules = (await protections
                .GetActiveAsync(cancellationToken)
                .ConfigureAwait(false))
            .Select(TvMapping.ToDomain)
            .ToArray();

        var ranked = await GetLatestRankedItemAsync(sonarrId, cancellationToken)
            .ConfigureAwait(false);

        var catalog = await inventory
            .GetSeriesAsync(cancellationToken)
            .ConfigureAwait(false);

        var series = catalog.SingleOrDefault(item => item.Id == sonarrId) ??
                     throw new InvalidOperationException("The series no longer exists in Sonarr.");

        if ((tvdbId is > 0 && series.TvdbId is > 0 && series.TvdbId != tvdbId) ||
            (tmdbId is > 0 && series.TmdbId is > 0 && series.TmdbId != tmdbId))
            throw IdentityChanged();

        var vetoes = await GetCurrentVetoesAsync(series,
                catalog,
                tvdbId,
                tmdbId,
                ranked,
                policy,
                rules,
                cancellationToken)
            .ConfigureAwait(false);

        if (vetoes.Count > 0)
            throw new DeletionRefusedException(vetoes);

        await client
            .DeleteSeriesAsync(sonarrId, cancellationToken)
            .ConfigureAwait(false);
    }

    private async Task<TvRankingItem?> GetLatestRankedItemAsync(int sonarrId, CancellationToken cancellationToken)
    {
        var run = await rankings
            .GetLatestCompletedRunAsync(cancellationToken)
            .ConfigureAwait(false);

        return run is null
            ? null
            : await rankings
                .GetSnapshotAsync(run.RunId, sonarrId, cancellationToken)
                .ConfigureAwait(false);
    }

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

    private static InvalidOperationException IdentityChanged() =>
        new("The Sonarr series identity changed; refresh ranking before deleting.");
}
