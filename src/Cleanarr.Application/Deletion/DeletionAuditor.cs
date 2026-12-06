using System.Text.Json;

namespace Cleanarr.Application.Deletion;

/// <summary>
///     Runs one deletion attempt, explicitly confirmed or automated under a lease, so that it leaves exactly one audit
///     entry.
///     <para>
///         A DELETE request is never sent without an audit record. Once revalidation passes, a pending entry is
///         saved first; if that write fails the deletion is blocked with
///         <see cref="DeletionAuditUnavailableException" />. After the request is sent its outcome is recorded, and if
///         that final write fails the entry stays pending, marking the media as possibly deleted rather than claiming
///         either result.
///     </para>
///     <para>
///         Attempts that stop before the DELETE (refused, identity changed, or failed) are recorded best-effort.
///         Their original exception always propagates, and a failed audit write is logged rather than allowed to mask
///         it. Nothing was deleted on those paths, so a lost entry cannot hide a deletion, and no audit failure can
///         turn into permission to delete.
///     </para>
///     <para>
///         Each attempt holds its target's <see cref="DeletionTargetLocks" /> lock from before revalidation until its
///         final audit write, so attempts on one target run one at a time and the later one revalidates against what
///         the earlier one left. An attempt that cannot get the lock in time is refused with
///         <see cref="DeletionTargetBusyException" /> and nothing is sent. From just before the pending entry until
///         the final audit write the attempt is registered in <see cref="ILiveDeletionAttempts" />.
///     </para>
///     <para>
///         <see cref="ExecuteStepsAsync" /> runs a multi-step season attempt (design 06 sections 11.3 and 12) on the
///         same core: the same lock, session gate, live registration and stopped-attempt audit, with a write-ahead
///         that records every step as Planned and a conditional write before and after each step.
///     </para>
///     <para>
///         A movie or whole-series attempt may carry a <see cref="SeerrClearFollowUp" /> (design 09 section 9). Once its
///         <c>Deleted</c> outcome is written, and only then, still inside the target lock, the auditor clears the item's
///         Seerr media record as an audited follow-up step: a Planned row, read-only resolution, Planned to Sent, one
///         DELETE with no cancellation token, then Sent to its result. The step never throws and never changes the
///         attempt's outcome, <c>DeleteRequestSent</c>, the unresolved set, anti-churn, or what the automated path
///         returns. A season attempt has no slot for it.
///     </para>
/// </summary>
public sealed class DeletionAuditor
{
    /// <summary>
    ///     The longest a season attempt may run, measured from when its revalidation began. No step is sent after it.
    ///     A step already sent is never interrupted. A code constant, not configuration (design 06 owner decision).
    /// </summary>
    public static readonly TimeSpan SeasonAttemptMaxDuration = TimeSpan.FromMinutes(10);

    private readonly IClock _clock;
    private readonly ILiveDeletionAttempts _liveAttempts;
    private readonly ILogger<DeletionAuditor> _logger;
    private readonly IDeletionSessionGate _sessionGate;
    private readonly IDeletionAuditStore _store;
    private readonly DeletionTargetLocks _targetLocks;

    internal DeletionAuditor(
        IDeletionAuditStore store,
        IDeletionSessionGate sessionGate,
        DeletionTargetLocks targetLocks,
        ILiveDeletionAttempts liveAttempts,
        IClock clock,
        ILogger<DeletionAuditor> logger)
    {
        _store = store;
        _sessionGate = sessionGate;
        _targetLocks = targetLocks;
        _liveAttempts = liveAttempts;
        _clock = clock;
        _logger = logger;
    }

    /// <param name="audit">The attempt's audit facts, which <paramref name="revalidateAsync" /> may fill in.</param>
    /// <param name="revalidateAsync">
    ///     Execution-time revalidation. It completes only when the deletion may proceed and otherwise throws, e.g.
    ///     <see cref="DeletionRefusedException" /> or <see cref="DeletionIdentityChangedException" />.
    /// </param>
    /// <param name="deleteAsync">Sends the DELETE request to Radarr or Sonarr.</param>
    /// <param name="cancellationToken">The caller's cancellation token, used to recognize cancelled attempts.</param>
    public Task ExecuteAsync(
        DeletionAuditContext audit,
        Func<Task> revalidateAsync,
        Func<Task> deleteAsync,
        CancellationToken cancellationToken) =>
        ExecuteAsync(audit, revalidateAsync, deleteAsync, null, cancellationToken);

    /// <param name="audit">The attempt's audit facts, which <paramref name="revalidateAsync" /> may fill in.</param>
    /// <param name="revalidateAsync">
    ///     Execution-time revalidation, as for the overload without a clear. It also records whether the loaded policy
    ///     asks for the Seerr clear (<see cref="DeletionAuditContext.ClearSeerrRecordAfterDeletion" />).
    /// </param>
    /// <param name="deleteAsync">Sends the DELETE request to Radarr or Sonarr.</param>
    /// <param name="seerrClear">
    ///     The Seerr clear to run after a recorded deletion, or null for none. Its resolution gets
    ///     <paramref name="cancellationToken" />; its send and its audit writes get none.
    /// </param>
    /// <param name="cancellationToken">The caller's cancellation token, used to recognize cancelled attempts.</param>
    public async Task ExecuteAsync(
        DeletionAuditContext audit,
        Func<Task> revalidateAsync,
        Func<Task> deleteAsync,
        SeerrClearFollowUp? seerrClear,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(audit);
        ArgumentNullException.ThrowIfNull(revalidateAsync);
        ArgumentNullException.ThrowIfNull(deleteAsync);

        // The manual path passes the session gate; an automated attempt must never use it, or claim to be manual.
        if (audit.Trigger == DeletionTrigger.Automated || audit.AutomationRunId is not null)
            throw new ArgumentException("An automated deletion attempt cannot use the manual deletion path.",
                nameof(audit));

        // A season attempt has steps, so it must use ExecuteStepsAsync and never a single request.
        if (audit.MediaKind == DeletionMediaKind.Season)
            throw new ArgumentException("A season attempt runs in steps.", nameof(audit));

        var id = Guid.NewGuid();
        var attemptedUtc = _clock.UtcNow;

        var targetLock = await AcquireTargetLockAsync(audit, id, attemptedUtc, cancellationToken)
            .ConfigureAwait(false);

        // Released only after the attempt's final audit write.
        await using (targetLock.ConfigureAwait(false))
        {
            await ExecuteLockedAsync(audit,
                    id,
                    attemptedUtc,
                    revalidateAsync,
                    _sessionGate.EnsureActiveAsync,
                    deleteAsync,
                    cancellationToken,
                    cancellationToken,
                    null,
                    seerrClear)
                .ConfigureAwait(false);
        }
    }

    /// <summary>
    ///     Runs one automated attempt (design 08 section 7.2) on the same core as
    ///     <see cref="ExecuteAsync(DeletionAuditContext, Func{Task}, Func{Task}, SeerrClearFollowUp, CancellationToken)" />:
    ///     the same target lock, revalidation, live registration and audit entries, with <paramref name="lease" /> in the slot
    ///     where the manual path asks the session gate. It never calls <see cref="IDeletionSessionGate" />.
    ///     <para>
    ///         The lease's stop token bounds the lock wait, revalidation and the gate slot only. Once the gate passes,
    ///         the pending entry, the DELETE and the outcome use no cancellation token (design 08 D12), so a stop
    ///         request never leaves a pending entry for a DELETE that was not sent, or abandons a DELETE that was.
    ///     </para>
    ///     <para>
    ///         An attempt that stops is audited exactly as on the manual path and returned, not thrown, so the runner
    ///         learns from the auditor whether the DELETE was sent.
    ///     </para>
    /// </summary>
    /// <param name="audit">An automated context for the lease's run and automation policy version.</param>
    /// <param name="lease">The run's lease; its gate check runs after revalidation and before the pending entry.</param>
    /// <param name="revalidateAsync">The shared revalidator, given the lease's stop token.</param>
    /// <param name="deleteAsync">Sends the DELETE with no cancellation token.</param>
    /// <param name="seerrClear">
    ///     The Seerr clear to run after a recorded deletion, on the same terms as the manual path (design 09 D15), or null
    ///     for none. Its resolution gets the lease's stop token; its send and audit writes get none. Whatever it does, the
    ///     returned result is the one a deletion without it returns, so it never stops, latches or counts against the run.
    /// </param>
    internal async Task<AutomatedAttemptResult> ExecuteAutomatedAsync(
        DeletionAuditContext audit,
        AutomationRunLease lease,
        Func<CancellationToken, Task> revalidateAsync,
        Func<Task> deleteAsync,
        SeerrClearFollowUp? seerrClear = null)
    {
        ArgumentNullException.ThrowIfNull(audit);
        ArgumentNullException.ThrowIfNull(lease);
        ArgumentNullException.ThrowIfNull(revalidateAsync);
        ArgumentNullException.ThrowIfNull(deleteAsync);

        if (audit.Trigger != DeletionTrigger.Automated ||
            audit.AutomationRunId != lease.RunId ||
            audit.AutomationPolicyVersion != lease.AutomationPolicyVersion)
            throw new ArgumentException("An automated attempt must belong to the lease's run.", nameof(audit));

        // Automation is whole-item only (design 08 D20), and a season attempt runs in steps.
        if (audit.MediaKind != lease.MediaKind || audit.MediaKind == DeletionMediaKind.Season)
            throw new ArgumentException("An automated attempt must target the lease's whole-item media kind.",
                nameof(audit));

        var stopToken = lease.StopToken;
        var id = Guid.NewGuid();
        var attemptedUtc = _clock.UtcNow;
        var progress = new AttemptProgress();

        try
        {
            var targetLock = await AcquireTargetLockAsync(audit, id, attemptedUtc, stopToken)
                .ConfigureAwait(false);

            await using (targetLock.ConfigureAwait(false))
            {
                await ExecuteLockedAsync(audit,
                        id,
                        attemptedUtc,
                        () => revalidateAsync(stopToken),
                        token => lease.EnsureActiveAsync(audit, token),
                        deleteAsync,
                        stopToken,
                        CancellationToken.None,
                        progress,
                        seerrClear)
                    .ConfigureAwait(false);
            }

            return new(id, DeletionAuditOutcome.Deleted, true, null);
        }
        catch (Exception exception)
        {
            var outcome = progress.DeleteInvoked || progress.PendingWriteFailed
                ? DeletionAuditOutcome.Failed
                : exception switch
                {
                    DeletionRefusedException => DeletionAuditOutcome.Refused,
                    DeletionIdentityChangedException => DeletionAuditOutcome.IdentityChanged,
                    _ => DeletionAuditOutcome.Failed,
                };

            return new(id, outcome, progress.DeleteInvoked, exception);
        }
    }

    /// <summary>
    ///     Runs one explicitly confirmed season attempt: revalidation, one session-gate check, a write-ahead that
    ///     records every step as Planned, then each step in order, a best-effort post-check, and the outcome.
    /// </summary>
    /// <param name="audit">The attempt's audit facts. The media kind must be <see cref="DeletionMediaKind.Season" />.</param>
    /// <param name="revalidateAsync">
    ///     Execution-time revalidation. It returns the plan only when the attempt may proceed, and otherwise throws, as
    ///     for <c>ExecuteAsync</c>. Nothing is sent when it throws.
    /// </param>
    /// <param name="recheckStepAsync">
    ///     The cheap recheck before each file step. It throws <see cref="DeletionRefusedException" /> when a condition
    ///     changed, which stops the attempt with <see cref="DeletionFailureCategory.ConditionsChanged" />; any other
    ///     exception stops it with that exception's usual category. It sends nothing.
    /// </param>
    /// <param name="executeStepAsync">
    ///     Sends one step and classifies the answer. It should send with no cancellation, so a request is never
    ///     abandoned half-sent. A throw leaves the step <see cref="DeletionStepState.Unknown" />.
    /// </param>
    /// <param name="postCheckAsync">The read-only post-check, run only when a file DELETE was sent. A throw is no post-check.</param>
    /// <param name="cancellationToken">
    ///     The caller's token. It is checked before each step; a step already sent is never cancelled.
    /// </param>
    /// <returns>
    ///     What the attempt did once its write-ahead was saved. Stops before that are thrown, as for
    ///     <c>ExecuteAsync</c>: refused, identity changed, failed revalidation, and an unavailable audit.
    /// </returns>
    public async Task<DeletionStepsResult> ExecuteStepsAsync(
        DeletionAuditContext audit,
        Func<Task<DeletionPlan>> revalidateAsync,
        Func<DeletionStep, Task> recheckStepAsync,
        Func<DeletionStep, Task<DeletionStepResult>> executeStepAsync,
        Func<Task<DeletionPostCheck?>> postCheckAsync,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(audit);
        ArgumentNullException.ThrowIfNull(revalidateAsync);
        ArgumentNullException.ThrowIfNull(recheckStepAsync);
        ArgumentNullException.ThrowIfNull(executeStepAsync);
        ArgumentNullException.ThrowIfNull(postCheckAsync);

        // Automation is whole-item only (design 08 D20): a season attempt must pass the manual session gate.
        if (audit.Trigger == DeletionTrigger.Automated || audit.AutomationRunId is not null)
            throw new ArgumentException("An automated deletion attempt cannot use the manual deletion path.",
                nameof(audit));

        // Movies and whole series keep their single-request path.
        if (audit.MediaKind != DeletionMediaKind.Season)
            throw new ArgumentException("Only a season attempt runs in steps.", nameof(audit));

        var id = Guid.NewGuid();
        var attemptedUtc = _clock.UtcNow;

        var targetLock = await AcquireTargetLockAsync(audit, id, attemptedUtc, cancellationToken)
            .ConfigureAwait(false);

        // Released only after the attempt's final audit write.
        await using (targetLock.ConfigureAwait(false))
        {
            return await ExecuteStepsLockedAsync(audit,
                    id,
                    attemptedUtc,
                    revalidateAsync,
                    recheckStepAsync,
                    executeStepAsync,
                    postCheckAsync,
                    cancellationToken)
                .ConfigureAwait(false);
        }
    }

    private async Task<IAsyncDisposable> AcquireTargetLockAsync(
        DeletionAuditContext audit,
        Guid id,
        DateTimeOffset attemptedUtc,
        CancellationToken cancellationToken)
    {
        try
        {
            // Before revalidation, so a later attempt on the same target revalidates only after this one has ended.
            return await _targetLocks
                .AcquireAsync(DeletionTargetKey.For(audit.MediaKind, audit.ManagerId), cancellationToken)
                .ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            await TryAddAsync(DescribeStoppedAttempt(audit.ToEntry(id, attemptedUtc, DeletionAuditOutcome.Failed),
                    exception,
                    cancellationToken))
                .ConfigureAwait(false);

            throw;
        }
    }

    private async Task<DeletionStepsResult> ExecuteStepsLockedAsync(
        DeletionAuditContext audit,
        Guid id,
        DateTimeOffset attemptedUtc,
        Func<Task<DeletionPlan>> revalidateAsync,
        Func<DeletionStep, Task> recheckStepAsync,
        Func<DeletionStep, Task<DeletionStepResult>> executeStepAsync,
        Func<Task<DeletionPostCheck?>> postCheckAsync,
        CancellationToken cancellationToken)
    {
        DeletionPlan plan;

        try
        {
            plan = await revalidateAsync()
                .ConfigureAwait(false);

            ValidatePlan(audit, plan, attemptedUtc, _clock.UtcNow);

            // Once per attempt, after revalidation and before the write-ahead, as for a single request.
            await _sessionGate
                .EnsureActiveAsync(cancellationToken)
                .ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            await TryAddAsync(DescribeStoppedAttempt(audit.ToEntry(id, attemptedUtc, DeletionAuditOutcome.Failed),
                    exception,
                    cancellationToken))
                .ConfigureAwait(false);

            throw;
        }

        // Live from before the write-ahead until after the final write, across every step.
        using var live = _liveAttempts.Register(id);

        var plannedUtc = _clock.UtcNow;

        var steps = plan
            .Steps
            .Select((step, position) => new DeletionAuditStep
            {
                Position = position,
                Kind = step.Kind,
                EpisodeFileId = step.EpisodeFileId,
                EpisodeCount = step.Kind == DeletionStepKind.UnmonitorEpisodes
                    ? step.EpisodeIds.Count
                    : null,
                SizeBytes = step.SizeBytes,
                State = DeletionStepState.Planned,
                UpdatedUtc = plannedUtc,
            })
            .ToArray();

        // No file DELETE is sent yet; the first file step sets the flag.
        var pending = audit.ToEntry(id, attemptedUtc, DeletionAuditOutcome.Pending) with
        {
            DeleteRequestSent = false,

            // A copy: the loop below updates its own array as the steps run.
            Steps = steps.ToArray(),
        };

        try
        {
            await _store
                .AddWithStepsAsync(pending, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            var cancelled = exception is OperationCanceledException && cancellationToken.IsCancellationRequested;

            // Reusing the ID keeps one entry per attempt even if the interrupted write was in fact committed.
            await TryAddAsync(pending with
                {
                    Outcome = DeletionAuditOutcome.Failed,
                    Steps = [],
                    FailureCategory = cancelled
                        ? DeletionFailureCategory.Cancelled
                        : DeletionFailureCategory.AuditUnavailable,
                    CompletedUtc = _clock.UtcNow,
                })
                .ConfigureAwait(false);

            if (cancelled)
                throw;

            _logger.LogError("Deletion audit entry {AuditId} could not be saved ({ExceptionType}); deletion blocked.",
                id,
                exception.GetType()
                    .Name);

            throw new DeletionAuditUnavailableException(exception);
        }

        DeletionFailureCategory? stop = null;
        var stopAt = steps.Length;
        var fileDeleteSent = false;

        for (var position = 0; position < steps.Length; position++)
        {
            var step = plan.Steps[position];

            // Every stop check runs before anything is written for the step.
            stop = await CheckBeforeStepAsync(step, plan.RevalidationStartedUtc, recheckStepAsync, cancellationToken)
                .ConfigureAwait(false);

            if (stop is not null)
            {
                stopAt = position;

                break;
            }

            var sentUtc = _clock.UtcNow;

            try
            {
                // Conditional and one way; a file step also sets DeleteRequestSent in the same transaction.
                await _store
                    .MarkStepSentAsync(id, position, sentUtc, CancellationToken.None)
                    .ConfigureAwait(false);
            }
            catch (Exception exception)
            {
                LogStepWriteFailure(id, position, DeletionStepState.Sent, exception);
                stop = DeletionFailureCategory.AuditUnavailable;
                stopAt = position;

                break;
            }

            steps[position] = steps[position] with
            {
                State = DeletionStepState.Sent,
                UpdatedUtc = sentUtc,
            };

            fileDeleteSent |= step.Kind == DeletionStepKind.DeleteEpisodeFile;

            var result = await SendStepAsync(step, executeStepAsync)
                .ConfigureAwait(false);

            var resultUtc = _clock.UtcNow;

            try
            {
                await _store
                    .RecordStepResultAsync(id,
                        position,
                        result.State,
                        result.FailureCategory,
                        resultUtc,
                        CancellationToken.None)
                    .ConfigureAwait(false);
            }
            catch (Exception exception)
            {
                // The step stays Sent, which records it as sent with an unknown result. Cleanarr must not keep writing
                // to Sonarr once it can no longer record what it did.
                LogStepWriteFailure(id, position, result.State, exception);
                stop = DeletionFailureCategory.AuditUnavailable;
                stopAt = position + 1;

                break;
            }

            steps[position] = steps[position] with
            {
                State = result.State,
                FailureCategory = result.FailureCategory,
                UpdatedUtc = resultUtc,
            };

            if (result.State is not (DeletionStepState.Succeeded or DeletionStepState.AlreadyAbsent))
            {
                stop = result.FailureCategory ?? DeletionFailureCategory.Unexpected;
                stopAt = position + 1;

                break;
            }
        }

        if (stop is { } stopCategory && stopAt < steps.Length)
            await MarkNotAttemptedAsync(id, steps, stopAt, stopCategory)
                .ConfigureAwait(false);

        var postCheck = fileDeleteSent
            ? await TryPostCheckAsync(id, postCheckAsync)
                .ConfigureAwait(false)
            : null;

        var outcome = DeletionStepOutcomes.Decide(steps, stop, postCheck);

        var recorded = outcome == DeletionAuditOutcome.Refused
            ? await TryCompleteRefusedAsync(id, stop!.Value)
                .ConfigureAwait(false)
            : await TryCompleteStepsAsync(id, outcome, stop, postCheck)
                .ConfigureAwait(false);

        return new(id, outcome, recorded, stop, Array.AsReadOnly(steps), postCheck);
    }

    /// <summary>
    ///     A plan the auditor cannot run safely is a programming error, audited as Failed with nothing sent. Zero file
    ///     steps would otherwise count as a complete deletion.
    /// </summary>
    private static void ValidatePlan(
        DeletionAuditContext audit,
        DeletionPlan? plan,
        DateTimeOffset attemptedUtc,
        DateTimeOffset nowUtc)
    {
        if (plan?.Steps is not { } steps)
            throw new ArgumentException("Revalidation returned no deletion plan.");

        // The duration cap is measured from this instant, so the auditor checks it rather than trusting it: a start in
        // the future would switch the cap off.
        if (plan.RevalidationStartedUtc < attemptedUtc || plan.RevalidationStartedUtc > nowUtc)
            throw new ArgumentException("The plan's revalidation start is outside the attempt.");

        if (steps.Any(step => step is null))
            throw new ArgumentException("The deletion plan has a missing step.");

        var monitorPositions = steps
            .Select((step, position) => (step, position))
            .Where(pair => pair.step.Kind == DeletionStepKind.UnmonitorEpisodes)
            .Select(pair => pair.position)
            .ToList();

        if (monitorPositions.Count > 1 || monitorPositions is [not 0])
            throw new ArgumentException("A deletion plan may have one unmonitor step, and only first.");

        var fileIds = steps
            .Where(step => step.Kind == DeletionStepKind.DeleteEpisodeFile)
            .Select(step => step.EpisodeFileId)
            .ToList();

        if (fileIds.Count == 0)
            throw new ArgumentException("A deletion plan needs at least one file step.");

        if (fileIds.Distinct().Count() != fileIds.Count)
            throw new ArgumentException("A deletion plan may delete each file once.");

        if (steps.Count != monitorPositions.Count + fileIds.Count)
            throw new ArgumentException("The deletion plan has a step of an unknown kind.");

        var expectsMonitor = audit.MonitoringChoice switch
        {
            DeletionMonitoringChoice.UnmonitorSeasonEpisodes => true,
            DeletionMonitoringChoice.LeaveUnchanged => false,
            _ => throw new ArgumentException("A season attempt needs a monitoring choice."),
        };

        if (expectsMonitor != (monitorPositions.Count == 1))
            throw new ArgumentException("The deletion plan does not match the monitoring choice.");
    }

    /// <summary>
    ///     The stop checks before a step, in order: cancellation, the step recheck (file steps only), then the duration
    ///     cap, so the cap is the last check before the Planned-to-Sent write. Returns the stop category, or null.
    /// </summary>
    private async Task<DeletionFailureCategory?> CheckBeforeStepAsync(
        DeletionStep step,
        DateTimeOffset revalidationStartedUtc,
        Func<DeletionStep, Task> recheckStepAsync,
        CancellationToken cancellationToken)
    {
        if (cancellationToken.IsCancellationRequested)
            return DeletionFailureCategory.Cancelled;

        if (step.Kind == DeletionStepKind.DeleteEpisodeFile)
            try
            {
                await recheckStepAsync(step)
                    .ConfigureAwait(false);
            }
            catch (DeletionRefusedException)
            {
                return DeletionFailureCategory.ConditionsChanged;
            }
            catch (Exception exception)
            {
                return Categorize(exception, cancellationToken);
            }

        return _clock.UtcNow - revalidationStartedUtc > SeasonAttemptMaxDuration
            ? DeletionFailureCategory.TimeLimitReached
            : null;
    }

    private static async Task<DeletionStepResult> SendStepAsync(
        DeletionStep step,
        Func<DeletionStep, Task<DeletionStepResult>> executeStepAsync)
    {
        DeletionStepResult? result;

        try
        {
            result = await executeStepAsync(step)
                .ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            // The request may have been applied, so a throw is never a plain failure.
            return DeletionStepResult.Unknown(Categorize(exception, CancellationToken.None));
        }

        // AlreadyAbsent describes a file; anything Cleanarr cannot read counts as unknown.
        return result switch
        {
            null => DeletionStepResult.Unknown(DeletionFailureCategory.Unexpected),
            { State: DeletionStepState.AlreadyAbsent } when step.Kind != DeletionStepKind.DeleteEpisodeFile =>
                DeletionStepResult.Unknown(DeletionFailureCategory.Unexpected),
            _ => result,
        };
    }

    private async Task MarkNotAttemptedAsync(
        Guid id,
        DeletionAuditStep[] steps,
        int fromPosition,
        DeletionFailureCategory category)
    {
        var utc = _clock.UtcNow;

        try
        {
            await _store
                .MarkStepsNotAttemptedAsync(id, fromPosition, category, utc, CancellationToken.None)
                .ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            // Best-effort: a Planned step was never sent either way.
            LogStepWriteFailure(id, fromPosition, DeletionStepState.NotAttempted, exception);

            return;
        }

        for (var position = fromPosition; position < steps.Length; position++)
            if (steps[position].State == DeletionStepState.Planned)
                steps[position] = steps[position] with
                {
                    State = DeletionStepState.NotAttempted,
                    FailureCategory = category,
                    UpdatedUtc = utc,
                };
    }

    private async Task<DeletionPostCheck?> TryPostCheckAsync(Guid id, Func<Task<DeletionPostCheck?>> postCheckAsync)
    {
        try
        {
            return await postCheckAsync()
                .ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            _logger.LogWarning("The post-check of deletion attempt {AuditId} failed ({ExceptionType}).",
                id,
                exception.GetType()
                    .Name);

            return null;
        }
    }

    private async Task<bool> TryCompleteStepsAsync(
        Guid id,
        DeletionAuditOutcome outcome,
        DeletionFailureCategory? category,
        DeletionPostCheck? postCheck)
    {
        try
        {
            await _store
                .CompleteStepsAsync(id, outcome, category, postCheck, _clock.UtcNow, CancellationToken.None)
                .ConfigureAwait(false);

            return true;
        }
        catch (Exception exception)
        {
            LogCompleteFailure(id, outcome, exception);

            return false;
        }
    }

    private async Task<bool> TryCompleteRefusedAsync(Guid id, DeletionFailureCategory category)
    {
        var reason = category == DeletionFailureCategory.TimeLimitReached
            ? DeletionStepRefusals.TimeLimit
            : DeletionStepRefusals.ChangedDuringAttempt;

        try
        {
            await _store
                .CompleteRefusedAsync(id, category, reason, _clock.UtcNow, CancellationToken.None)
                .ConfigureAwait(false);

            return true;
        }
        catch (Exception exception)
        {
            LogCompleteFailure(id, DeletionAuditOutcome.Refused, exception);

            return false;
        }
    }

    private void LogStepWriteFailure(Guid id, int position, DeletionStepState state, Exception exception) =>
        _logger.LogError("Deletion audit entry {AuditId} could not record step {Position} as {State} " +
                         "({ExceptionType}); the attempt stops.",
            id,
            position,
            state,
            exception.GetType()
                .Name);

    private void LogCompleteFailure(Guid id, DeletionAuditOutcome outcome, Exception exception) =>
        _logger.LogError("Deletion audit entry {AuditId} could not record outcome {Outcome} ({ExceptionType}); " +
                         "it remains pending.",
            id,
            outcome,
            exception.GetType()
                .Name);

    private async Task ExecuteLockedAsync(
        DeletionAuditContext audit,
        Guid id,
        DateTimeOffset attemptedUtc,
        Func<Task> revalidateAsync,
        Func<CancellationToken, Task> gateAsync,
        Func<Task> deleteAsync,
        CancellationToken cancellationToken,
        CancellationToken afterGateToken,
        AttemptProgress? progress,
        SeerrClearFollowUp? seerrClear)
    {
        try
        {
            await revalidateAsync()
                .ConfigureAwait(false);

            // After revalidation, which can take a while, and before the pending entry, so that a session that ended
            // (or, for automation, a lease that no longer holds) is audited as a refusal with no DELETE recorded as sent.
            await gateAsync(cancellationToken)
                .ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            await TryAddAsync(DescribeStoppedAttempt(audit.ToEntry(id, attemptedUtc, DeletionAuditOutcome.Failed),
                    exception,
                    cancellationToken))
                .ConfigureAwait(false);

            throw;
        }

        // Live from before the pending entry exists until after its outcome is recorded, so a pending entry that is not
        // live always belongs to an attempt that has ended.
        using var live = _liveAttempts.Register(id);

        var pending = audit.ToEntry(id, attemptedUtc, DeletionAuditOutcome.Pending) with
        {
            DeleteRequestSent = true,
        };

        try
        {
            await _store
                .AddAsync(pending, afterGateToken)
                .ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            var cancelled = exception is OperationCanceledException && afterGateToken.IsCancellationRequested;

            progress?.PendingWriteFailed = true;

            // Reusing the ID keeps one entry per attempt even if the interrupted write was in fact committed.
            await TryAddAsync(pending with
                {
                    Outcome = DeletionAuditOutcome.Failed,
                    DeleteRequestSent = false,
                    FailureCategory = cancelled
                        ? DeletionFailureCategory.Cancelled
                        : DeletionFailureCategory.AuditUnavailable,
                    CompletedUtc = _clock.UtcNow,
                })
                .ConfigureAwait(false);

            if (cancelled)
                throw;

            _logger.LogError("Deletion audit entry {AuditId} could not be saved ({ExceptionType}); deletion blocked.",
                id,
                exception.GetType()
                    .Name);

            throw new DeletionAuditUnavailableException(exception);
        }

        try
        {
            // From here the attempt may have been applied, whatever happens next.
            progress?.DeleteInvoked = true;

            await deleteAsync()
                .ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            // Categorized against the token the DELETE itself was given, so a timeout during a stop is a timeout.
            await TryCompleteAsync(id, DeletionAuditOutcome.Failed, Categorize(exception, afterGateToken))
                .ConfigureAwait(false);

            throw;
        }

        var deletedRecorded = await TryCompleteAsync(id, DeletionAuditOutcome.Deleted, null)
            .ConfigureAwait(false);

        // Only after the Deleted outcome is on record (design 09 section 9.1): a failed write leaves the entry Pending,
        // and a Pending entry never clears, now or later.
        if (deletedRecorded &&
            seerrClear is { SeerrConfigured: true } clear &&
            audit is { MediaKind: DeletionMediaKind.Movie or DeletionMediaKind.Series, ClearSeerrRecordAfterDeletion: true } &&
            audit.RevalidationPolicyVersion is { } policyVersion)
            await RunSeerrClearAsync(audit, id, attemptedUtc, policyVersion, clear, cancellationToken)
                .ConfigureAwait(false);
    }

    /// <summary>
    ///     The Seerr clear follow-up step (design 09 section 9.2), inside the target lock. Each write is one conditional
    ///     transition with no cancellation token; resolution gets <paramref name="cancellationToken" /> (the caller's, or
    ///     the lease's stop token), and the send gets none. A failed write stops the step where it is: Planned means not
    ///     sent, Sent means unknown. It never throws, logs only the audit ID and exception type names, and writes nothing
    ///     to the audit entry itself.
    /// </summary>
    private async Task RunSeerrClearAsync(
        DeletionAuditContext audit,
        Guid id,
        DateTimeOffset attemptedUtc,
        int policyVersion,
        SeerrClearFollowUp clear,
        CancellationToken cancellationToken)
    {
        const DeletionFollowUpKind kind = DeletionFollowUpKind.ClearSeerrMediaRecord;

        try
        {
            try
            {
                await _store
                    .AddFollowUpAsync(new(id, kind, policyVersion, _clock.UtcNow), CancellationToken.None)
                    .ConfigureAwait(false);
            }
            catch (Exception exception)
            {
                LogSeerrClearWriteFailure(id, exception);

                return;
            }

            var resolution = await ResolveSeerrClearAsync(audit, id, attemptedUtc, clear, cancellationToken)
                .ConfigureAwait(false);

            if (resolution.MediaId is not { } mediaId)
            {
                await TryCompleteSeerrClearAsync(id,
                        SeerrClearState.Planned,
                        resolution.Result ?? SeerrClearResult.Failed(SeerrClearFailureCategory.Unexpected))
                    .ConfigureAwait(false);

                return;
            }

            try
            {
                await _store
                    .MarkFollowUpSentAsync(id, kind, mediaId, _clock.UtcNow, CancellationToken.None)
                    .ConfigureAwait(false);
            }
            catch (Exception exception)
            {
                // The row stays Planned, which records that nothing was sent.
                LogSeerrClearWriteFailure(id, exception);

                return;
            }

            SeerrClearResult result;

            try
            {
                result = SeerrClearResolver.CategorizeSendResult(await clear
                    .SendAsync(mediaId)
                    .ConfigureAwait(false));
            }
            catch (Exception exception)
            {
                result = SeerrClearResolver.CategorizeSendFailure(exception);
            }

            // The row stays Sent if this write fails, which records the result as unknown.
            await TryCompleteSeerrClearAsync(id, SeerrClearState.Sent, result)
                .ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            // Nothing a clear does may reach the caller: the deletion it follows is already recorded.
            _logger.LogError("The Seerr clear after deletion attempt {AuditId} stopped ({ExceptionType}).",
                id,
                exception.GetType()
                    .Name);
        }
    }

    private async Task<SeerrClearResolution> ResolveSeerrClearAsync(
        DeletionAuditContext audit,
        Guid id,
        DateTimeOffset attemptedUtc,
        SeerrClearFollowUp clear,
        CancellationToken cancellationToken)
    {
        var request = new SeerrClearRequest(audit.MediaKind,
            audit.ManagerId,
            audit.TmdbId,
            audit.SeriesCatalog,
            audit.RankingStartedUtc,
            attemptedUtc);

        try
        {
            cancellationToken.ThrowIfCancellationRequested();

            return await clear
                       .ResolveAsync(request, cancellationToken)
                       .ConfigureAwait(false) ??
                   SeerrClearResolution.Fail(SeerrClearFailureCategory.Unexpected);
        }
        catch (Exception exception)
        {
            var category = SeerrClearResolver.CategorizeRead(exception, cancellationToken);

            _logger.LogWarning("The Seerr clear after deletion attempt {AuditId} could not be resolved " +
                               "({ExceptionType}); nothing was sent.",
                id,
                exception.GetType()
                    .Name);

            return SeerrClearResolution.Fail(category);
        }
    }

    private async Task TryCompleteSeerrClearAsync(Guid id, SeerrClearState expectedState, SeerrClearResult result)
    {
        try
        {
            await _store
                .CompleteFollowUpAsync(id,
                    DeletionFollowUpKind.ClearSeerrMediaRecord,
                    expectedState,
                    result,
                    _clock.UtcNow,
                    CancellationToken.None)
                .ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            LogSeerrClearWriteFailure(id, exception);
        }
    }

    private void LogSeerrClearWriteFailure(Guid id, Exception exception) =>
        _logger.LogError("The Seerr clear after deletion attempt {AuditId} could not be recorded ({ExceptionType}); " +
                         "the step stops.",
            id,
            exception.GetType()
                .Name);

    /// <summary>How far one automated attempt got, so its result never has to be inferred from an exception type.</summary>
    private sealed class AttemptProgress
    {
        public bool PendingWriteFailed { get; set; }

        public bool DeleteInvoked { get; set; }
    }

    private DeletionAuditEntry DescribeStoppedAttempt(
        DeletionAuditEntry entry,
        Exception exception,
        CancellationToken cancellationToken) =>
        exception switch
        {
            DeletionRefusedException refused => entry with
            {
                Outcome = DeletionAuditOutcome.Refused,
                RefusalReasons = refused.Reasons,
                CompletedUtc = _clock.UtcNow,
            },
            DeletionIdentityChangedException => entry with
            {
                Outcome = DeletionAuditOutcome.IdentityChanged,
                CompletedUtc = _clock.UtcNow,
            },
            _ => entry with
            {
                Outcome = DeletionAuditOutcome.Failed,
                FailureCategory = Categorize(exception, cancellationToken),
                CompletedUtc = _clock.UtcNow,
            },
        };

    private static DeletionFailureCategory Categorize(Exception exception, CancellationToken cancellationToken) =>
        exception switch
        {
            OperationCanceledException when cancellationToken.IsCancellationRequested =>
                DeletionFailureCategory.Cancelled,

            // HttpClient reports its own timeout as a cancellation the caller did not request.
            OperationCanceledException or TimeoutException => DeletionFailureCategory.Timeout,

            // A client that hides its timeout behind a status-less HttpRequestException marks it this way.
            HttpRequestException { StatusCode: null, InnerException: TimeoutException } =>
                DeletionFailureCategory.Timeout,
            JsonException or InvalidDataException => DeletionFailureCategory.InvalidResponse,
            HttpRequestException or IOException => DeletionFailureCategory.ServiceUnavailable,
            _ => DeletionFailureCategory.Unexpected,
        };

    /// <summary>
    ///     Audit writes after the decision use no cancellation token, so a cancelled caller cannot leave the attempt
    ///     unrecorded.
    /// </summary>
    private async Task TryAddAsync(DeletionAuditEntry entry)
    {
        try
        {
            await _store
                .AddAsync(entry, CancellationToken.None)
                .ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            _logger.LogError("Deletion audit entry {AuditId} ({Outcome}) could not be saved ({ExceptionType}).",
                entry.Id,
                entry.Outcome,
                exception.GetType()
                    .Name);
        }
    }

    /// <summary>Records a single-request outcome; returns whether the write succeeded.</summary>
    private async Task<bool> TryCompleteAsync(Guid id, DeletionAuditOutcome outcome, DeletionFailureCategory? category)
    {
        try
        {
            await _store
                .CompleteAsync(id, outcome, category, _clock.UtcNow, CancellationToken.None)
                .ConfigureAwait(false);

            return true;
        }
        catch (Exception exception)
        {
            // The entry stays pending, which records the DELETE as sent with an unknown outcome.
            _logger.LogError("Deletion audit entry {AuditId} could not record outcome {Outcome} ({ExceptionType}); " +
                            "it remains pending.",
                id,
                outcome,
                exception.GetType()
                    .Name);

            return false;
        }
    }
}
