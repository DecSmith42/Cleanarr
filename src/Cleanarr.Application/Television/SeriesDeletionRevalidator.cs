using Cleanarr.Domain.Television;
using Cleanarr.Sonarr;

namespace Cleanarr.Application.Television;

/// <summary>Execution-time revalidation of one whole-series Sonarr deletion.</summary>
internal interface ISeriesDeletionRevalidator
{
    /// <summary>Completes only when the series may still be deleted, recording what it learns in the audit.</summary>
    Task RevalidateAsync(
        int sonarrId,
        int? tvdbId,
        int? tmdbId,
        DeletionAuditContext audit,
        CancellationToken cancellationToken);
}

/// <summary>
///     Default <see cref="ISeriesDeletionRevalidator" />. It rebuilds the series input from the current Sonarr series,
///     episodes, and files plus TMDb TV metadata, and evaluates it with the ranking run's <see cref="SeriesEvaluator" />
///     against the current TV policy and active TV protection rules. Episode watch activity comes from the latest
///     completed TV ranking: its watch findings are carried forward, and missing or stale watch data refuses deletion.
///     Ambiguity is checked against the identifiers Sonarr reports for the rest of the catalog. While the TV policy
///     protects recently requested series, Seerr request history for the request window is read live and correlated
///     against the current catalog, never carried forward from the snapshot. Current Sonarr state is read last to keep
///     the gap before the DELETE short.
/// </summary>
internal sealed class SeriesDeletionRevalidator(
    ISonarrInventoryProvider inventory,
    ITvMetadataProvider metadata,
    ITvPolicyStore policies,
    ITvProtectionStore protections,
    ITvRankingStore rankings,
    ISeerrRequestHistoryProvider requests,
    IClock clock
) : ISeriesDeletionRevalidator
{
    /// <summary>Completes only when the series may still be deleted, recording what it learns in the audit.</summary>
    public async Task RevalidateAsync(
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

        var requestRead = await TryGetRequestHistoryAsync(policy, cancellationToken)
            .ConfigureAwait(false);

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
                requestRead,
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
        RequestRead? requestRead,
        CancellationToken cancellationToken)
    {
        if (ranked is null)
            return
            [
                "ranking-missing: The series is not part of the latest completed TV ranking; run TV ranking again " +
                "before deleting it.",
            ];

        var now = clock.UtcNow;

        // Revalidation never reads the storage location: deletion does not depend on volume allocation.
        var (input, _) = await inventory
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

        if (requestRead is not null)
            input = WithRequests(input, catalog, requestRead);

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

    /// <summary>
    ///     Reads Seerr request history for the request window, live, only while the TV policy protects recently
    ///     requested series. Null means the rule is off. A failed read, Seerr unconfigured included, is a read with no
    ///     history, so the series' requests are unavailable and the evaluator refuses. Only the caller's cancellation
    ///     propagates.
    /// </summary>
    private async Task<RequestRead?> TryGetRequestHistoryAsync(SeriesPolicy policy, CancellationToken cancellationToken)
    {
        if (!policy.ProtectRecentlyRequestedSeries)
            return null;

        var now = clock.UtcNow;
        var since = now - policy.RecentlyRequestedGracePeriod;

        try
        {
            var history = await requests
                .GetHistoryAsync(since, cancellationToken)
                .ConfigureAwait(false);

            return new(history, since, now);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            return new(null, since, now);
        }
    }

    /// <summary>
    ///     Correlates the windowed history against the current Sonarr catalog, with the target series under its
    ///     metadata-resolved identity. The window start is the fetch's <c>since</c>, which ranking also uses as the start
    ///     of its conflict and unverifiable checks, so the two judge those on the same requests. The snapshot's
    ///     <c>requests-*</c> findings are never carried forward; this recomputes them.
    /// </summary>
    private static SeriesScoringInput WithRequests(
        SeriesScoringInput input,
        IReadOnlyList<SonarrSeries> catalog,
        RequestRead requestRead)
    {
        if (requestRead.History is not { } history)
            return input with
            {
                Requests = null,
            };

        var identities = catalog
            .Select(other => other.Id == input.Identity.SonarrId
                ? input.Identity
                : new SeriesIdentity(other.Id, other.TvdbId, other.TmdbId, other.ImdbId))
            .ToArray();

        var match = MediaRequestIndex
            .Build(history, RequestCountingOptions.Default, requestRead.WindowStartUtc, requestRead.AsOfUtc)
            .ForSeries(input.Identity, identities);

        return input with
        {
            Requests = match.Summary,
            RequestIdentityConflict = match.Conflict,
        };
    }

    private static DeletionIdentityChangedException IdentityChanged() =>
        new("The Sonarr series identity changed; refresh ranking before deleting.");

    /// <summary>One live request read: the history, or null when the read failed, and the instants it used.</summary>
    private sealed record RequestRead(SeerrRequestHistory? History, DateTimeOffset WindowStartUtc, DateTimeOffset AsOfUtc);
}
