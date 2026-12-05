namespace Cleanarr.Application.Automation;

/// <summary>
///     Default <see cref="IAutomationSettingsService" />. It validates D4 (Execute needs the master switch), O3 (and an
///     acknowledged dry-run with the same limits and target from the last 7 days), D15 (the target is no larger than the
///     ranking free-space buffer) and D22 (only Off in volume mode), and approves every saved version against the
///     current ranking policy, which is how an admin re-approves after a scoring change.
/// </summary>
internal sealed class AutomationSettingsService(
    IEnumerable<IAutomationLibrarySource> sources,
    IAutomationControlStore control,
    IAutomationRunStore runs,
    IAutomationRunControl runControl,
    IAutomationMasterSwitch masterSwitch,
    IVolumeModeIndicator volumeMode,
    IClock clock
) : IAutomationSettingsService
{
    private const int HistoryLimit = 50;

    /// <summary>How recent an acknowledged dry-run must be for Execute to be saved with its limits (design 08 O3).</summary>
    internal static readonly TimeSpan AcknowledgedDryRunWindow = TimeSpan.FromDays(7);

    /// <summary>How many recent dry-runs of a library are searched for an acknowledged one.</summary>
    private const int DryRunSearchLimit = 50;

    private readonly IReadOnlyDictionary<AutomationLibrary, IAutomationLibrarySource> _sources =
        sources.ToDictionary(source => source.Library);

    public async Task<AutomationSettingsView> GetAsync(
        AutomationLibrary library,
        CancellationToken cancellationToken = default)
    {
        var source = Source(library);

        var current = await source
            .GetPolicyAsync(cancellationToken)
            .ConfigureAwait(false);

        var history = await source
            .GetPolicyHistoryAsync(HistoryLimit, cancellationToken)
            .ConfigureAwait(false);

        var ranking = await source
            .GetRankingPolicyAsync(cancellationToken)
            .ConfigureAwait(false);

        var acknowledged = await GetAcknowledgedDryRunAsync(library, ranking.Version, cancellationToken)
            .ConfigureAwait(false);

        return new()
        {
            Library = library,
            Current = current,
            History = history,
            CurrentRankingPolicyVersion = ranking.Version,
            RankingFreeSpaceBufferBytes = ranking.FreeSpaceBufferBytes,
            VolumeModeConfigured = volumeMode.IsVolumeModeConfigured,
            AvailableModes = volumeMode.IsVolumeModeConfigured
                ? [AutomationMode.Off]
                : [AutomationMode.Off, AutomationMode.DryRun, AutomationMode.Execute],
            AllowExecution = masterSwitch.AllowExecution,
            ExecuteBlockedReason = ExecuteBlockedReason(acknowledged, current.Limits, current.TargetFreeBytes),
            AcknowledgedDryRun = acknowledged,
        };
    }

    public async Task<AutomationPolicySettings> SaveAsync(
        AutomationLibrary library,
        AutomationPolicyInput input,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(input.Limits);

        var source = Source(library);

        if (!Enum.IsDefined(input.Mode))
            throw new AutomationSettingsException("Unknown automation mode.");

        if (input.Mode != AutomationMode.Off && volumeMode.IsVolumeModeConfigured)
            throw new AutomationSettingsException(AutomationText.VolumeModeReason);

        var ranking = await source
            .GetRankingPolicyAsync(cancellationToken)
            .ConfigureAwait(false);

        if (input.Mode == AutomationMode.Execute)
        {
            var acknowledged = await GetAcknowledgedDryRunAsync(library, ranking.Version, cancellationToken)
                .ConfigureAwait(false);

            if (ExecuteBlockedReason(acknowledged, input.Limits, input.TargetFreeBytes) is { } blocked)
                throw new AutomationSettingsException(blocked);
        }

        // Turning a library Off is always allowed, even when the ranking buffer has shrunk below the saved target.
        if (input.Mode != AutomationMode.Off &&
            input.TargetFreeBytes is { } target &&
            target > ranking.FreeSpaceBufferBytes)
            throw new AutomationSettingsException(
                "The free-space target must be no larger than the ranking policy's free-space buffer.");

        var policy = new AutomationPolicySettings
        {
            Mode = input.Mode,
            Limits = input.Limits,
            TargetFreeBytes = input.TargetFreeBytes,
            ApprovedRankingPolicyVersion = ranking.Version,
        };

        try
        {
            policy.Validate();
        }
        catch (ArgumentException ex) when (ex is not AutomationSettingsException)
        {
            // Validation messages are fixed text, written for this page.
            throw new AutomationSettingsException(ex.Message);
        }

        var saved = await source
            .SavePolicyAsync(policy, cancellationToken)
            .ConfigureAwait(false);

        // A run in progress stops at once; its per-item check would also see the new version.
        runControl.RequestStop(library, AutomationStopReason.PolicyChanged);
        runControl.NotifyStateChanged();

        return saved;
    }

    public async Task SetPausedAsync(bool paused, CancellationToken cancellationToken = default)
    {
        try
        {
            // Pausing writes first, then stops the run, so the persisted pause is what the run's check finds.
            await control
                .SetPausedAsync(paused, clock.UtcNow, paused ? CancellationToken.None : cancellationToken)
                .ConfigureAwait(false);
        }
        finally
        {
            // A pause stops the run in progress even when its write failed: stopping must never depend on the store.
            if (paused)
                runControl.RequestStop(null, AutomationStopReason.KillSwitch);
        }

        // Open pages in other circuits show or clear their pause warning now, not at their next navigation.
        runControl.NotifyStateChanged();
    }

    public async Task AcknowledgeRunAsync(Guid runId, CancellationToken cancellationToken = default)
    {
        // The run in progress is not latched; it has not ended.
        if (runControl.ActiveRunId == runId)
            throw new AutomationSettingsException("The run is still in progress.");

        var detail = await runs
            .GetAsync(runId, cancellationToken)
            .ConfigureAwait(false);

        if (detail?.Run is not { } run)
            throw new AutomationSettingsException("The automation run does not exist.");

        // Again after the read: a run saves its Running row just before it registers.
        if (runControl.ActiveRunId == runId)
            throw new AutomationSettingsException("The run is still in progress.");

        if (run.AcknowledgedUtc is not null)
            throw new AutomationSettingsException("The automation run has already been acknowledged.");

        if (!NeedsAcknowledgement(run))
            throw new AutomationSettingsException("The automation run needs no acknowledgement.");

        try
        {
            await runs
                .AcknowledgeAsync(runId, clock.UtcNow, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (AutomationRunStoreException ex)
        {
            // The store's messages are fixed text.
            throw new AutomationSettingsException(ex.Message);
        }

        runControl.NotifyStateChanged();
    }

    /// <summary>
    ///     A run an admin may acknowledge: an execute run that latches its library (design 08 D17), or a dry-run that
    ///     ran its plan, whose acknowledgement records that the admin reviewed it (O3).
    /// </summary>
    internal static bool NeedsAcknowledgement(AutomationRunRecord run) =>
        run.Mode switch
        {
            AutomationMode.Execute => run.Status is AutomationRunStatus.Interrupted or AutomationRunStatus.Failed
                                          or AutomationRunStatus.Running ||
                                      (run.Status == AutomationRunStatus.Stopped &&
                                       run.StopReason is { } reason &&
                                       AutomationStopRules.Latches(reason)),
            AutomationMode.DryRun => run.Status is AutomationRunStatus.Completed or AutomationRunStatus.Stopped,
            _ => false,
        };

    /// <summary>
    ///     Why Execute cannot be saved with <paramref name="limits" /> and <paramref name="target" />: the master switch
    ///     first, then the acknowledged dry-run (design 08 O3), which must match the limits a run copies (the item limit,
    ///     the byte limit and the target).
    /// </summary>
    private string? ExecuteBlockedReason(AutomationRunRecord? acknowledged, AutomationLimits limits, long? target)
    {
        if (volumeMode.IsVolumeModeConfigured)
            return AutomationText.VolumeModeReason;

        if (!masterSwitch.AllowExecution)
            return AutomationText.MasterSwitchOffReason;

        return acknowledged is not null &&
               acknowledged.MaxItemsPerRun == limits.MaxItemsPerRun &&
               acknowledged.MaxBytesPerRun == limits.MaxBytesPerRun &&
               acknowledged.TargetFreeBytes == target
            ? null
            : AutomationText.ExecuteNeedsAcknowledgedDryRunReason;
    }

    /// <summary>
    ///     The latest acknowledged dry-run of the library from the last 7 days that evaluated every planned item (it
    ///     ended at its projected target, its plan's end or a limit, so nothing was left not attempted) under the current
    ///     ranking policy, or null. A dry-run under an older ranking policy does not show what the current scoring would
    ///     delete.
    /// </summary>
    private async Task<AutomationRunRecord?> GetAcknowledgedDryRunAsync(
        AutomationLibrary library,
        int rankingPolicyVersion,
        CancellationToken cancellationToken)
    {
        var now = clock.UtcNow;

        var recent = await runs
            .GetRecentAsync(DryRunSearchLimit, library, false, cancellationToken)
            .ConfigureAwait(false);

        return recent.FirstOrDefault(run => run.Mode == AutomationMode.DryRun &&
                                            run.StopReason is AutomationStopReason.TargetProjected
                                                or AutomationStopReason.PlanExhausted
                                                or AutomationStopReason.MaxItemsReached
                                                or AutomationStopReason.MaxBytesReached &&
                                            run.Status is AutomationRunStatus.Completed or AutomationRunStatus.Stopped &&
                                            run.RankingPolicyVersion == rankingPolicyVersion &&
                                            run.AcknowledgedUtc is not null &&
                                            run.StartedUtc <= now &&
                                            now - run.StartedUtc <= AcknowledgedDryRunWindow);
    }

    private IAutomationLibrarySource Source(AutomationLibrary library) =>
        Enum.IsDefined(library)
            ? _sources[library]
            : throw new ArgumentOutOfRangeException(nameof(library));
}

/// <summary>Default <see cref="IAutomationQueryService" />. It only reads the database and in-process state.</summary>
internal sealed class AutomationQueryService(
    IEnumerable<IAutomationLibrarySource> sources,
    IAutomationRunStore runs,
    IAutomationControlStore control,
    IAutomationRunControl runControl,
    IDeletionReviewService reviews,
    IAutomationMasterSwitch masterSwitch,
    IVolumeModeIndicator volumeMode,
    ILogger<AutomationQueryService> logger
) : IAutomationQueryService
{
    private const int HistoryLimit = 100;

    /// <summary>How many recent dry-runs are inspected for a repeatedly refused first candidate.</summary>
    private const int StallWindow = 5;

    private readonly IReadOnlyList<IAutomationLibrarySource> _sources =
        [.. sources.OrderBy(source => source.Library)];

    public async Task<AutomationOverview> GetOverviewAsync(CancellationToken cancellationToken = default)
    {
        var state = await control
            .GetCurrentAsync(cancellationToken)
            .ConfigureAwait(false);

        var recent = await runs
            .GetRecentAsync(HistoryLimit, cancellationToken)
            .ConfigureAwait(false);

        var libraries = new List<AutomationLibraryStatus>();

        foreach (var source in _sources)
            libraries.Add(await GetLibraryAsync(source, cancellationToken)
                .ConfigureAwait(false));

        return new()
        {
            Control = state,
            VolumeModeConfigured = volumeMode.IsVolumeModeConfigured,
            AllowExecution = masterSwitch.AllowExecution,
            ActiveLibrary = runControl.ActiveLibrary,
            Libraries = libraries,
            RecentRuns = recent,
        };
    }

    public Task<AutomationRunDetail?> GetRunAsync(Guid runId, CancellationToken cancellationToken = default) =>
        runs.GetAsync(runId, cancellationToken);

    public async Task<AutomationNotice> GetNoticeAsync(
        AutomationLibrary library,
        CancellationToken cancellationToken = default)
    {
        var source = _sources.Single(candidate => candidate.Library == library);

        var state = await control
            .GetCurrentAsync(cancellationToken)
            .ConfigureAwait(false);

        var policy = await source
            .GetPolicyAsync(cancellationToken)
            .ConfigureAwait(false);

        var lastDryRun = await GetLastDryRunAsync(library, cancellationToken)
            .ConfigureAwait(false);

        return new()
        {
            Paused = state.Paused,
            Mode = policy.Mode,
            Policy = policy,
            AllowExecution = masterSwitch.AllowExecution,
            ActiveLibrary = runControl.ActiveLibrary,
            LastDryRunId = lastDryRun?.Id,
        };
    }

    private async Task<AutomationLibraryStatus> GetLibraryAsync(
        IAutomationLibrarySource source,
        CancellationToken cancellationToken)
    {
        var policy = await source
            .GetPolicyAsync(cancellationToken)
            .ConfigureAwait(false);

        var ranking = await source
            .GetRankingPolicyAsync(cancellationToken)
            .ConfigureAwait(false);

        DateTimeOffset? nextEligible = null;

        if (policy.Mode != AutomationMode.Off)
        {
            // The cool-down is per effective mode: a scheduled run of an Execute policy is an execute run.
            var lastStart = await runs
                .GetLastStartAsync(source.Library, policy.Mode, cancellationToken)
                .ConfigureAwait(false);

            nextEligible = lastStart + policy.Limits.MinimumGapBetweenRuns;
        }

        int? unresolved;

        try
        {
            unresolved = (await reviews
                    .GetUnresolvedAsync(source.Library, cancellationToken)
                    .ConfigureAwait(false))
                .Count;

            CleanarrTelemetry.AutomationBlocked.Record(unresolved.Value,
                new KeyValuePair<string, object?>("library",
                    source.Library == AutomationLibrary.Movies
                        ? "movies"
                        : "television"));
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.LogWarning("Could not read unresolved deletion attempts for automation ({ExceptionType}).",
                ex.GetType().Name);

            unresolved = null;
        }

        IReadOnlyList<AutomationRunRecord>? latched;

        try
        {
            // Read outside the scheduler lock, so the run in progress, which is Running, is dropped. It is read after
            // the query, because a run saves its Running row just before it registers.
            var blocking = await runs
                .GetUnacknowledgedBlockingRunsAsync(source.Library, cancellationToken)
                .ConfigureAwait(false);

            var active = runControl.ActiveRunId;

            latched = [.. blocking.Where(run => run.Id != active)];
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.LogWarning("Could not read latched automation runs ({ExceptionType}).", ex.GetType().Name);

            latched = null;
        }

        // Read per library, so skipped runs and the other library never push these out of a bounded history.
        var lastRun = (await runs
                .GetRecentAsync(1, source.Library, true, cancellationToken)
                .ConfigureAwait(false))
            .FirstOrDefault();

        var lastDryRun = await GetLastDryRunAsync(source.Library, cancellationToken)
            .ConfigureAwait(false);

        var (stalledRuns, stallReasons) = await GetFirstCandidateStallAsync(source.Library, cancellationToken)
            .ConfigureAwait(false);

        return new()
        {
            Library = source.Library,
            Policy = policy,
            CurrentRankingPolicyVersion = ranking.Version,
            RankingFreeSpaceBufferBytes = ranking.FreeSpaceBufferBytes,
            LastRun = lastRun,
            LastDryRun = lastDryRun,
            NextEligibleUtc = nextEligible,
            UnresolvedAttempts = unresolved,
            FirstCandidateRefusedRuns = stalledRuns,
            FirstCandidateRefusalReasons = stallReasons,
            LatchedRuns = latched,
        };
    }

    /// <summary>
    ///     Counts the latest dry-runs, in a row, whose first planned item was the same item and was refused (design 08
    ///     section 8.5), so the admin can see a head-of-line stall.
    /// </summary>
    private async Task<(int Runs, IReadOnlyList<string> Reasons)> GetFirstCandidateStallAsync(
        AutomationLibrary library,
        CancellationToken cancellationToken)
    {
        var recent = await runs
            .GetRecentAsync(StallWindow, library, false, cancellationToken)
            .ConfigureAwait(false);

        var count = 0;
        int? managerId = null;
        IReadOnlyList<string> reasons = [];

        foreach (var run in recent)
        {
            var detail = await runs
                .GetAsync(run.Id, cancellationToken)
                .ConfigureAwait(false);

            var first = detail?.Items.FirstOrDefault(item => item.Position == 0 &&
                                                              item.Outcome != AutomationItemOutcome.ExcludedAntiChurn);

            if (first is not { Outcome: AutomationItemOutcome.WouldRefuse or AutomationItemOutcome.Refused } ||
                (managerId is not null && first.ManagerId != managerId))
                break;

            if (count == 0)
                reasons = first.Reasons;

            managerId = first.ManagerId;
            count++;
        }

        return (count, reasons);
    }

    private async Task<AutomationRunRecord?> GetLastDryRunAsync(
        AutomationLibrary library,
        CancellationToken cancellationToken) =>
        (await runs
            .GetRecentAsync(HistoryLimit, library, false, cancellationToken)
            .ConfigureAwait(false))
        .FirstOrDefault(run => run.Mode == AutomationMode.DryRun);
}
