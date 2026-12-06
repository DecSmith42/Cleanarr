namespace Cleanarr.Application.Automation;

/// <summary>
///     Whether design 07's volume mode is configured. Automation v1 runs only in single-path storage mode, so every
///     policy except Off is refused at save and at run time while this is true (design 08 D22).
/// </summary>
public interface IVolumeModeIndicator
{
    bool IsVolumeModeConfigured { get; }
}

/// <summary>
///     Reads volume mode from the registered <see cref="StorageLayout" />: any layout that is not legacy.
/// </summary>
public sealed class StorageLayoutVolumeModeIndicator(StorageLayout layout) : IVolumeModeIndicator
{
    public bool IsVolumeModeConfigured { get; } = !layout.IsLegacy;
}

/// <summary>Which runs an admin may acknowledge for Execute (design 08 O3).</summary>
public static class AutomationAcknowledgement
{
    /// <summary>
    ///     Whether a dry-run evaluated every planned item: it ended at its projected target, its plan's end or a limit,
    ///     so nothing was left not attempted. Only such a dry-run can be acknowledged for Execute (design 08 O3), and
    ///     it then counts only while the ranking policy version it ran under is still current.
    /// </summary>
    public static bool EvaluatedItsWholePlan(AutomationRunRecord run)
    {
        ArgumentNullException.ThrowIfNull(run);

        return run is
               {
                   Mode: AutomationMode.DryRun,
                   Status: AutomationRunStatus.Completed or AutomationRunStatus.Stopped,
               } &&
               run.StopReason is AutomationStopReason.TargetProjected or AutomationStopReason.PlanExhausted
                   or AutomationStopReason.MaxItemsReached or AutomationStopReason.MaxBytesReached;
    }

    /// <summary>
    ///     Whether an acknowledged dry-run ran with <paramref name="limits" /> and <paramref name="target" />: the item
    ///     limit, byte limit and target a run copies. Execute may be saved only with limits some such dry-run matches.
    /// </summary>
    public static bool Matches(AutomationRunRecord run, AutomationLimits limits, long? target)
    {
        ArgumentNullException.ThrowIfNull(run);
        ArgumentNullException.ThrowIfNull(limits);

        return Matches(run, limits.MaxItemsPerRun, limits.MaxBytesPerRun, target);
    }

    /// <inheritdoc cref="Matches(AutomationRunRecord, AutomationLimits, long?)" />
    public static bool Matches(AutomationRunRecord run, int maxItemsPerRun, long? maxBytesPerRun, long? target)
    {
        ArgumentNullException.ThrowIfNull(run);

        return run.MaxItemsPerRun == maxItemsPerRun &&
               run.MaxBytesPerRun == maxBytesPerRun &&
               run.TargetFreeBytes == target;
    }
}

/// <summary>Fixed, code-authored text that automation stores or shows. None of it ever names media.</summary>
public static class AutomationText
{
    public const string VolumeModeReason =
        "Automation runs only in single-path storage mode (Storage:Path, Storage:TvPath); volume mode is configured.";

    public const string MasterSwitchOffReason = "Execution is disabled by Automation:AllowExecution.";

    public const string ExecuteNeedsAcknowledgedDryRunReason =
        "Execute needs an acknowledged dry-run of this library with the same limits and target from the last 7 days.";

    public const string RankingChangedBeforeStartDetail = "The ranking changed while the run was starting.";

    public const string PreviewMeasurementInvalidDetail =
        "The preview's storage measurement is missing, stale, future-dated or invalid.";

    public const string MeasurementsDisagreeDetail =
        "The preview's storage measurement and the run's differ by more than 1 GiB.";

    public const string FirstItemIncompleteDetail =
        "The first recommended item has no manager ID or stable identity, so the plan ends before it.";

    public const string FirstItemOverByteLimitDetail =
        "The first recommended item is larger than the byte limit per run, so the plan ends before it.";

    public const string AllAntiChurnDetail =
        "Every recommended item was deleted once before, and automation never deletes an item twice.";

    public const string NoRecommendationsDetail = "The preview recommends nothing.";
}

/// <summary>
///     The in-process registry of the automation run that is in progress. Runs are serialized by the ranking
///     scheduler's lock, so at most one run is registered at a time. Pause and policy saves call
///     <see cref="RequestStop" />, which cancels the run's stop token at once; the run also rechecks the persisted
///     state before each item, so a stop is never lost.
/// </summary>
public interface IAutomationRunControl
{
    /// <summary>Registers a run until the returned handle is disposed.</summary>
    IDisposable Register(AutomationLibrary library, Guid runId, CancellationTokenSource stop);

    /// <summary>Cancels the registered run of <paramref name="library" />, or of either library when null.</summary>
    void RequestStop(AutomationLibrary? library, AutomationStopReason reason);

    /// <summary>The library of the run in progress, or null.</summary>
    AutomationLibrary? ActiveLibrary { get; }

    /// <summary>The ID of the run in progress, or null.</summary>
    Guid? ActiveRunId { get; }

    /// <summary>The reason given to <see cref="RequestStop" /> for the run in progress, or null.</summary>
    AutomationStopReason? RequestedStopReason { get; }

    /// <summary>
    ///     Raised when a run registers or ends, and by <see cref="NotifyStateChanged" />. Handlers must not throw.
    /// </summary>
    event Action? Changed;

    /// <summary>
    ///     Tells listeners (open pages in every circuit) that persisted automation state changed, such as a pause, a
    ///     resume or a policy save, so they read it again.
    /// </summary>
    void NotifyStateChanged();
}

/// <summary>The default <see cref="IAutomationRunControl" />: a singleton holding at most one run.</summary>
public sealed class AutomationRunControl : IAutomationRunControl
{
    private readonly Lock _gate = new();
    private Registration? _current;

    public event Action? Changed;

    public AutomationLibrary? ActiveLibrary
    {
        get
        {
            lock (_gate)
                return _current?.Library;
        }
    }

    public Guid? ActiveRunId
    {
        get
        {
            lock (_gate)
                return _current?.RunId;
        }
    }

    public AutomationStopReason? RequestedStopReason
    {
        get
        {
            lock (_gate)
                return _current?.RequestedReason;
        }
    }

    public IDisposable Register(AutomationLibrary library, Guid runId, CancellationTokenSource stop)
    {
        ArgumentNullException.ThrowIfNull(stop);

        var registration = new Registration(this, library, runId, stop);

        lock (_gate)
        {
            if (_current is not null)
                throw new InvalidOperationException("Another automation run is already registered.");

            _current = registration;
        }

        RaiseChanged();

        return registration;
    }

    public void RequestStop(AutomationLibrary? library, AutomationStopReason reason)
    {
        Registration? target;

        lock (_gate)
        {
            target = _current;

            if (target is null || (library is { } only && target.Library != only))
                return;

            target.RequestedReason ??= reason;
        }

        try
        {
            target.Stop.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // The run ended between the read and the cancel.
        }
    }

    public void NotifyStateChanged() =>
        RaiseChanged();

    private void Unregister(Registration registration)
    {
        lock (_gate)
        {
            if (!ReferenceEquals(_current, registration))
                return;

            _current = null;
        }

        RaiseChanged();
    }

    private void RaiseChanged()
    {
        foreach (var handler in Changed?.GetInvocationList() ?? [])
            try
            {
                ((Action)handler)();
            }
            catch
            {
                // A listener (a page) must never break a run.
            }
    }

    private sealed class Registration(
        AutomationRunControl owner,
        AutomationLibrary library,
        Guid runId,
        CancellationTokenSource stop) : IDisposable
    {
        public AutomationLibrary Library { get; } = library;

        public Guid RunId { get; } = runId;

        public CancellationTokenSource Stop { get; } = stop;

        public AutomationStopReason? RequestedReason { get; set; }

        public void Dispose() =>
            owner.Unregister(this);
    }
}

/// <summary>
///     What one call to <see cref="AutomationRunner.RunAsync" /> did. <see cref="RunId" /> is null when nothing was
///     recorded: a scheduled run whose library is Off or still cooling down.
/// </summary>
public sealed record AutomationRunOutcome(
    Guid? RunId,
    AutomationRunStatus? Status,
    AutomationStopReason? StopReason,
    AutomationSkipReason? SkipReason)
{
    public static AutomationRunOutcome NotRecorded(AutomationSkipReason reason) =>
        new(null, null, null, reason);
}

/// <summary>Starts manual automation dry-runs inside the ranking scheduler's lock.</summary>
public interface IAutomationScheduler
{
    /// <summary>
    ///     Waits for the scheduler's lock, as a manual ranking does, then runs a dry-run of <paramref name="library"
    ///     />.
    ///     <paramref name="cancellationToken" /> only bounds the wait: the run itself stops on a pause, a policy save
    ///     or host shutdown, never because the caller went away.
    /// </summary>
    Task<AutomationRunOutcome> TriggerAutomationDryRunAsync(
        AutomationLibrary library,
        CancellationToken cancellationToken = default);
}

/// <summary>What an admin submits on an automation settings page.</summary>
public sealed record AutomationPolicyInput
{
    public required AutomationMode Mode { get; init; }

    public required AutomationLimits Limits { get; init; }

    public long? TargetFreeBytes { get; init; }
}

/// <summary>An automation settings page's view of one library.</summary>
public sealed record AutomationSettingsView
{
    public required AutomationLibrary Library { get; init; }

    public required AutomationPolicySettings Current { get; init; }

    /// <summary>Saved versions, newest first.</summary>
    public required IReadOnlyList<AutomationPolicySettings> History { get; init; }

    public required int CurrentRankingPolicyVersion { get; init; }

    public required long RankingFreeSpaceBufferBytes { get; init; }

    public required bool VolumeModeConfigured { get; init; }

    /// <summary>The modes the page may offer: Off, DryRun and Execute, or Off alone in volume mode.</summary>
    public required IReadOnlyList<AutomationMode> AvailableModes { get; init; }

    /// <summary>Whether the pinned master switch, <c>Automation:AllowExecution</c>, allows execution.</summary>
    public required bool AllowExecution { get; init; }

    /// <summary>
    ///     Why Execute cannot be saved with the current limits and target, as fixed text, or null when it can. The page
    ///     offers Execute disabled with this reason; the service refuses it on save for the same reason.
    /// </summary>
    public string? ExecuteBlockedReason { get; init; }

    /// <summary>
    ///     The acknowledged dry-run that matches the saved limits and target, else the newest of
    ///     <see cref="AcknowledgedDryRuns" />, or null when there is none (design 08 O3).
    /// </summary>
    public AutomationRunRecord? AcknowledgedDryRun { get; init; }

    /// <summary>
    ///     Every acknowledged dry-run of the library that can unlock Execute (from the last 7 days, whole plan, current
    ///     ranking policy), newest first. Execute may be saved with the limits and target of any of them.
    /// </summary>
    public IReadOnlyList<AutomationRunRecord> AcknowledgedDryRuns { get; init; } = [];
}

/// <summary>A settings change that is refused. The message is fixed text a page can show.</summary>
public sealed class AutomationSettingsException(string message) : ArgumentException(message);

/// <summary>Reads and saves automation policies and the kill switch for the UI.</summary>
public interface IAutomationSettingsService
{
    Task<AutomationSettingsView> GetAsync(AutomationLibrary library, CancellationToken cancellationToken = default);

    /// <summary>
    ///     Saves a new policy version approved against the current ranking policy, then stops a run of the library
    ///     that is in progress. Throws <see cref="AutomationSettingsException" /> for any mode but Off in volume mode,
    ///     for Execute while the master switch is off or with no acknowledged dry-run of the same limits and target
    ///     from the last 7 days (design 08 O3), for a target above the ranking free-space buffer, and for anything the
    ///     policy refuses.
    /// </summary>
    Task<AutomationPolicySettings> SaveAsync(
        AutomationLibrary library,
        AutomationPolicyInput input,
        CancellationToken cancellationToken = default);

    /// <summary>Pauses (and stops any run at once) or resumes all automation.</summary>
    Task SetPausedAsync(bool paused, CancellationToken cancellationToken = default);

    /// <summary>
    ///     Acknowledges a run: a latched, interrupted, failed or left-Running execute run, which then stops blocking
    ///     execution (design 08 D17), or a dry-run the admin has reviewed, which lets Execute be saved with its limits
    ///     (O3). Throws <see cref="AutomationSettingsException" /> for the run in progress, a skipped run, any other
    ///     run that needs no acknowledgement, and a run that was already acknowledged or does not exist.
    /// </summary>
    Task AcknowledgeRunAsync(Guid runId, CancellationToken cancellationToken = default);
}

/// <summary>One library's card on the automation overview.</summary>
public sealed record AutomationLibraryStatus
{
    public required AutomationLibrary Library { get; init; }

    public required AutomationPolicySettings Policy { get; init; }

    public required int CurrentRankingPolicyVersion { get; init; }

    public required long RankingFreeSpaceBufferBytes { get; init; }

    /// <summary>The latest recorded run of the library, skipped runs included.</summary>
    public AutomationRunRecord? LastRun { get; init; }

    /// <summary>The latest dry-run that was not skipped.</summary>
    public AutomationRunRecord? LastDryRun { get; init; }

    /// <summary>
    ///     When a scheduled run of the policy's mode may next start, from the cool-down; null when the mode is Off.
    /// </summary>
    public DateTimeOffset? NextEligibleUtc { get; init; }

    /// <summary>Unresolved deletion attempts of the library, or null when they could not be read.</summary>
    public int? UnresolvedAttempts { get; init; }

    /// <summary>
    ///     How many of the latest dry-runs in a row the same first candidate was refused (design 08 section 8.5), and
    ///     the reasons from the latest of them.
    /// </summary>
    public int FirstCandidateRefusedRuns { get; init; }

    public IReadOnlyList<string> FirstCandidateRefusalReasons { get; init; } = [];

    /// <summary>
    ///     Unacknowledged execute runs that block execution of the library (design 08 D17): latched, interrupted,
    ///     failed or left Running. The run in progress is never listed. Null when they could not be read.
    /// </summary>
    public IReadOnlyList<AutomationRunRecord>? LatchedRuns { get; init; }
}

/// <summary>The automation overview page's model.</summary>
public sealed record AutomationOverview
{
    public required AutomationControlState Control { get; init; }

    public required bool VolumeModeConfigured { get; init; }

    /// <summary>Whether the pinned master switch, <c>Automation:AllowExecution</c>, allows execution.</summary>
    public required bool AllowExecution { get; init; }

    public AutomationLibrary? ActiveLibrary { get; init; }

    public required IReadOnlyList<AutomationLibraryStatus> Libraries { get; init; }

    /// <summary>Up to 100 runs, newest first, skipped runs included.</summary>
    public required IReadOnlyList<AutomationRunRecord> RecentRuns { get; init; }
}

/// <summary>What the ranking pages show about one library's automation.</summary>
public sealed record AutomationNotice
{
    public required bool Paused { get; init; }

    public required AutomationMode Mode { get; init; }

    /// <summary>The library's limits and target, for the Execute notice.</summary>
    public AutomationPolicySettings? Policy { get; init; }

    /// <summary>
    ///     Whether the pinned master switch allows execution; an Execute policy does nothing while it is off.
    /// </summary>
    public bool AllowExecution { get; init; }

    /// <summary>The library of the run in progress, of either library, or null.</summary>
    public AutomationLibrary? ActiveLibrary { get; init; }

    public Guid? LastDryRunId { get; init; }
}

/// <summary>Read models for the automation pages and notices.</summary>
public interface IAutomationQueryService
{
    Task<AutomationOverview> GetOverviewAsync(CancellationToken cancellationToken = default);

    Task<AutomationRunDetail?> GetRunAsync(Guid runId, CancellationToken cancellationToken = default);

    Task<AutomationNotice> GetNoticeAsync(AutomationLibrary library, CancellationToken cancellationToken = default);
}
