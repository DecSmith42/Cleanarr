namespace Cleanarr.Application.Automation;

/// <summary>
///     Default <see cref="IAutomationSettingsService" />. It validates D3 (no Execute in this version), D15 (the target
///     is no larger than the ranking free-space buffer) and D22 (only Off in volume mode), and approves every saved
///     version against the current ranking policy, which is how an admin re-approves after a scoring change.
/// </summary>
internal sealed class AutomationSettingsService(
    IEnumerable<IAutomationLibrarySource> sources,
    IAutomationControlStore control,
    IAutomationRunControl runControl,
    IVolumeModeIndicator volumeMode,
    IClock clock
) : IAutomationSettingsService
{
    private const int HistoryLimit = 50;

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
                : [AutomationMode.Off, AutomationMode.DryRun],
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

        if (input.Mode == AutomationMode.Execute)
            throw new AutomationSettingsException(AutomationText.ExecuteUnavailableReason);

        if (!Enum.IsDefined(input.Mode))
            throw new AutomationSettingsException("Unknown automation mode.");

        if (input.Mode != AutomationMode.Off && volumeMode.IsVolumeModeConfigured)
            throw new AutomationSettingsException(AutomationText.VolumeModeReason);

        var ranking = await source
            .GetRankingPolicyAsync(cancellationToken)
            .ConfigureAwait(false);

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
        // Pausing writes first, then stops the run, so the persisted pause is what the run's check finds.
        await control
            .SetPausedAsync(paused, clock.UtcNow, paused ? CancellationToken.None : cancellationToken)
            .ConfigureAwait(false);

        if (paused)
            runControl.RequestStop(null, AutomationStopReason.KillSwitch);

        // Open pages in other circuits show or clear their pause warning now, not at their next navigation.
        runControl.NotifyStateChanged();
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
            var lastStart = await runs
                .GetLastStartAsync(source.Library, AutomationMode.DryRun, cancellationToken)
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

    // Every run is a dry run in this version; the mode filter keeps the meaning once execute runs exist.
    private async Task<AutomationRunRecord?> GetLastDryRunAsync(
        AutomationLibrary library,
        CancellationToken cancellationToken) =>
        (await runs
            .GetRecentAsync(HistoryLimit, library, false, cancellationToken)
            .ConfigureAwait(false))
        .FirstOrDefault(run => run.Mode == AutomationMode.DryRun);
}
