namespace Cleanarr.Application.Automation;

/// <summary>
///     Runs one library's automation (design 08 section 8). This version is dry-run only: there is no execute branch,
///     the effective mode is always <see cref="AutomationMode.DryRun" />, and the runner never references
///     <see cref="DeletionAuditor" />, a management service, <see cref="DeletionTargetLocks" /> or a delete call. Each
///     planned item goes through the library's shared revalidator, exactly as a manual deletion would, and the run
///     records what would have happened.
///     <para>
///         The caller runs it inside the ranking scheduler's lock, in its own scope. Missing, stale or invalid data
///         skips the run or stops it; it never widens what the run looks at.
///     </para>
/// </summary>
internal sealed class AutomationRunner
{
    private readonly IReadOnlyDictionary<AutomationLibrary, IAutomationLibrarySource> _sources;
    private readonly IAutomationRunStore _runs;
    private readonly IAutomationControlStore _control;
    private readonly IAutomationRunControl _runControl;
    private readonly IDeletionAuditStore _audits;
    private readonly IVolumeModeIndicator _volumeMode;
    private readonly IClock _clock;
    private readonly ILogger<AutomationRunner> _logger;

    public AutomationRunner(
        IEnumerable<IAutomationLibrarySource> sources,
        IAutomationRunStore runs,
        IAutomationControlStore control,
        IAutomationRunControl runControl,
        IDeletionAuditStore audits,
        IVolumeModeIndicator volumeMode,
        IClock clock,
        ILogger<AutomationRunner> logger)
    {
        _sources = sources.ToDictionary(source => source.Library);
        _runs = runs;
        _control = control;
        _runControl = runControl;
        _audits = audits;
        _volumeMode = volumeMode;
        _clock = clock;
        _logger = logger;
    }

    /// <summary>
    ///     Runs automation for <paramref name="library" />. <paramref name="cycleStartUtc" /> is when the scheduler cycle
    ///     began; a scheduled run needs a clean ranking that started at or after it. <paramref name="hostStopping" />
    ///     stops the run as <see cref="AutomationStopReason.HostStopping" />.
    /// </summary>
    public async Task<AutomationRunOutcome> RunAsync(
        AutomationLibrary library,
        AutomationRunTrigger trigger,
        DateTimeOffset cycleStartUtc,
        CancellationToken hostStopping)
    {
        if (!Enum.IsDefined(library))
            throw new ArgumentOutOfRangeException(nameof(library));

        if (!Enum.IsDefined(trigger))
            throw new ArgumentOutOfRangeException(nameof(trigger));

        var source = _sources[library];

        using var activity = CleanarrTelemetry.ActivitySource.StartActivity("cleanarr.automation.run");
        activity?.SetTag("cleanarr.automation.library", LibraryTag(library));
        activity?.SetTag("cleanarr.automation.trigger", TriggerTag(trigger));

        var outcome = await RunCoreAsync(source, trigger, cycleStartUtc, hostStopping)
            .ConfigureAwait(false);

        if (outcome.RunId is { } runId)
            activity?.SetTag("cleanarr.automation.run_id", runId.ToString());

        activity?.SetStatus(outcome.Status == AutomationRunStatus.Failed
            ? ActivityStatusCode.Error
            : ActivityStatusCode.Ok);

        return outcome;
    }

    private async Task<AutomationRunOutcome> RunCoreAsync(
        IAutomationLibrarySource source,
        AutomationRunTrigger trigger,
        DateTimeOffset cycleStartUtc,
        CancellationToken hostStopping)
    {
        // Step 1: the policy. Only DryRun exists as an effective mode in this version.
        var policy = await source
            .GetPolicyAsync(hostStopping)
            .ConfigureAwait(false);

        if (trigger == AutomationRunTrigger.Scheduled && policy.Mode == AutomationMode.Off)
            return AutomationRunOutcome.NotRecorded(AutomationSkipReason.ModeOff);

        const AutomationMode mode = AutomationMode.DryRun;
        var now = _clock.UtcNow;

        var start = new AutomationRunStart
        {
            Library = source.Library,
            Mode = mode,
            Trigger = trigger,
            StartedUtc = now,
            AutomationPolicyVersion = policy.Version,
            MaxItemsPerRun = policy.Limits.MaxItemsPerRun,
            MaxBytesPerRun = policy.Limits.MaxBytesPerRun,
            TargetFreeBytes = policy.TargetFreeBytes,
        };

        // Step 2: global blocks. Volume mode comes before any measurement (D22). Execute-only blocks (master switch,
        // latched runs, unresolved attempts) do not apply to a dry-run.
        if (_volumeMode.IsVolumeModeConfigured)
            return await SkipAsync(start, AutomationSkipReason.VolumeModeConfigured, AutomationText.VolumeModeReason)
                .ConfigureAwait(false);

        var control = await _control
            .GetCurrentAsync(hostStopping)
            .ConfigureAwait(false);

        if (control.Paused)
            return await SkipAsync(start, AutomationSkipReason.KillSwitch)
                .ConfigureAwait(false);

        // Step 3: the persisted cool-down. A last start in the future (the clock moved back) still cools down.
        if (trigger == AutomationRunTrigger.Scheduled)
        {
            var lastStart = await _runs
                .GetLastStartAsync(source.Library, mode, hostStopping)
                .ConfigureAwait(false);

            if (lastStart is { } last && (last > now || now - last < policy.Limits.MinimumGapBetweenRuns))
            {
                LogNotRecorded(source.Library, trigger, AutomationSkipReason.CoolDown);

                return AutomationRunOutcome.NotRecorded(AutomationSkipReason.CoolDown);
            }
        }

        // Step 4: a clean ranking (D9): zero Blocking failures.
        var rankingPolicy = await source
            .GetRankingPolicyAsync(hostStopping)
            .ConfigureAwait(false);

        var ranking = await GetCleanRankingAsync(source, trigger, cycleStartUtc, rankingPolicy, now, hostStopping)
            .ConfigureAwait(false);

        start = start with
        {
            RankingRunId = ranking?.RunId,
            RankingPolicyVersion = rankingPolicy.Version,
        };

        if (ranking is null)
            return await SkipAsync(start, AutomationSkipReason.RankingNotClean)
                .ConfigureAwait(false);

        // Step 5: a dry-run goes ahead under a ranking policy the automation policy was not approved against.
        if (rankingPolicy.Version != policy.ApprovedRankingPolicyVersion)
            start = start with
            {
                Warnings = AutomationRunWarnings.RankingPolicyNotApproved,
            };

        // Step 6: the library's single-path measurement (D16).
        var measurement = await MeasureAsync(source, hostStopping)
            .ConfigureAwait(false);

        if (measurement is null ||
            !IsValid(measurement.FreeBytes, measurement.TotalBytes, measurement.AsOfUtc, rankingPolicy, _clock.UtcNow))
            return await SkipAsync(start, AutomationSkipReason.MeasurementUnavailable)
                .ConfigureAwait(false);

        start = start with
        {
            StartFreeBytes = measurement.FreeBytes,
            StartTotalBytes = measurement.TotalBytes,
            StartMeasuredUtc = measurement.AsOfUtc,
        };

        // Step 7: the target (D15).
        if (policy.TargetFreeBytes is not { } target)
            return await SkipAsync(start, AutomationSkipReason.TargetNotSet)
                .ConfigureAwait(false);

        if (target > rankingPolicy.FreeSpaceBufferBytes)
            return await SkipAsync(start, AutomationSkipReason.TargetAboveBuffer)
                .ConfigureAwait(false);

        if (measurement.FreeBytes >= target)
            return await SkipAsync(start, AutomationSkipReason.TargetAlreadyMet)
                .ConfigureAwait(false);

        if (policy.Limits.MaxBytesPerRun is null)
            return await SkipAsync(start, AutomationSkipReason.ByteLimitNotSet)
                .ConfigureAwait(false);

        // Step 8: the preview, which must be available and agree with the run's own measurement.
        var preview = await source
            .PreviewAsync(ranking.RunId, hostStopping)
            .ConfigureAwait(false);

        if (preview.RunMismatch)
            return await SkipAsync(start,
                    AutomationSkipReason.RecommendationsWithheld,
                    AutomationText.RankingChangedBeforeStartDetail)
                .ConfigureAwait(false);

        if (!preview.IsAvailable)
            return await SkipAsync(start, AutomationSkipReason.RecommendationsWithheld, preview.WithheldReason)
                .ConfigureAwait(false);

        if (preview is not { FreeBytes: { } previewFree, TotalBytes: { } previewTotal, AsOfUtc: { } previewAsOf } ||
            !IsValid(previewFree, previewTotal, previewAsOf, rankingPolicy, _clock.UtcNow))
            return await SkipAsync(start,
                    AutomationSkipReason.MeasurementUnavailable,
                    AutomationText.PreviewMeasurementInvalidDetail)
                .ConfigureAwait(false);

        if (Math.Abs((decimal)previewFree - measurement.FreeBytes) > AutomationConstants.MeasurementAgreementBytes)
            return await SkipAsync(start,
                    AutomationSkipReason.MeasurementUnavailable,
                    AutomationText.MeasurementsDisagreeDetail)
                .ConfigureAwait(false);

        // The higher reading never widens the plan.
        var freeBytes = Math.Max(previewFree, measurement.FreeBytes);

        start = start with
        {
            StartFreeBytes = freeBytes,
        };

        if (freeBytes >= target)
            return await SkipAsync(start, AutomationSkipReason.TargetAlreadyMet)
                .ConfigureAwait(false);

        // Step 9: anti-churn (D18), then the frozen plan, a strict prefix of what is left.
        var candidates = new List<AutomationPreviewItem>();
        var excluded = new List<AutomationPreviewItem>();

        foreach (var item in preview.Items)
            if (item.Key.IsComplete && await IsDeletedBeforeAsync(source, item, hostStopping)
                    .ConfigureAwait(false))
                excluded.Add(item);
            else
                candidates.Add(item);

        var plan = AutomationPlanner.Plan(
            candidates
                .Select(item => new AutomationPlanCandidate<IAutomationPlanKey>(item.Key,
                    item.ExpectedBytes,
                    item.Score))
                .ToList(),
            policy.Limits,
            target,
            freeBytes);

        if (plan.Items.Count == 0)
            return plan.EndReason switch
            {
                AutomationStopReason.TargetProjected => await SkipAsync(start, AutomationSkipReason.TargetAlreadyMet)
                    .ConfigureAwait(false),
                AutomationStopReason.PlanIncomplete => await SkipAsync(start,
                        AutomationSkipReason.NoCandidates,
                        AutomationText.FirstItemIncompleteDetail)
                    .ConfigureAwait(false),
                AutomationStopReason.MaxBytesReached => await SkipAsync(start,
                        AutomationSkipReason.NoCandidates,
                        AutomationText.FirstItemOverByteLimitDetail)
                    .ConfigureAwait(false),
                _ => await SkipAsync(start,
                        AutomationSkipReason.NoCandidates,
                        excluded.Count > 0
                            ? AutomationText.AllAntiChurnDetail
                            : AutomationText.NoRecommendationsDetail)
                    .ConfigureAwait(false),
            };

        // Step 10: the write-ahead Running row, then registration with a stop token linked to host shutdown.
        start = start with
        {
            ItemsPlanned = plan.Items.Count,
        };

        Guid runId;

        try
        {
            runId = await _runs
                .StartRunAsync(start, CancellationToken.None)
                .ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogError("Automation {Library} dry-run could not be started ({ExceptionType}).",
                source.Library,
                ex.GetType().Name);

            throw;
        }

        Count(CleanarrTelemetry.AutomationRunsStarted, start, null);
        CleanarrTelemetry.AutomationExpectedBytes.Record(plan.Items[^1].CumulativeExpectedBytes,
            [new("library", LibraryTag(source.Library)), new("mode", ModeTag(mode))]);

        using var stop = CancellationTokenSource.CreateLinkedTokenSource(hostStopping);
        using var registration = _runControl.Register(source.Library, runId, stop);

        _logger.LogInformation("Automation {Library} dry-run {RunId} started with {ItemCount} planned items.",
            source.Library,
            runId,
            plan.Items.Count);

        var pins = new RunPins(runId, policy.Version, ranking.RunId, rankingPolicy.Version);
        var items = plan.Items
            .Select(planned => (Planned: planned, Item: candidates[planned.Position]))
            .ToList();

        var recorded = 0;
        long projected = freeBytes;

        try
        {
            for (var index = 0; index < excluded.Count; index++)
                await AddItemAsync(runId,
                        source,
                        excluded[index],
                        plan.Items.Count + index,
                        0,
                        AutomationItemOutcome.ExcludedAntiChurn,
                        null,
                        [])
                    .ConfigureAwait(false);

            // Step 11: each planned item, in order.
            var consecutiveRefusals = 0;
            AutomationStopReason? stopReason = null;

            foreach (var (planned, item) in items)
            {
                stopReason = await CheckDryRunItemAsync(source, pins, stop.Token, hostStopping)
                    .ConfigureAwait(false);

                if (stopReason is not null)
                    break;

                var audit = new DeletionAuditContext(source.MediaKind, item.ManagerId, runId, policy.Version)
                {
                    TmdbId = item.TmdbId,
                    TvdbId = item.TvdbId,
                };

                AutomationItemOutcome itemOutcome;
                IReadOnlyList<string> reasons = [];

                try
                {
                    await source
                        .RevalidateAsync(item, audit, stop.Token)
                        .ConfigureAwait(false);

                    itemOutcome = AutomationItemOutcome.WouldDelete;
                }
                catch (DeletionIdentityChangedException)
                {
                    itemOutcome = AutomationItemOutcome.WouldBeIdentityChanged;
                }
                catch (DeletionRefusedException refused)
                {
                    itemOutcome = AutomationItemOutcome.WouldRefuse;
                    reasons = refused.Reasons;
                }
                catch (OperationCanceledException) when (stop.IsCancellationRequested)
                {
                    stopReason = await CheckDryRunItemAsync(source, pins, stop.Token, hostStopping)
                                     .ConfigureAwait(false) ??
                                 _runControl.RequestedStopReason ?? AutomationStopReason.HostStopping;

                    break;
                }

                if (itemOutcome == AutomationItemOutcome.WouldDelete)
                    projected = SaturatingAdd(projected, item.ExpectedBytes);

                await AddItemAsync(runId,
                        source,
                        item,
                        planned.Position,
                        planned.CumulativeExpectedBytes,
                        itemOutcome,
                        itemOutcome == AutomationItemOutcome.WouldDelete
                            ? projected
                            : null,
                        reasons)
                    .ConfigureAwait(false);

                recorded++;

                if (itemOutcome == AutomationItemOutcome.WouldDelete)
                {
                    consecutiveRefusals = 0;

                    if (projected >= target)
                    {
                        stopReason = AutomationStopReason.TargetProjected;

                        break;
                    }
                }
                else if (++consecutiveRefusals >= AutomationConstants.MaxConsecutiveRefusals)
                {
                    stopReason = AutomationStopReason.ConsecutiveRefusals;

                    break;
                }
            }

            // Step 12: the end. Items the run did not reach are NotAttempted. A plan cut at the projected target whose
            // projection fell short (an item was refused) processed every item, so it is exhausted, not projected: a
            // projection that reached the target has already set the stop reason above.
            var reason = stopReason ?? (recorded == items.Count && plan.EndReason != AutomationStopReason.TargetProjected
                ? plan.EndReason
                : AutomationStopReason.PlanExhausted);

            await RecordNotAttemptedAsync(runId, source, items, recorded)
                .ConfigureAwait(false);

            var status = reason is AutomationStopReason.TargetReached or AutomationStopReason.TargetProjected
                or AutomationStopReason.PlanExhausted
                ? AutomationRunStatus.Completed
                : AutomationRunStatus.Stopped;

            await _runs
                .CompleteRunAsync(runId, status, reason, null, projected, _clock.UtcNow, CancellationToken.None)
                .ConfigureAwait(false);

            _logger.LogInformation(
                "Automation {Library} dry-run {RunId} ended {Status} with {StopReason} after {ItemCount} items.",
                source.Library,
                runId,
                status,
                reason,
                recorded);

            Count(status == AutomationRunStatus.Completed
                    ? CleanarrTelemetry.AutomationRunsCompleted
                    : CleanarrTelemetry.AutomationRunsStopped,
                start,
                reason.ToString());

            return new(runId, status, reason, null);
        }
        catch (Exception ex)
        {
            // An unexpected error, including a per-item check that could not read its data: never a pass.
            _logger.LogError("Automation {Library} dry-run {RunId} failed with {ExceptionType}.",
                source.Library,
                runId,
                ex.GetType().Name);

            try
            {
                await RecordNotAttemptedAsync(runId, source, items, recorded)
                    .ConfigureAwait(false);
            }
            catch (Exception recordError)
            {
                _logger.LogWarning("Automation run {RunId} could not record its remaining items ({ExceptionType}).",
                    runId,
                    recordError.GetType().Name);
            }

            try
            {
                await _runs
                    .CompleteRunAsync(runId,
                        AutomationRunStatus.Failed,
                        null,
                        null,
                        null,
                        _clock.UtcNow,
                        CancellationToken.None)
                    .ConfigureAwait(false);
            }
            catch (Exception completeError)
            {
                // The row stays Running; the cool-down still counts it, and the next startup marks it Interrupted.
                _logger.LogError("Automation run {RunId} could not be marked failed ({ExceptionType}).",
                    runId,
                    completeError.GetType().Name);
            }

            Count(CleanarrTelemetry.AutomationRunsFailed, start, ex.GetType().Name);

            return new(runId, AutomationRunStatus.Failed, null, null);
        }
    }

    /// <summary>
    ///     The dry-run per-item check (design 08 section 8.2 step 11.1). It checks host shutdown, the kill switch (a
    ///     fresh read), the automation policy version pin, and the ranking policy version and latest completed ranking
    ///     run pins. It does not check the mode, a master switch or unresolved attempts, none of which blocks a dry-run.
    ///     A read that fails throws, so the run fails; it never passes.
    /// </summary>
    private async Task<AutomationStopReason?> CheckDryRunItemAsync(
        IAutomationLibrarySource source,
        RunPins pins,
        CancellationToken stopToken,
        CancellationToken hostStopping)
    {
        if (hostStopping.IsCancellationRequested)
            return AutomationStopReason.HostStopping;

        // The reads use no token: a stop request must not turn into a failed read.
        var control = await _control
            .GetCurrentAsync(CancellationToken.None)
            .ConfigureAwait(false);

        if (control.Paused)
            return AutomationStopReason.KillSwitch;

        var policy = await source
            .GetPolicyAsync(CancellationToken.None)
            .ConfigureAwait(false);

        if (policy.Version != pins.AutomationPolicyVersion)
            return AutomationStopReason.PolicyChanged;

        var rankingPolicy = await source
            .GetRankingPolicyAsync(CancellationToken.None)
            .ConfigureAwait(false);

        var latest = await source
            .GetLatestCompletedRunAsync(CancellationToken.None)
            .ConfigureAwait(false);

        if (rankingPolicy.Version != pins.RankingPolicyVersion || latest?.RunId != pins.RankingRunId)
            return AutomationStopReason.RankingChanged;

        if (stopToken.IsCancellationRequested)
            return _runControl.RequestedStopReason ?? AutomationStopReason.HostStopping;

        return null;
    }

    private static async Task<RankingRunRecord?> GetCleanRankingAsync(
        IAutomationLibrarySource source,
        AutomationRunTrigger trigger,
        DateTimeOffset cycleStartUtc,
        AutomationRankingPolicy rankingPolicy,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        if (trigger == AutomationRunTrigger.Scheduled)
        {
            var latest = await source
                .GetLatestRunAsync(cancellationToken)
                .ConfigureAwait(false);

            return latest is { Status: RankingRunStatus.Completed } &&
                   latest.StartedUtc >= cycleStartUtc &&
                   !HasBlockingFailure(latest)
                ? latest
                : null;
        }

        var completed = await source
            .GetLatestCompletedRunAsync(cancellationToken)
            .ConfigureAwait(false);

        if (completed is null || HasBlockingFailure(completed))
            return null;

        var completedUtc = completed.CompletedUtc ?? completed.StartedUtc;

        return completedUtc <= now && now - completedUtc <= rankingPolicy.DataFreshnessThreshold
            ? completed
            : null;
    }

    private static bool HasBlockingFailure(RankingRunRecord run) =>
        run.Failures.Any(failure => failure.Severity != SourceFailureSeverity.Informational);

    private async Task<StorageMeasurement?> MeasureAsync(
        IAutomationLibrarySource source,
        CancellationToken cancellationToken)
    {
        try
        {
            return await source
                .MeasureAsync(cancellationToken)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            // Measurement exceptions can carry the configured path, so only the type is logged.
            _logger.LogWarning("Automation {Library} could not measure storage ({ExceptionType}).",
                source.Library,
                ex.GetType().Name);

            return null;
        }
    }

    /// <summary>The D16 check: present, not future-dated, fresh, and free bytes no greater than total bytes.</summary>
    private static bool IsValid(
        long freeBytes,
        long totalBytes,
        DateTimeOffset asOfUtc,
        AutomationRankingPolicy policy,
        DateTimeOffset now) =>
        freeBytes >= 0 &&
        totalBytes >= 0 &&
        freeBytes <= totalBytes &&
        asOfUtc <= now &&
        now - asOfUtc <= policy.StorageMeasurementFreshnessThreshold;

    private Task<bool> IsDeletedBeforeAsync(
        IAutomationLibrarySource source,
        AutomationPreviewItem item,
        CancellationToken cancellationToken) =>
        _audits.HasDeletedIdentityAsync(source.MediaKind, item.TmdbId, item.TvdbId, cancellationToken);

    private async Task<AutomationRunOutcome> SkipAsync(
        AutomationRunStart start,
        AutomationSkipReason reason,
        string? detail = null)
    {
        var runId = await _runs
            .RecordSkippedAsync(start, reason, detail, CancellationToken.None)
            .ConfigureAwait(false);

        _logger.LogInformation("Automation {Library} {Trigger} run {RunId} skipped: {SkipReason}.",
            start.Library,
            start.Trigger,
            runId,
            reason);

        Count(CleanarrTelemetry.AutomationRunsSkipped, start, reason.ToString());

        return new(runId, AutomationRunStatus.Skipped, null, reason);
    }

    private void LogNotRecorded(AutomationLibrary library, AutomationRunTrigger trigger, AutomationSkipReason reason) =>
        _logger.LogDebug("Automation {Library} {Trigger} run not started: {SkipReason}.", library, trigger, reason);

    private Task AddItemAsync(
        Guid runId,
        IAutomationLibrarySource source,
        AutomationPreviewItem item,
        int position,
        long cumulativeExpectedBytes,
        AutomationItemOutcome outcome,
        long? projectedFreeBytesAfter,
        IReadOnlyList<string> reasons)
    {
        CleanarrTelemetry.AutomationItems.Add(1,
            [
                new("library", LibraryTag(source.Library)),
                new("mode", ModeTag(AutomationMode.DryRun)),
                new("outcome", outcome.ToString()),
            ]);

        return _runs.AddItemAsync(runId,
            new()
            {
                Position = position,
                MediaKind = source.MediaKind,
                ManagerId = item.ManagerId,
                TmdbId = item.TmdbId,
                TvdbId = item.TvdbId,
                Title = item.Title,
                ExpectedBytes = item.ExpectedBytes,
                CumulativeExpectedBytes = cumulativeExpectedBytes,
                RankingScore = item.Score,
                Outcome = outcome,
                ProjectedFreeBytesAfter = projectedFreeBytesAfter,
                RecordedUtc = _clock.UtcNow,
                Reasons = reasons,
            },
            CancellationToken.None);
    }

    private async Task RecordNotAttemptedAsync(
        Guid runId,
        IAutomationLibrarySource source,
        IReadOnlyList<(AutomationPlanItem<IAutomationPlanKey> Planned, AutomationPreviewItem Item)> items,
        int recorded)
    {
        foreach (var (planned, item) in items.Skip(recorded))
            await AddItemAsync(runId,
                    source,
                    item,
                    planned.Position,
                    planned.CumulativeExpectedBytes,
                    AutomationItemOutcome.NotAttempted,
                    null,
                    [])
                .ConfigureAwait(false);
    }

    private static void Count(Counter<long> counter, AutomationRunStart start, string? reason) =>
        counter.Add(1,
            [
                new("library", LibraryTag(start.Library)),
                new("mode", ModeTag(start.Mode)),
                new("trigger", TriggerTag(start.Trigger)),
                new("reason", reason ?? "none"),
            ]);

    private static string LibraryTag(AutomationLibrary library) =>
        library == AutomationLibrary.Movies
            ? "movies"
            : "television";

    private static string ModeTag(AutomationMode mode) =>
        mode == AutomationMode.DryRun
            ? "dry-run"
            : mode.ToString().ToLowerInvariant();

    private static string TriggerTag(AutomationRunTrigger trigger) =>
        trigger == AutomationRunTrigger.Scheduled
            ? "scheduled"
            : "manual";

    private static long SaturatingAdd(long left, long right)
    {
        var sum = unchecked(left + right);

        return sum < 0
            ? long.MaxValue
            : sum;
    }

    private sealed record RunPins(
        Guid RunId,
        int AutomationPolicyVersion,
        Guid RankingRunId,
        int RankingPolicyVersion);
}
