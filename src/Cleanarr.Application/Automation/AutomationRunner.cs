namespace Cleanarr.Application.Automation;

/// <summary>
///     Runs one library's automation (design 08 section 8). The effective mode is
///     <see cref="AutomationMode.Execute" /> only for a scheduled run of a library whose policy is Execute; every other
///     run is a dry-run.
///     <para>
///         A dry-run sends each planned item through the library's shared revalidator, exactly as a manual deletion
///         would, and records what would have happened. It never calls an <see cref="IAutomationExecutor" />, never
///         creates a lease and never enters <see cref="DeletionAuditor" />, so it sends nothing, writes no audit entry
///         and takes no deletion lock.
///     </para>
///     <para>
///         An execute run also needs the master switch, no unacknowledged latched run and no unresolved deletion
///         attempt. It creates one <see cref="AutomationRunLease" /> and sends each item through the library's
///         executor, which runs the same revalidator and <see cref="DeletionAuditor" /> as a manual delete with the
///         lease in the session gate's slot. Each attempt is classified on whether its DELETE was sent before anything
///         else (section 8.2 step 11.3), and free space is measured again after each deletion.
///     </para>
///     <para>
///         The caller runs it inside the ranking scheduler's lock, in its own scope. Missing, stale or invalid data
///         skips the run or stops it; it never widens what the run looks at.
///     </para>
/// </summary>
internal sealed class AutomationRunner
{
    private readonly IDeletionAuditStore _audits;
    private readonly IClock _clock;
    private readonly IAutomationControlStore _control;
    private readonly IReadOnlyDictionary<AutomationLibrary, IAutomationExecutor> _executors;
    private readonly ILogger<AutomationRunner> _logger;
    private readonly IAutomationMasterSwitch _masterSwitch;
    private readonly IDeletionReviewService _reviews;
    private readonly IAutomationRunControl _runControl;
    private readonly IAutomationRunStore _runs;
    private readonly IReadOnlyDictionary<AutomationLibrary, IAutomationLibrarySource> _sources;
    private readonly IVolumeModeIndicator _volumeMode;

    public AutomationRunner(
        IEnumerable<IAutomationLibrarySource> sources,
        IEnumerable<IAutomationExecutor> executors,
        IAutomationRunStore runs,
        IAutomationControlStore control,
        IAutomationRunControl runControl,
        IDeletionAuditStore audits,
        IDeletionReviewService reviews,
        IAutomationMasterSwitch masterSwitch,
        IVolumeModeIndicator volumeMode,
        IClock clock,
        ILogger<AutomationRunner> logger)
    {
        _sources = sources.ToDictionary(source => source.Library);
        _executors = executors.ToDictionary(executor => executor.Library);
        _runs = runs;
        _control = control;
        _runControl = runControl;
        _audits = audits;
        _reviews = reviews;
        _masterSwitch = masterSwitch;
        _volumeMode = volumeMode;
        _clock = clock;
        _logger = logger;
    }

    /// <summary>
    ///     Waits between free-space readings after a deletion (design 08 section 12.2). Tests replace it so the settle
    ///     schedule takes no real time.
    /// </summary>
    internal Func<TimeSpan, CancellationToken, Task> Delay { get; init; } = Task.Delay;

    /// <summary>
    ///     Runs automation for <paramref name="library" />. <paramref name="cycleStartUtc" /> is when the scheduler
    ///     cycle began; a scheduled run needs a clean ranking that started at or after it.
    ///     <paramref name="hostStopping" /> stops the run as <see cref="AutomationStopReason.HostStopping" />.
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

        // A run whose final write failed is still Running in the store: not a success either.
        activity?.SetStatus(outcome.Status is AutomationRunStatus.Failed or AutomationRunStatus.Running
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
        // Step 1: the policy and the effective mode. A manual trigger is always a dry-run.
        var policy = await source
            .GetPolicyAsync(hostStopping)
            .ConfigureAwait(false);

        if (trigger == AutomationRunTrigger.Scheduled && policy.Mode == AutomationMode.Off)
            return AutomationRunOutcome.NotRecorded(AutomationSkipReason.ModeOff);

        var mode = trigger == AutomationRunTrigger.Scheduled && policy.Mode == AutomationMode.Execute
            ? AutomationMode.Execute
            : AutomationMode.DryRun;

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

        // Step 2: global blocks. Volume mode comes before any measurement (D22).
        if (_volumeMode.IsVolumeModeConfigured)
            return await SkipAsync(start, AutomationSkipReason.VolumeModeConfigured, AutomationText.VolumeModeReason)
                .ConfigureAwait(false);

        var control = await _control
            .GetCurrentAsync(hostStopping)
            .ConfigureAwait(false);

        if (control.Paused)
            return await SkipAsync(start, AutomationSkipReason.KillSwitch)
                .ConfigureAwait(false);

        // Execute-only blocks. None of them blocks a dry-run, which sends nothing.
        if (mode == AutomationMode.Execute)
        {
            if (!_masterSwitch.AllowExecution)
                return await SkipAsync(start,
                        AutomationSkipReason.MasterSwitchOff,
                        AutomationText.MasterSwitchOffReason)
                    .ConfigureAwait(false);

            // Runs are serialized by the scheduler lock, so a Running row here belongs to no active run.
            var latched = await _runs
                .GetUnacknowledgedBlockingRunsAsync(source.Library, hostStopping)
                .ConfigureAwait(false);

            if (latched.Count > 0)
                return await SkipAsync(start, AutomationSkipReason.LatchedStop)
                    .ConfigureAwait(false);

            var unresolved = await _reviews
                .GetUnresolvedAsync(source.Library, hostStopping)
                .ConfigureAwait(false);

            if (unresolved.Count > 0)
                return await SkipAsync(start, AutomationSkipReason.UnresolvedAttempt)
                    .ConfigureAwait(false);
        }

        // Step 3: the persisted cool-down, per effective mode. A last start in the future still cools down.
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

        // Step 5: execution needs the automation policy approved against the current ranking policy (O4). A dry-run
        // goes ahead with a warning, so the admin can see what the new scoring would do before approving it.
        if (rankingPolicy.Version != policy.ApprovedRankingPolicyVersion)
        {
            if (mode == AutomationMode.Execute)
                return await SkipAsync(start, AutomationSkipReason.RankingPolicyNotApproved)
                    .ConfigureAwait(false);

            start = start with
            {
                Warnings = AutomationRunWarnings.RankingPolicyNotApproved,
            };
        }

        // Step 6: the library's single-path measurement (D16).
        var measurement = await MeasureAsync(source, hostStopping)
            .ConfigureAwait(false);

        if (measurement is null || !IsValid(measurement, rankingPolicy, _clock.UtcNow))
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

        // Step 10: registration with a stop token linked to host shutdown, then the write-ahead Running row. The run is
        // registered first, under the ID its row will carry, so no reader outside the scheduler lock ever sees its
        // Running row without it being the run in progress (an acknowledgement then would pre-clear its latch).
        var runId = Guid.NewGuid();

        start = start with
        {
            Id = runId,
            ItemsPlanned = plan.Items.Count,
        };

        using var stop = CancellationTokenSource.CreateLinkedTokenSource(hostStopping);
        using var registration = _runControl.Register(source.Library, runId, stop);

        try
        {
            var saved = await _runs
                .StartRunAsync(start, CancellationToken.None)
                .ConfigureAwait(false);

            if (saved != runId)
                throw new InvalidOperationException("The run store did not keep the run's ID.");
        }
        catch (Exception ex)
        {
            _logger.LogError("Automation {Library} {Mode} run could not be started ({ExceptionType}).",
                source.Library,
                ModeTag(mode),
                ex.GetType().Name);

            throw;
        }

        Count(CleanarrTelemetry.AutomationRunsStarted, start, null);
        CleanarrTelemetry.AutomationExpectedBytes.Record(plan.Items[^1].CumulativeExpectedBytes,
            [new("library", LibraryTag(source.Library)), new("mode", ModeTag(mode))]);

        _logger.LogInformation("Automation {Library} {Mode} run {RunId} started with {ItemCount} planned items.",
            source.Library,
            ModeTag(mode),
            runId,
            plan.Items.Count);

        var pins = new RunPins(runId, policy.Version, ranking.RunId, rankingPolicy.Version);
        var context = new RunContext(runId, source, mode, target, rankingPolicy);
        var items = plan.Items
            .Select(planned => (Planned: planned, Item: candidates[planned.Position]))
            .ToList();

        var progress = new RunProgress(freeBytes);
        AutomationStopReason reason;
        AutomationRunStatus status;
        long? endFreeBytes;

        try
        {
            for (var index = 0; index < excluded.Count; index++)
                await AddItemAsync(context,
                        excluded[index],
                        plan.Items.Count + index,
                        0,
                        AutomationItemOutcome.ExcludedAntiChurn)
                    .ConfigureAwait(false);

            // Step 11: each planned item, in order.
            var stopReason = mode == AutomationMode.Execute
                ? await ExecuteItemsAsync(context,
                        pins,
                        policy.Limits,
                        items,
                        progress,
                        stop,
                        hostStopping)
                    .ConfigureAwait(false)
                : await DryRunItemsAsync(context, pins, items, progress, stop, hostStopping)
                    .ConfigureAwait(false);

            // Step 12: the end. Items the run did not reach are NotAttempted. A plan cut at the projected target whose
            // target was not reached (an item was refused, or less space appeared) processed every item, so it is
            // exhausted: a target that was reached has already set the stop reason.
            reason = stopReason ?? (progress.Recorded == items.Count &&
                                        plan.EndReason != AutomationStopReason.TargetProjected
                ? plan.EndReason
                : AutomationStopReason.PlanExhausted);

            await RecordNotAttemptedAsync(context, items, progress.Recorded)
                .ConfigureAwait(false);

            status = reason is AutomationStopReason.TargetReached or AutomationStopReason.TargetProjected
                or AutomationStopReason.PlanExhausted
                ? AutomationRunStatus.Completed
                : AutomationRunStatus.Stopped;

            // A dry-run stores its projection; an execute run a final measurement, or null when that fails.
            endFreeBytes = mode == AutomationMode.Execute
                ? await MeasureEndAsync(source, rankingPolicy)
                    .ConfigureAwait(false)
                : progress.FreeBytes;
        }
        catch (Exception ex)
        {
            // An unexpected error, including a check that could not read its data: never a pass. An execute run that
            // fails latches its library until an admin acknowledges it (D17).
            _logger.LogError("Automation {Library} {Mode} run {RunId} failed with {ExceptionType}.",
                source.Library,
                ModeTag(mode),
                runId,
                ex.GetType().Name);

            try
            {
                // An attempt the executor returned keeps its real outcome and audit link.
                if (progress.Attempt is not null)
                    await RecordAttemptAsync(context, progress, null)
                        .ConfigureAwait(false);

                await RecordNotAttemptedAsync(context, items, progress.Recorded)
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
                // The row stays Running. The cool-down still counts it, an execute run left Running still latches,
                // and the next startup marks it Interrupted.
                _logger.LogError("Automation run {RunId} could not be marked failed ({ExceptionType}).",
                    runId,
                    completeError.GetType().Name);
            }

            Count(CleanarrTelemetry.AutomationRunsFailed, start, ex.GetType().Name);

            return new(runId, AutomationRunStatus.Failed, null, null);
        }

        // The end is written on its own, so a failed final write keeps the run's real stop reason out of the failure
        // path. The row then stays Running: the cool-down counts it, an execute run left Running latches until it is
        // acknowledged, and the next startup marks it Interrupted.
        try
        {
            await _runs
                .CompleteRunAsync(runId, status, reason, null, endFreeBytes, _clock.UtcNow, CancellationToken.None)
                .ConfigureAwait(false);
        }
        catch (Exception completeError)
        {
            _logger.LogError("Automation run {RunId} ({StopReason}) could not record its end ({ExceptionType}).",
                runId,
                reason,
                completeError.GetType().Name);

            Count(CleanarrTelemetry.AutomationRunsFailed, start, completeError.GetType().Name);

            return new(runId, AutomationRunStatus.Running, reason, null);
        }

        _logger.LogInformation(
            "Automation {Library} {Mode} run {RunId} ended {Status} with {StopReason} after {ItemCount} items.",
            source.Library,
            ModeTag(mode),
            runId,
            status,
            reason,
            progress.Recorded);

        Count(status == AutomationRunStatus.Completed
                ? CleanarrTelemetry.AutomationRunsCompleted
                : CleanarrTelemetry.AutomationRunsStopped,
            start,
            reason.ToString());

        return new(runId, status, reason, null);
    }

    /// <summary>The dry-run loop (section 8.2 steps 11.1, 11.2 and 11.4). It sends nothing.</summary>
    private async Task<AutomationStopReason?> DryRunItemsAsync(
        RunContext context,
        RunPins pins,
        IReadOnlyList<(AutomationPlanItem<IAutomationPlanKey> Planned, AutomationPreviewItem Item)> items,
        RunProgress progress,
        CancellationTokenSource stop,
        CancellationToken hostStopping)
    {
        var consecutiveRefusals = 0;

        foreach (var (planned, item) in items)
        {
            var stopReason = await CheckDryRunItemAsync(context.Source, pins, stop.Token, hostStopping)
                .ConfigureAwait(false);

            if (stopReason is not null)
                return stopReason;

            var audit = new DeletionAuditContext(context.Source.MediaKind,
                item.ManagerId,
                context.RunId,
                pins.AutomationPolicyVersion)
            {
                TmdbId = item.TmdbId,
                TvdbId = item.TvdbId,
            };

            AutomationItemOutcome itemOutcome;
            IReadOnlyList<string> reasons = [];

            try
            {
                await context
                    .Source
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
                return await CheckDryRunItemAsync(context.Source, pins, stop.Token, hostStopping)
                           .ConfigureAwait(false) ??
                       _runControl.RequestedStopReason ?? AutomationStopReason.HostStopping;
            }

            if (itemOutcome == AutomationItemOutcome.WouldDelete)
                progress.FreeBytes = SaturatingAdd(progress.FreeBytes, item.ExpectedBytes);

            await AddItemAsync(context,
                    item,
                    planned.Position,
                    planned.CumulativeExpectedBytes,
                    itemOutcome,
                    projectedFreeBytesAfter: itemOutcome == AutomationItemOutcome.WouldDelete
                        ? progress.FreeBytes
                        : null,
                    reasons: reasons)
                .ConfigureAwait(false);

            progress.Recorded++;

            if (itemOutcome == AutomationItemOutcome.WouldDelete)
            {
                consecutiveRefusals = 0;

                if (progress.FreeBytes >= context.Target)
                    return AutomationStopReason.TargetProjected;
            }
            else if (++consecutiveRefusals >= AutomationConstants.MaxConsecutiveRefusals)
            {
                return AutomationStopReason.ConsecutiveRefusals;
            }
        }

        return null;
    }

    /// <summary>
    ///     The execute loop (section 8.2 steps 11.1, 11.3 and 11.4). Every attempt goes through the library's executor,
    ///     so through the shared revalidator and <see cref="DeletionAuditor" />, with the run's lease in the gate slot.
    ///     Each result is classified on whether its DELETE was sent first, and only then on its error type. An attempt
    ///     the executor returned is held in <see cref="RunProgress.Attempt" /> until its item is recorded, so a failure
    ///     in between still records it with its real outcome, never as not attempted.
    /// </summary>
    private async Task<AutomationStopReason?> ExecuteItemsAsync(
        RunContext context,
        RunPins pins,
        AutomationLimits limits,
        IReadOnlyList<(AutomationPlanItem<IAutomationPlanKey> Planned, AutomationPreviewItem Item)> items,
        RunProgress progress,
        CancellationTokenSource stop,
        CancellationToken hostStopping)
    {
        var executor = _executors[context.Source.Library];

        var lease = new AutomationRunLease(context.RunId,
            context.Source,
            pins.AutomationPolicyVersion,
            pins.RankingRunId,
            pins.RankingPolicyVersion,
            limits,
            stop.Token,
            hostStopping,
            _control,
            _masterSwitch,
            _reviews,
            _audits,
            _runControl);

        var consecutiveRefusals = 0;

        foreach (var (planned, item) in items)
        {
            // Step 11.1: the lease's checks before revalidation. No attempt, so no audit entry.
            var check = await lease
                .CheckItemAsync(item)
                .ConfigureAwait(false);

            if (check is { Scope: AutomationLeaseRefusalScope.Run })
                return check.StopReason ?? throw new AutomationLeaseUnavailableException();

            if (check is { Scope: AutomationLeaseRefusalScope.Item })
            {
                // Anti-churn: neither adds to nor resets the refusal count.
                await AddItemAsync(context,
                        item,
                        planned.Position,
                        planned.CumulativeExpectedBytes,
                        AutomationItemOutcome.ExcludedAntiChurn)
                    .ConfigureAwait(false);

                progress.Recorded++;

                continue;
            }

            // A fresh reading just before the attempt, from the provider that measures after it, so the gain is judged
            // against the volume as it is now: space that other activity freed or used since the last reading is not
            // credited to, or charged against, this deletion.
            var before = await MeasureAsync(context.Source, CancellationToken.None)
                .ConfigureAwait(false);

            if (before is null || !IsValid(before, context.RankingPolicy, _clock.UtcNow))
                return AutomationStopReason.MeasurementUnavailable;

            if (before.FreeBytes >= context.Target)
                return AutomationStopReason.TargetReached;

            // Step 11.3: the attempt. It is audited by the auditor and returned, never thrown.
            var result = await executor
                .DeleteAsync(item, lease)
                .ConfigureAwait(false);

            var leaseRefusal = lease.TakeLastRefusal();
            var outcome = Classify(result);

            progress.Attempt = new(planned, item, outcome, result.AuditId);

            if (outcome == AutomationItemOutcome.Deleted)
            {
                // The settle waits are not cut short by a stop request: they send nothing, and a run must not end
                // without judging whether its deletion freed space (section 12.2).
                var (freeAfter, settleStop) = await SettleAsync(context,
                        item.ExpectedBytes,
                        before.FreeBytes,
                        hostStopping)
                    .ConfigureAwait(false);

                await RecordAttemptAsync(context, progress, freeAfter)
                    .ConfigureAwait(false);

                consecutiveRefusals = 0;

                if (settleStop is { } settled)
                    return settled;

                continue;
            }

            await RecordAttemptAsync(context, progress, null)
                .ConfigureAwait(false);

            // The DELETE was sent and failed, timed out or was interrupted: its outcome is unknown, whatever the
            // exception type, and even if a stop was requested meanwhile. This latches, and the entry blocks the
            // library.
            if (result.DeleteRequestSent)
            {
                LogAttemptError(context, result);

                return AutomationStopReason.DeleteFailed;
            }

            switch (result.Error)
            {
                case DeletionAuditUnavailableException:
                    return AutomationStopReason.AuditUnavailable;

                // Before its base type: another attempt holds the target. Not a veto, and not counted.
                case DeletionTargetBusyException:
                    continue;

                case DeletionRefusedException:
                    if (leaseRefusal is { Scope: AutomationLeaseRefusalScope.Run })
                        return leaseRefusal.StopReason ?? throw new AutomationLeaseUnavailableException();

                    // Anti-churn in the gate slot: neither adds to nor resets the refusal count.
                    if (leaseRefusal is { Scope: AutomationLeaseRefusalScope.Item })
                        continue;

                    // Revalidation vetoed the item.
                    if (++consecutiveRefusals >= AutomationConstants.MaxConsecutiveRefusals)
                        return AutomationStopReason.ConsecutiveRefusals;

                    continue;

                case DeletionIdentityChangedException:
                    if (++consecutiveRefusals >= AutomationConstants.MaxConsecutiveRefusals)
                        return AutomationStopReason.ConsecutiveRefusals;

                    continue;

                case OperationCanceledException when stop.IsCancellationRequested:
                    // Cancelled during the lock wait or revalidation: audited Failed(Cancelled), nothing sent.
                    return await StopCauseAsync(context.Source, pins, hostStopping)
                        .ConfigureAwait(false);

                default:
                    // A source read failed during revalidation (Radarr or Sonarr unreachable, a client timeout).
                    // Nothing was sent and the entry is not unresolved, so this does not latch.
                    LogAttemptError(context, result);

                    return AutomationStopReason.RevalidationFailed;
            }
        }

        return null;
    }

    /// <summary>
    ///     The item outcome for an attempt: on whether its DELETE was sent first, then on its error type.
    /// </summary>
    private static AutomationItemOutcome Classify(AutomatedAttemptResult result) =>
        result switch
        {
            { Error: null } => AutomationItemOutcome.Deleted,
            { DeleteRequestSent: true } => AutomationItemOutcome.Failed,
            { Error: DeletionTargetBusyException } => AutomationItemOutcome.Busy,
            { Error: DeletionRefusedException } => AutomationItemOutcome.Refused,
            { Error: DeletionIdentityChangedException } => AutomationItemOutcome.IdentityChanged,
            _ => AutomationItemOutcome.Failed,
        };

    /// <summary>Records the attempt the executor returned, then forgets it.</summary>
    private async Task RecordAttemptAsync(RunContext context, RunProgress progress, long? freeBytesAfter)
    {
        var attempt = progress.Attempt ?? throw new InvalidOperationException("No attempt to record.");

        await AddItemAsync(context,
                attempt.Item,
                attempt.Planned.Position,
                attempt.Planned.CumulativeExpectedBytes,
                attempt.Outcome,
                attempt.AuditId,
                freeBytesAfter)
            .ConfigureAwait(false);

        progress.Attempt = null;
        progress.Recorded++;
    }

    /// <summary>
    ///     Measures again on <see cref="AutomationConstants.ReclaimSettleDelays" />, counted from the DELETE's
    ///     completion, until a reading shows enough reclaimed space (section 12.2). Returns the last reading and, when
    ///     the run must stop, why: the target reached, no space reclaimed after the whole schedule, or a reading that
    ///     failed. Only host shutdown cuts a wait short, and then the space is treated as not reclaimed, which latches:
    ///     a run never ends without knowing that its deletion freed space.
    /// </summary>
    private async Task<(long? FreeAfter, AutomationStopReason? Stop)> SettleAsync(
        RunContext context,
        long expectedBytes,
        long freeBefore,
        CancellationToken hostStopping)
    {
        long? last = null;
        var waited = TimeSpan.Zero;

        foreach (var delay in AutomationConstants.ReclaimSettleDelays)
        {
            if (delay > waited)
            {
                try
                {
                    await Delay(delay - waited, hostStopping)
                        .ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (hostStopping.IsCancellationRequested)
                {
                    return (last, AutomationStopReason.SpaceNotReclaimed);
                }

                waited = delay;
            }

            // No token: a stop request must not turn into a failed reading.
            var reading = await MeasureAsync(context.Source, CancellationToken.None)
                .ConfigureAwait(false);

            if (reading is null || !IsValid(reading, context.RankingPolicy, _clock.UtcNow))
                return (null, AutomationStopReason.MeasurementUnavailable);

            last = reading.FreeBytes;

            var judged = AutomationStopRules.AfterDeletion(expectedBytes,
                freeBefore,
                reading.FreeBytes,
                context.Target);

            if (judged != AutomationStopReason.SpaceNotReclaimed)
                return (last, judged);
        }

        return (last, AutomationStopReason.SpaceNotReclaimed);
    }

    /// <summary>
    ///     Why a stop token was cancelled: persisted state first (a pause, a policy save, a new ranking), then the
    ///     reason given to <see cref="IAutomationRunControl.RequestStop" />, then host shutdown.
    /// </summary>
    private async Task<AutomationStopReason> StopCauseAsync(
        IAutomationLibrarySource source,
        RunPins pins,
        CancellationToken hostStopping)
    {
        if (hostStopping.IsCancellationRequested)
            return AutomationStopReason.HostStopping;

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

        return _runControl.RequestedStopReason ?? AutomationStopReason.HostStopping;
    }

    /// <summary>
    ///     The dry-run per-item check (design 08 section 8.2 step 11.1). It checks host shutdown, the kill switch (a
    ///     fresh read), the automation policy version pin, and the ranking policy version and latest completed ranking
    ///     run pins. It does not check the mode, a master switch or unresolved attempts, none of which blocks a
    ///     dry-run. A read that fails throws, so the run fails; it never passes.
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

    /// <summary>The execute run's final measurement, or null when it fails or is invalid.</summary>
    private async Task<long?> MeasureEndAsync(IAutomationLibrarySource source, AutomationRankingPolicy rankingPolicy)
    {
        var reading = await MeasureAsync(source, CancellationToken.None)
            .ConfigureAwait(false);

        return reading is not null && IsValid(reading, rankingPolicy, _clock.UtcNow)
            ? reading.FreeBytes
            : null;
    }

    private static bool IsValid(StorageMeasurement measurement, AutomationRankingPolicy policy, DateTimeOffset now) =>
        IsValid(measurement.FreeBytes, measurement.TotalBytes, measurement.AsOfUtc, policy, now);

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

        _logger.LogInformation("Automation {Library} {Mode} {Trigger} run {RunId} skipped: {SkipReason}.",
            start.Library,
            ModeTag(start.Mode),
            start.Trigger,
            runId,
            reason);

        Count(CleanarrTelemetry.AutomationRunsSkipped, start, reason.ToString());

        return new(runId, AutomationRunStatus.Skipped, null, reason);
    }

    private void LogNotRecorded(AutomationLibrary library, AutomationRunTrigger trigger, AutomationSkipReason reason) =>
        _logger.LogDebug("Automation {Library} {Trigger} run not started: {SkipReason}.", library, trigger, reason);

    private void LogAttemptError(RunContext context, AutomatedAttemptResult result) =>
        _logger.LogWarning(
            "Automation {Library} run {RunId} attempt {AuditId} stopped with {ExceptionType}; DELETE sent: {Sent}.",
            context.Source.Library,
            context.RunId,
            result.AuditId,
            result.Error?.GetType().Name,
            result.DeleteRequestSent);

    private Task AddItemAsync(
        RunContext context,
        AutomationPreviewItem item,
        int position,
        long cumulativeExpectedBytes,
        AutomationItemOutcome outcome,
        Guid? auditId = null,
        long? freeBytesAfter = null,
        long? projectedFreeBytesAfter = null,
        IReadOnlyList<string>? reasons = null)
    {
        CleanarrTelemetry.AutomationItems.Add(1,
            [
                new("library", LibraryTag(context.Source.Library)),
                new("mode", ModeTag(context.Mode)),
                new("outcome", outcome.ToString()),
            ]);

        // Recorded with no token: a stop request must never leave an attempt unrecorded.
        return _runs.AddItemAsync(context.RunId,
            new()
            {
                Position = position,
                MediaKind = context.Source.MediaKind,
                ManagerId = item.ManagerId,
                TmdbId = item.TmdbId,
                TvdbId = item.TvdbId,
                Title = item.Title,
                ExpectedBytes = item.ExpectedBytes,
                CumulativeExpectedBytes = cumulativeExpectedBytes,
                RankingScore = item.Score,
                Outcome = outcome,
                DeletionAuditId = auditId,
                FreeBytesAfter = freeBytesAfter,
                ProjectedFreeBytesAfter = projectedFreeBytesAfter,
                RecordedUtc = _clock.UtcNow,
                Reasons = reasons ?? [],
            },
            CancellationToken.None);
    }

    private async Task RecordNotAttemptedAsync(
        RunContext context,
        IReadOnlyList<(AutomationPlanItem<IAutomationPlanKey> Planned, AutomationPreviewItem Item)> items,
        int recorded)
    {
        foreach (var (planned, item) in items.Skip(recorded))
            await AddItemAsync(context,
                    item,
                    planned.Position,
                    planned.CumulativeExpectedBytes,
                    AutomationItemOutcome.NotAttempted)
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

    private sealed record RunContext(
        Guid RunId,
        IAutomationLibrarySource Source,
        AutomationMode Mode,
        long Target,
        AutomationRankingPolicy RankingPolicy);

    /// <summary>
    ///     How far a run got: items recorded in plan order, the free bytes (projected, in a dry-run), and an execute
    ///     attempt the executor returned that is not recorded yet.
    /// </summary>
    private sealed class RunProgress(long freeBytes)
    {
        public int Recorded { get; set; }

        public PendingAttempt? Attempt { get; set; }

        public long FreeBytes { get; set; } = freeBytes;
    }

    /// <summary>An execute attempt the executor returned, with the item outcome and audit entry to record.</summary>
    private sealed record PendingAttempt(
        AutomationPlanItem<IAutomationPlanKey> Planned,
        AutomationPreviewItem Item,
        AutomationItemOutcome Outcome,
        Guid AuditId);

    /// <summary>A lease check that could not read its data. The run fails, which latches an execute run.</summary>
    private sealed class AutomationLeaseUnavailableException()
        : InvalidOperationException("Automation could not check whether the run may continue.");
}
