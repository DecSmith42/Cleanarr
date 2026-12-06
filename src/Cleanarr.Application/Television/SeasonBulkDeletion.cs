namespace Cleanarr.Application.Television;

/// <summary>
///     Bulk season deletion through rank (design 06 PR 6a). It selects targets from the season preview and runs one
///     attempt per season through <see cref="ISonarrSeasonManagementService.DeleteSeasonAsync" />, so every season gets
///     the same revalidation, target lock, session gate check and step audit as a single-row season delete. It has no
///     deletion path of its own.
/// </summary>
public static class SeasonBulkDeletion
{
    /// <summary>Why nothing is selected: the season preview is withheld.</summary>
    public const string PreviewUnavailableReason =
        "Season recommendations are no longer available, so nothing was deleted.";

    /// <summary>Why nothing is selected: the season preview is withheld in volume mode (design 07).</summary>
    public const string VolumeModeReason =
        "Season recommendations are not available while storage volumes are configured, so nothing was deleted.";

    /// <summary>Why nothing is selected: no season is ranked within the selected rank.</summary>
    public const string NoTargetsReason = "No remaining season recommendations exist within the selected rank.";

    /// <summary>Why nothing is sent: the preflights read different Sonarr settings.</summary>
    public const string SettingsDisagreeReason =
        "Sonarr's media-management settings changed while the deletion was being prepared, so nothing was deleted.";

    /// <summary>
    ///     Why nothing is sent: a preflight read another series, or another season, than the selected target.
    /// </summary>
    public const string IdentityChangedReason =
        "A selected season's series changed while the deletion was being prepared, so nothing was deleted.";

    /// <summary>
    ///     Selects the seasons ranked 1 through <paramref name="throughRank" /> in <paramref name="preview" />, which must
    ///     be the season preview just reloaded. Nothing is selected, with a fixed reason, unless that preview is
    ///     available, and never in volume mode, where the season preview is withheld.
    /// </summary>
    public static SeasonBulkSelection SelectTargets(
        TvSeasonStorageRecommendation preview,
        bool volumeMode,
        int throughRank)
    {
        ArgumentNullException.ThrowIfNull(preview);

        if (volumeMode)
            return SeasonBulkSelection.Refused(VolumeModeReason);

        if (!preview.IsAvailable)
            return SeasonBulkSelection.Refused(PreviewUnavailableReason);

        var targets = preview
            .Items
            .Take(Math.Max(throughRank, 0))
            .ToList();

        return targets.Count == 0
            ? SeasonBulkSelection.Refused(NoTargetsReason)
            : new(targets, null);
    }

    /// <summary>
    ///     Whether every preflight read the same two Sonarr settings, so the confirmation can state them once. Sonarr
    ///     holds them once for the whole instance, so a difference means they changed while the preflights ran.
    /// </summary>
    public static bool SettingsAgree(IReadOnlyList<SeasonDeletionPreflight> preflights)
    {
        ArgumentNullException.ThrowIfNull(preflights);

        return preflights
            .Select(preflight => (preflight.RecycleBinConfigured, preflight.SonarrAutoUnmonitor))
            .Distinct()
            .Count() <= 1;
    }

    /// <summary>
    ///     Whether each preflight read the season it was asked for, in the series the selected target was ranked under:
    ///     the same Sonarr ID, season number and series TVDb ID, in the same order. The preflight reads the latest
    ///     completed run when it runs, so a TV run that completes while the deletion is prepared can give a Sonarr ID
    ///     another series identity; the requests carry the preflight's identity, and the confirmation names the targets
    ///     from the overview loaded before the preflights, so the two must agree before anything is confirmed. A target
    ///     with no series TVDb ID never agrees.
    /// </summary>
    public static bool PreflightsMatchTargets(
        IReadOnlyList<TvSeasonRankingItem> targets,
        IReadOnlyList<SeasonDeletionPreflight> preflights)
    {
        ArgumentNullException.ThrowIfNull(targets);
        ArgumentNullException.ThrowIfNull(preflights);

        return targets.Count == preflights.Count
            && targets
                .Zip(preflights)
                .All(pair => pair.First.SonarrId == pair.Second.SonarrId
                    && pair.First.SeasonNumber == pair.Second.SeasonNumber
                    && pair.First.SeriesTvdbId == pair.Second.SeriesTvdbId);
    }

    /// <summary>
    ///     Builds each season's request from its own preflight, as the single-row dialog does: the files the confirmation
    ///     counted are the confirmed files, and the settings it showed are the expected settings. One monitoring choice
    ///     applies to every season.
    /// </summary>
    public static IReadOnlyList<SeasonDeletionRequest> CreateRequests(
        IReadOnlyList<SeasonDeletionPreflight> preflights,
        DeletionMonitoringChoice monitoring)
    {
        ArgumentNullException.ThrowIfNull(preflights);

        if (!Enum.IsDefined(monitoring))
            throw new ArgumentOutOfRangeException(nameof(monitoring), monitoring, "Unknown monitoring choice.");

        return preflights
            .Select(preflight => new SeasonDeletionRequest(preflight.SonarrId,
                preflight.SeriesTvdbId,
                preflight.SeriesTmdbId,
                preflight.SeasonNumber,
                DeletionTrigger.Bulk,
                monitoring,
                preflight.RecycleBinConfigured,
                preflight.SonarrAutoUnmonitor,
                preflight.CurrentFileIds))
            .ToList();
    }

    /// <summary>
    ///     Whether a file DELETE was sent: a file step reached Sent, so it is counted as deleted, unknown or failed. The
    ///     first file step's Planned-to-Sent write is the one that sets the entry's <c>DeleteRequestSent</c>.
    /// </summary>
    public static bool FileDeleteSent(SeasonFileStepCounts files)
    {
        ArgumentNullException.ThrowIfNull(files);

        return files.Deleted + files.Unknown + files.Failed > 0;
    }

    /// <summary>
    ///     The stop rule (design 06 section 11.8): the loop stops after an attempt whose outcome is Incomplete, Pending, or
    ///     Failed with a file DELETE sent, and after any attempt whose outcome could not be recorded, because its entry
    ///     then stays Pending. Sonarr is then in a state the admin should look at before more writes. Deleted, Refused,
    ///     and Failed with no file DELETE sent (an unmonitor step alone) do not stop it.
    /// </summary>
    public static bool StopsBulk(SeasonDeletionResult result)
    {
        ArgumentNullException.ThrowIfNull(result);

        if (!result.OutcomeRecorded)
            return true;

        return result.Outcome switch
        {
            DeletionAuditOutcome.Incomplete or DeletionAuditOutcome.Pending => true,
            DeletionAuditOutcome.Failed => FileDeleteSent(result.Files),
            _ => false,
        };
    }

    /// <summary>
    ///     Runs the confirmed requests one at a time, in order, through <paramref name="service" />. Each attempt is sent
    ///     with <see cref="CancellationToken.None" />, as a single-row attempt is; <paramref name="stopToken" /> is checked
    ///     only between attempts, so a disposed page starts no further season. A thrown attempt stopped before its
    ///     write-ahead, so nothing was sent, and the loop goes on (a refusal, a busy target, a changed identity, an
    ///     unavailable audit or a source failure). After the attempt that the stop rule names, and after
    ///     <paramref name="stopToken" /> is cancelled, every remaining season is reported as not attempted.
    ///     <paramref name="beforeAttempt" />, when given, is called with the request's index before each attempt, for
    ///     progress; a throw from it is ignored, so progress can never stop or skip an attempt.
    /// </summary>
    public static async Task<IReadOnlyList<SeasonBulkItemResult>> RunAsync(
        ISonarrSeasonManagementService service,
        IReadOnlyList<SeasonDeletionRequest> requests,
        CancellationToken stopToken,
        Func<int, Task>? beforeAttempt = null)
    {
        ArgumentNullException.ThrowIfNull(service);
        ArgumentNullException.ThrowIfNull(requests);

        if (requests.Any(request => request.Trigger != DeletionTrigger.Bulk))
            throw new ArgumentException("Every bulk season request must have the Bulk trigger.", nameof(requests));

        var results = new List<SeasonBulkItemResult>(requests.Count);
        var stopped = false;

        for (var index = 0; index < requests.Count; index++)
        {
            var request = requests[index];

            if (stopped || stopToken.IsCancellationRequested)
            {
                results.Add(new(request, SeasonBulkItemStatus.NotAttempted, null, null));

                continue;
            }

            if (beforeAttempt is not null)
            {
                try
                {
                    await beforeAttempt(index).ConfigureAwait(false);
                }
                catch (Exception)
                {
                    // Progress only.
                }

                if (stopToken.IsCancellationRequested)
                {
                    results.Add(new(request, SeasonBulkItemStatus.NotAttempted, null, null));

                    continue;
                }
            }

            try
            {
                var result = await service
                    .DeleteSeasonAsync(request, CancellationToken.None)
                    .ConfigureAwait(false);

                stopped = StopsBulk(result);
                results.Add(new(request,
                    stopped
                        ? SeasonBulkItemStatus.Stopped
                        : SeasonBulkItemStatus.Completed,
                    result,
                    null));
            }
            catch (Exception ex)
            {
                results.Add(new(request, SeasonBulkItemStatus.Thrown, null, ex));
            }
        }

        return results;
    }
}

/// <summary>The seasons a bulk action targets, in rank order, or the fixed reason none are.</summary>
public sealed record SeasonBulkSelection(IReadOnlyList<TvSeasonRankingItem> Targets, string? RefusalReason)
{
    internal static SeasonBulkSelection Refused(string reason) => new([], reason);
}

/// <summary>What happened to one season of a bulk action.</summary>
public enum SeasonBulkItemStatus
{
    /// <summary>The attempt passed its write-ahead and returned a result that does not stop the loop.</summary>
    Completed,

    /// <summary>The attempt returned a result that stops the loop (design 06 section 11.8).</summary>
    Stopped,

    /// <summary>The attempt threw before its write-ahead, so nothing was sent.</summary>
    Thrown,

    /// <summary>No attempt was made, because the loop had stopped or the page closed.</summary>
    NotAttempted,
}

/// <summary>One season's result in a bulk action.</summary>
/// <param name="Request">The confirmed request.</param>
/// <param name="Status">What happened.</param>
/// <param name="Result">The attempt's result when it passed its write-ahead; otherwise null.</param>
/// <param name="Error">The exception when the attempt threw; otherwise null.</param>
public sealed record SeasonBulkItemResult(
    SeasonDeletionRequest Request,
    SeasonBulkItemStatus Status,
    SeasonDeletionResult? Result,
    Exception? Error
);
