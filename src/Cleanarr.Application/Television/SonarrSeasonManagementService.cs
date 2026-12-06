using Cleanarr.Domain.Television;
using Cleanarr.Sonarr;

namespace Cleanarr.Application.Television;

/// <summary>
///     Default <see cref="ISonarrSeasonManagementService" /> (design 06 sections 11.1 to 11.10). Every series-level check
///     comes from the shared <see cref="SeriesDeletionRevalidator" /> (README X1), through
///     <see cref="ISeriesDeletionRevalidator.RevalidateForSeasonAsync" />; this service adds only the season checks on top:
///     the season policy switch, the season ranking row, the season-only findings, the races with Sonarr, the two
///     media-management settings, and a live Tautulli recheck for plays of the season since the ranking
///     (<see cref="SeasonWatchRecheck" />). The attempt then runs in steps through
///     <see cref="DeletionAuditor.ExecuteStepsAsync" />: an optional unmonitor step, then one file DELETE per owned file,
///     each preceded by a cheap recheck.
/// </summary>
public sealed class SonarrSeasonManagementService(
    ISonarrClient client,
    ISonarrInventoryProvider inventory,
    ITvMetadataProvider metadata,
    ITvPolicyStore policies,
    ITvProtectionStore protections,
    ITvRankingStore rankings,
    ISeerrRequestHistoryProvider requests,
    IDeletionAuditHistory history,
    IClock clock,
    DeletionAuditor auditor,
    ITautulliClient tautulli
) : ISonarrSeasonManagementService
{
    private const string WatchFindingPrefix = "watch-";

    /// <summary>The scoring findings of the season rules that read watch activity.</summary>
    private static readonly string[] WatchRuleScoringCodes =
    [
        $"scoring-{SeasonRuleIds.EpisodePlays}",
        $"scoring-{SeasonRuleIds.DistinctViewers}",
        $"scoring-{SeasonRuleIds.WatchRecency}",
    ];

    private readonly ISeriesDeletionRevalidator _revalidator =
        new SeriesDeletionRevalidator(inventory, metadata, policies, protections, rankings, requests, clock);

    private readonly SeasonWatchRecheck _watchRecheck = new(tautulli);

    public async Task<SeasonDeletionPreflight> GetDeletionPreflightAsync(
        int sonarrId,
        int seasonNumber,
        CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(sonarrId);
        ArgumentOutOfRangeException.ThrowIfNegative(seasonNumber);

        try
        {
            return await ReadPreflightAsync(sonarrId, seasonNumber, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (SeasonDeletionPreflightException)
        {
            throw;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            // Fixed text: an exception message can carry a URI.
            throw new SeasonDeletionPreflightException("Sonarr, the ranking, or the deletion audit could not be read.");
        }
    }

    public async Task<SeasonDeletionResult> DeleteSeasonAsync(
        SeasonDeletionRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(request.SonarrId);
        ArgumentNullException.ThrowIfNull(request.ConfirmedFileIds);

        if (!Enum.IsDefined(request.Monitoring))
            throw new ArgumentOutOfRangeException(nameof(request), request.Monitoring, "Unknown monitoring choice.");

        // The public context refuses an automated trigger before any source call or audit write.
        var audit = new DeletionAuditContext(DeletionMediaKind.Season, request.SonarrId, request.Trigger)
        {
            TvdbId = request.SeriesTvdbId,
            TmdbId = request.SeriesTmdbId,
            SeasonNumber = request.SeasonNumber,
            MonitoringChoice = request.Monitoring,
        };

        var attempt = new Attempt(request);

        var result = await auditor
            .ExecuteStepsAsync(audit,
                () => RevalidateAsync(attempt, audit, cancellationToken),
                step => RecheckStepAsync(attempt, step, cancellationToken),
                step => ExecuteStepAsync(attempt, step),
                () => PostCheckAsync(attempt),
                cancellationToken)
            .ConfigureAwait(false);

        return new()
        {
            AuditId = result.AuditId,
            Outcome = result.Outcome,
            OutcomeRecorded = result.OutcomeRecorded,
            FailureCategory = result.FailureCategory,
            UnmonitorState = result
                .Steps
                .FirstOrDefault(step => step.Kind == DeletionStepKind.UnmonitorEpisodes)
                ?.State,
            Files = SeasonFileStepCounts.From(result.Steps),
            PostCheckRemainingFileCount = result.PostCheck?.RemainingFileCount,
            PostCheckNewFileCount = result.PostCheck?.NewFileCount,
        };
    }

    public async Task<IReadOnlyDictionary<SeasonAttemptKey, SeasonDeletionAttemptSummary>> GetLatestAttemptsAsync(
        CancellationToken cancellationToken = default)
    {
        var entries = await history
            .GetLatestSeasonAttemptsAsync(cancellationToken)
            .ConfigureAwait(false);

        return entries
            .Where(entry => entry is { MediaKind: DeletionMediaKind.Season, SeasonNumber: >= 0 })
            .GroupBy(entry => new SeasonAttemptKey(entry.ManagerId, entry.SeasonNumber!.Value))
            .ToDictionary(group => group.Key,
                group => SeasonDeletionAttemptSummary.From(group
                    .OrderByDescending(entry => entry.AttemptedUtc)
                    .First()));
    }

    private async Task<SeasonDeletionPreflight> ReadPreflightAsync(
        int sonarrId,
        int seasonNumber,
        CancellationToken cancellationToken)
    {
        var run = await rankings
                      .GetLatestCompletedRunAsync(cancellationToken)
                      .ConfigureAwait(false) ??
                  throw new SeasonDeletionPreflightException(
                      "There is no completed TV ranking; run TV ranking before deleting a season.");

        var rankedSeries = await rankings
            .GetSnapshotAsync(run.RunId, sonarrId, cancellationToken)
            .ConfigureAwait(false);

        var rankedSeason = await rankings
            .GetSeasonSnapshotAsync(run.RunId, sonarrId, seasonNumber, cancellationToken)
            .ConfigureAwait(false);

        if (rankedSeries is null || rankedSeason is null)
            throw new SeasonDeletionPreflightException(
                "The season is not part of the latest completed TV ranking; run TV ranking again.");

        var tvdbId = rankedSeason.SeriesTvdbId ?? rankedSeries.TvdbId;

        if (tvdbId is not > 0)
            throw new SeasonDeletionPreflightException(
                "The series has no TVDb ID, so its seasons cannot be deleted.");

        var catalog = await inventory
            .GetSeriesAsync(cancellationToken)
            .ConfigureAwait(false);

        var series = catalog.SingleOrDefault(item => item.Id == sonarrId) ??
                     throw new SeasonDeletionPreflightException("The series no longer exists in Sonarr.");

        var (input, _) = await inventory
            .GetInputAsync(series, clock.UtcNow, cancellationToken)
            .ConfigureAwait(false);

        if (!input.InventoryComplete)
            throw new SeasonDeletionPreflightException(
                "Sonarr's episodes and files for this series could not be read.");

        var season = SeasonInventoryBuilder
            .Derive(input)
            .SingleOrDefault(item => item.SeasonNumber == seasonNumber);

        var settings = await client
            .GetMediaManagementSettingsAsync(cancellationToken)
            .ConfigureAwait(false);

        var latest = await GetLatestAttemptsAsync(cancellationToken)
            .ConfigureAwait(false);

        var ownedFiles = season?.OwnedFiles ?? [];

        return new()
        {
            SonarrId = sonarrId,
            SeriesTvdbId = tvdbId.Value,
            SeriesTmdbId = rankedSeries.TmdbId,
            SeasonNumber = seasonNumber,
            SeriesTitle = series.Title,
            CurrentFileCount = ownedFiles.Count,
            CurrentFileIds = ownedFiles
                .Select(file => file.FileId)
                .Order()
                .ToArray(),
            CurrentBytes = ownedFiles.Sum(file => file.SizeBytes),
            RankedFileCount = rankedSeason.Files.Count,
            RankedBytes = rankedSeason.Files.Sum(file => file.SizeBytes),
            RecycleBinConfigured = settings.RecycleBinConfigured,
            SonarrAutoUnmonitor = settings.AutoUnmonitorPreviouslyDownloadedEpisodes,
            LatestAttempt = latest.GetValueOrDefault(new(sonarrId, seasonNumber)),
        };
    }

    /// <summary>
    ///     Design 06 section 11.3 steps 2 to 10, inside the auditor's revalidation delegate: any throw is audited and
    ///     nothing is sent. Every refusal reason found after the series checks is reported together.
    /// </summary>
    private async Task<DeletionPlan> RevalidateAsync(
        Attempt attempt,
        DeletionAuditContext audit,
        CancellationToken cancellationToken)
    {
        var request = attempt.Request;

        // Taken inside the delegate, after the lock: the auditor checks it is not before the attempt began.
        var startedUtc = clock.UtcNow;

        if (request.SeriesTvdbId <= 0 || request.SeasonNumber < 0)
            throw new DeletionIdentityChangedException(
                "A season deletion needs the series TVDb ID and a non-negative season number; refresh ranking before " +
                "deleting.");

        // Every series-level check, the same code as whole-series deletion (README X1).
        SeriesRevalidation series;

        try
        {
            series = await _revalidator
                .RevalidateForSeasonAsync(request.SonarrId,
                    request.SeriesTvdbId,
                    request.SeriesTmdbId,
                    audit,
                    cancellationToken)
                .ConfigureAwait(false);
        }
        catch
        {
            // The shared revalidator records the series' ranking; a season entry records only the season's.
            audit.Ranking = null;

            throw;
        }

        // Replaced by the season's ranking below, once its row loads.
        audit.Ranking = null;

        // A season key needs all three parts to match (design 06 section 5.1).
        if (series.Input.Identity.TvdbId != request.SeriesTvdbId)
            throw SeasonIdentityChanged();

        if (!series.Policy.Season.EnableSeasonCandidates)
            throw new DeletionRefusedException(
                ["season-cleanup-disabled: Season cleanup is disabled in the TV policy."]);

        var ranked = await rankings
            .GetSeasonSnapshotAsync(series.RunId, request.SonarrId, request.SeasonNumber, cancellationToken)
            .ConfigureAwait(false);

        if (ranked is null)
            throw new DeletionRefusedException(
            [
                "ranking-missing: The season is not part of the latest completed TV ranking; run TV ranking again " +
                "before deleting it.",
            ]);

        if (ranked.SeriesTvdbId is { } rankedTvdbId && rankedTvdbId != request.SeriesTvdbId)
            throw SeasonIdentityChanged();

        audit.Ranking = ToAuditRanking(series.RunId, ranked);

        var season = SeasonScoringInput
                         .FromSeries(series.Input,
                             RankedWatch(ranked, series.Ranked) is { } watch
                                 ? new Dictionary<int, SeasonWatchAggregate>
                                 {
                                     [request.SeasonNumber] = watch,
                                 }
                                 : null,
                             RankedWatchFindings(ranked))
                         .SingleOrDefault(item => item.Key.SeasonNumber == request.SeasonNumber) ??
                     throw new DeletionIdentityChangedException(
                         "The season no longer exists in Sonarr; refresh ranking before deleting.");

        var now = series.Evaluation.EvaluatedUtc;
        var reasons = SeasonVetoes(season, series, now);

        reasons.AddRange(SeasonRaces(season, series.Input, ranked, request.ConfirmedFileIds));

        // Design 06 O5: plays of the season since the ranking, read live, before the Sonarr reads that should stay
        // closest to the first send. Without ranked season watch data, season-watch-stale has already refused.
        if (season.Watch is { } rankedWatch)
            reasons.AddRange(await _watchRecheck
                .CheckAsync(series.Input, request.SeasonNumber, rankedWatch.AsOfUtc, now, cancellationToken)
                .ConfigureAwait(false));

        reasons.AddRange(await QueueVetoesAsync(season, cancellationToken)
            .ConfigureAwait(false));

        reasons.AddRange(await SettingsVetoesAsync(request, audit, cancellationToken)
            .ConfigureAwait(false));

        if (reasons.Count > 0)
            throw new DeletionRefusedException(reasons);

        attempt.RevalidationStartedUtc = startedUtc;
        attempt.PolicyVersion = audit.RevalidationPolicyVersion;

        return new(startedUtc, Plan(request.Monitoring, season, series.Input, attempt));
    }

    /// <summary>
    ///     Design 06 section 11.3 step 7: the season's own findings, with the current policy and rules, plus a season
    ///     counterpart of <c>watch-stale</c>. Inherited series findings are left out: the shared revalidator has already
    ///     refused every one of them, so this adds no series-level check.
    /// </summary>
    private static List<string> SeasonVetoes(SeasonScoringInput season, SeriesRevalidation series, DateTimeOffset now)
    {
        var evaluation = new SeasonEvaluator().Evaluate(season, series.Evaluation, series.Policy, series.Rules, now);

        var inheritedEligibility = SeasonInheritance.Eligibility(series.Evaluation.EligibilityFindings);
        var inheritedProtection = SeasonInheritance.Protection(series.Evaluation.ProtectionFindings, series.Policy.Season);

        // An enabled season watch rule that cannot evaluate means the carried-forward watch data does not satisfy the
        // current policy (for example a longer lookback window), which never counts as no plays.
        var watchScoring = evaluation
            .ScoringFindings
            .Where(finding => WatchRuleScoringCodes.Contains(finding.Code, StringComparer.Ordinal));

        var reasons = evaluation
            .EligibilityFindings
            .Except(inheritedEligibility)
            .Concat(evaluation.ProtectionFindings.Except(inheritedProtection))
            .Concat(watchScoring)
            .Select(finding => $"{finding.Code}: {finding.Message}")
            .ToList();

        var threshold = series.Policy.DataFreshnessThreshold;

        if (season.Watch is not { } watch || watch.AsOfUtc > now || now - watch.AsOfUtc > threshold)
            reasons.Add("season-watch-stale: Season watch activity from the latest TV ranking is unavailable or older " +
                        $"than the {threshold.TotalDays:0}-day freshness threshold; run TV ranking again before deleting.");

        return reasons;
    }

    /// <summary>Design 06 section 11.9: the season's files and episodes against what the ranking saw.</summary>
    private static IEnumerable<string> SeasonRaces(
        SeasonScoringInput season,
        SeriesScoringInput series,
        TvSeasonRankingItem ranked,
        IReadOnlyList<int> confirmedFileIds)
    {
        var owned = season
            .OwnedFiles
            .Select(file => file.FileId)
            .ToHashSet();

        if (owned.Count == 0)
        {
            yield return "season-already-clean: Sonarr reports no files this season owns, so there is nothing to delete.";

            yield break;
        }

        var rankedFiles = ranked
            .Files
            .Select(file => file.EpisodeFileId)
            .ToHashSet();

        if (!owned.IsSubsetOf(rankedFiles))
            yield return "season-files-changed: Sonarr has files in this season that the ranking did not see; run TV " +
                         "ranking again.";

        // A ranking that completed while the dialog was open can include a file the admin never saw counted.
        if (!owned.IsSubsetOf(confirmedFileIds))
            yield return "season-files-changed-since-confirmation: Sonarr has files in this season that the " +
                         "confirmation did not count; confirm again.";

        var rankedEpisodes = ranked
            .Episodes
            .Select(episode => episode.EpisodeId)
            .ToHashSet();

        var ownedEpisodesUnranked = series
            .Episodes
            .Where(episode => episode.FileId is { } fileId && owned.Contains(fileId))
            .Any(episode => !rankedEpisodes.Contains(episode.EpisodeId));

        var rankedEpisodeMoved = series
            .Episodes
            .Any(episode => rankedEpisodes.Contains(episode.EpisodeId) &&
                            episode.SeasonNumber != season.Key.SeasonNumber);

        if (ownedEpisodesUnranked || rankedEpisodeMoved)
            yield return "season-episodes-changed: Sonarr's episodes for this season changed after the ranking; run " +
                         "TV ranking again.";
    }

    /// <summary>Design 06 section 11.9: a download queued for the season, or a queue that cannot be read, refuses.</summary>
    private async Task<IReadOnlyList<string>> QueueVetoesAsync(
        SeasonScoringInput season,
        CancellationToken cancellationToken)
    {
        IReadOnlyList<SonarrQueueItem> queue;

        try
        {
            queue = await client
                .GetQueueForSeriesAsync(season.Key.SonarrSeriesId, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (TvSourceFailure.IsExpected(ex))
        {
            return
            [
                "season-queue-unavailable: Sonarr's download queue could not be read, so a download for this season " +
                "cannot be ruled out.",
            ];
        }

        var episodes = season
            .Episodes
            .Select(episode => episode.EpisodeId)
            .ToHashSet();

        // Released Sonarr reports an episode and season per item; its development branch reports neither, so an item
        // with neither value may be this season.
        return queue.Any(item => item.SeriesId == season.Key.SonarrSeriesId &&
                                 ((item.EpisodeId is { } episodeId && episodes.Contains(episodeId)) ||
                                  item.SeasonNumber == season.Key.SeasonNumber ||
                                  (item.EpisodeId is null && item.SeasonNumber is null)))
            ? ["season-download-queued: Sonarr is downloading episodes of this season."]
            : [];
    }

    /// <summary>Design 06 section 11.3 step 9: the settings the dialog showed must still hold.</summary>
    private async Task<IReadOnlyList<string>> SettingsVetoesAsync(
        SeasonDeletionRequest request,
        DeletionAuditContext audit,
        CancellationToken cancellationToken)
    {
        SonarrMediaManagementSettings settings;

        try
        {
            settings = await client
                .GetMediaManagementSettingsAsync(cancellationToken)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (TvSourceFailure.IsExpected(ex))
        {
            return
            [
                "sonarr-settings-unavailable: Sonarr's media-management settings could not be read; confirm again " +
                "later.",
            ];
        }

        audit.RecycleBinConfigured = settings.RecycleBinConfigured;
        audit.SonarrAutoUnmonitor = settings.AutoUnmonitorPreviouslyDownloadedEpisodes;

        return settings.RecycleBinConfigured != request.ExpectedRecycleBinConfigured ||
               settings.AutoUnmonitorPreviouslyDownloadedEpisodes != request.ExpectedSonarrAutoUnmonitor
            ? [
                "sonarr-settings-changed: The Sonarr recycle-bin or unmonitor setting changed after confirmation; " +
                "confirm again.",
            ]
            : [];
    }

    /// <summary>
    ///     Design 06 section 11.3 step 10: unmonitor every current episode of the season when chosen, then delete each
    ///     current owned file in ascending ID order.
    /// </summary>
    private static List<DeletionStep> Plan(
        DeletionMonitoringChoice monitoring,
        SeasonScoringInput season,
        SeriesScoringInput series,
        Attempt attempt)
    {
        List<DeletionStep> steps = [];

        if (monitoring == DeletionMonitoringChoice.UnmonitorSeasonEpisodes)
            steps.Add(DeletionStep.UnmonitorEpisodes(season
                .Episodes
                .Select(episode => episode.EpisodeId)
                .Order()
                .ToArray()));

        foreach (var file in season
                     .OwnedFiles
                     .DistinctBy(file => file.FileId)
                     .OrderBy(file => file.FileId))
        {
            steps.Add(DeletionStep.DeleteEpisodeFile(file.FileId,
                file.SizeBytes,
                series
                    .Episodes
                    .Where(episode => episode.FileId == file.FileId)
                    .Select(episode => episode.EpisodeId)
                    .Order()
                    .ToArray()));

            attempt.PlannedFileIds.Add(file.FileId);
        }

        return steps;
    }

    /// <summary>
    ///     Design 06 section 11.3 step 13.1: before each file DELETE, the TV policy version and rules are unchanged since
    ///     revalidation began, and Sonarr still files the file under this series and season with exactly the planned
    ///     episodes. A change throws <see cref="DeletionRefusedException" />; a failed read throws its own exception.
    ///     Nothing is sent.
    /// </summary>
    private async Task RecheckStepAsync(Attempt attempt, DeletionStep step, CancellationToken cancellationToken)
    {
        var sonarrId = attempt.Request.SonarrId;
        var seasonNumber = attempt.Request.SeasonNumber;

        var settings = await policies
            .GetCurrentAsync(cancellationToken)
            .ConfigureAwait(false);

        if (settings.PolicyVersion != attempt.PolicyVersion)
            throw ChangedDuringAttempt();

        var rules = await protections
            .GetActiveAsync(cancellationToken)
            .ConfigureAwait(false);

        if (rules.Any(rule => rule.UpdatedUtc >= attempt.RevalidationStartedUtc))
            throw ChangedDuringAttempt();

        var files = await client
            .GetEpisodeFilesAsync(sonarrId, cancellationToken)
            .ConfigureAwait(false);

        var file = files
            .Where(item => item.Id == step.EpisodeFileId)
            .DistinctBy(item => (item.SeriesId, item.SeasonNumber))
            .ToList();

        if (file is not [{ } current] ||
            current.SeriesId != sonarrId ||
            (current.SeasonNumber is { } fileSeason && fileSeason != seasonNumber))
            throw ChangedDuringAttempt();

        // Unfiltered by season, so an episode of another season that now points at the file fails the check.
        var episodes = await client
            .GetEpisodesAsync(sonarrId, cancellationToken)
            .ConfigureAwait(false);

        var referencing = episodes
            .Where(episode => episode.EpisodeFileId == step.EpisodeFileId)
            .ToList();

        if (referencing.Any(episode => episode.SeriesId != sonarrId || episode.SeasonNumber != seasonNumber) ||
            !referencing
                .Select(episode => episode.Id)
                .ToHashSet()
                .SetEquals(step.EpisodeIds) ||
            referencing.Count != step.EpisodeIds.Count)
            throw ChangedDuringAttempt();
    }

    /// <summary>
    ///     Design 06 section 11.3 steps 13.3 and 13.4: sends one step with no cancellation and classifies the answer. An
    ///     error status from Sonarr is Failed. No answer, a timeout, or an unreadable answer is thrown, which the auditor
    ///     records as Unknown. A 404 on a file is AlreadyAbsent only when a fresh read confirms the file is gone.
    /// </summary>
    private async Task<DeletionStepResult> ExecuteStepAsync(Attempt attempt, DeletionStep step)
    {
        if (step.Kind == DeletionStepKind.UnmonitorEpisodes)
        {
            try
            {
                await client
                    .SetEpisodesMonitoredAsync(step.EpisodeIds, false, CancellationToken.None)
                    .ConfigureAwait(false);
            }
            catch (HttpRequestException ex) when (ex.StatusCode is not null)
            {
                return DeletionStepResult.Failed(DeletionFailureCategory.ServiceUnavailable);
            }

            return DeletionStepResult.Succeeded;
        }

        var fileId = step.EpisodeFileId!.Value;
        SonarrEpisodeFileDeleteResult result;

        try
        {
            result = await client
                .DeleteEpisodeFileAsync(fileId, CancellationToken.None)
                .ConfigureAwait(false);
        }
        catch (HttpRequestException ex) when (ex.StatusCode is not null)
        {
            return DeletionStepResult.Failed(DeletionFailureCategory.ServiceUnavailable);
        }

        return result switch
        {
            SonarrEpisodeFileDeleteResult.Deleted => DeletionStepResult.Succeeded,
            SonarrEpisodeFileDeleteResult.NotFound => await ConfirmAbsentAsync(attempt.Request.SonarrId, fileId)
                .ConfigureAwait(false),
            _ => DeletionStepResult.Unknown(DeletionFailureCategory.InvalidResponse),
        };
    }

    /// <summary>
    ///     A 404 counts as already absent only after the series' files are read again and the file is not among them, so
    ///     a broken proxy path that answers 404 to everything is never a successful cleanup.
    /// </summary>
    private async Task<DeletionStepResult> ConfirmAbsentAsync(int sonarrId, int fileId)
    {
        try
        {
            var files = await client
                .GetEpisodeFilesAsync(sonarrId, CancellationToken.None)
                .ConfigureAwait(false);

            return files.Any(file => file.Id == fileId)
                ? DeletionStepResult.Failed(DeletionFailureCategory.InvalidResponse)
                : DeletionStepResult.AlreadyAbsent;
        }
        catch (Exception)
        {
            return DeletionStepResult.Failed(DeletionFailureCategory.InvalidResponse);
        }
    }

    /// <summary>
    ///     Design 06 section 11.3 step 14: how many planned files Sonarr still reports, and how many files of the season
    ///     it reports that were not planned (imported during the attempt). A throw leaves both unknown.
    /// </summary>
    private async Task<DeletionPostCheck?> PostCheckAsync(Attempt attempt)
    {
        var sonarrId = attempt.Request.SonarrId;
        var seasonNumber = attempt.Request.SeasonNumber;

        var files = await client
            .GetEpisodeFilesAsync(sonarrId, CancellationToken.None)
            .ConfigureAwait(false);

        var episodes = await client
            .GetEpisodesAsync(sonarrId, CancellationToken.None)
            .ConfigureAwait(false);

        var remaining = files
            .Select(file => file.Id)
            .Distinct()
            .Count(attempt.PlannedFileIds.Contains);

        var added = files
            .DistinctBy(file => file.Id)
            .Where(file => !attempt.PlannedFileIds.Contains(file.Id))
            .Count(file =>
            {
                var seasons = episodes
                    .Where(episode => episode.EpisodeFileId == file.Id)
                    .Select(episode => episode.SeasonNumber)
                    .Distinct()
                    .ToList();

                return seasons is [var only]
                    ? only == seasonNumber && (file.SeasonNumber is null || file.SeasonNumber == seasonNumber)
                    : seasons.Count == 0 && file.SeasonNumber == seasonNumber;
            });

        return new(remaining, added);
    }

    /// <summary>
    ///     The ranked season watch, as of the series row's watch timestamp (season rows share the series row's source
    ///     timestamps). Null when any part is missing, never zero plays.
    /// </summary>
    private static SeasonWatchAggregate? RankedWatch(TvSeasonRankingItem season, TvRankingItem series) =>
        season is
        {
            EpisodePlays: { } plays,
            DistinctViewers: { } viewers,
            WatchWindowStartUtc: { } windowStartUtc,
        } &&
        series.WatchAsOfUtc is { } asOfUtc
            ? new(plays, viewers, season.LastWatchedUtc, windowStartUtc, asOfUtc)
            : null;

    /// <summary>The ranked season row's <c>watch-*</c> findings, carried forward as the series path carries its own.</summary>
    private static IReadOnlyList<SeriesFinding> RankedWatchFindings(TvSeasonRankingItem season) =>
        season
            .EligibilityFindings
            .Where(finding => finding.Code.StartsWith(WatchFindingPrefix, StringComparison.Ordinal))
            .Select(finding => new SeriesFinding(finding.Code, finding.Message))
            .ToArray();

    private static DeletionAuditRanking ToAuditRanking(Guid runId, TvSeasonRankingItem season) =>
        new()
        {
            RunId = runId,
            PolicyVersion = season.PolicyVersion,
            TotalScore = season.TotalScore,
            Contributions = season
                .Contributions
                .Select(contribution => new DeletionAuditScoreContribution(contribution.RuleId,
                    contribution.DisplayName,
                    contribution.NormalizedValue,
                    contribution.Weight,
                    contribution.WeightedValue))
                .ToList(),
        };

    private static DeletionIdentityChangedException SeasonIdentityChanged() =>
        new("The Sonarr series or season identity changed; refresh ranking before deleting.");

    private static DeletionRefusedException ChangedDuringAttempt() =>
        new([DeletionStepRefusals.ChangedDuringAttempt]);

    /// <summary>What one attempt's delegates share: the request, and what revalidation fixed for the steps.</summary>
    private sealed class Attempt(SeasonDeletionRequest request)
    {
        public SeasonDeletionRequest Request { get; } = request;

        public DateTimeOffset RevalidationStartedUtc { get; set; }

        public int? PolicyVersion { get; set; }

        public HashSet<int> PlannedFileIds { get; } = [];
    }
}
