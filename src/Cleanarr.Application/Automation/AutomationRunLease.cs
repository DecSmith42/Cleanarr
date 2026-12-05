namespace Cleanarr.Application.Automation;

/// <summary>
///     Execution-wide configuration switch for automated deletion (design 08 D4, section 13). Real deletion needs a
///     library policy in <see cref="AutomationMode.Execute" /> and this switch on. The host reads it once at startup
///     and pins it, so a configuration reload cannot turn it on. There is no default implementation: a host that
///     forgets to register one fails when the ranking scheduler is resolved at startup.
/// </summary>
public interface IAutomationMasterSwitch
{
    bool AllowExecution { get; }
}

/// <summary>Whether a lease refusal stops the run or only skips its item.</summary>
internal enum AutomationLeaseRefusalScope
{
    /// <summary>The run stops with the refusal's stop reason.</summary>
    Run,

    /// <summary>Only the item is skipped: anti-churn (design 08 D18). It does not count toward refusals.</summary>
    Item,
}

/// <summary>
///     One failed lease check. <see cref="StopReason" /> is null for an item-scope refusal, and for a run-scope refusal
///     whose check could not read its data, which the runner treats as a failed run: never a pass.
/// </summary>
internal sealed record AutomationLeaseRefusal(
    AutomationLeaseRefusalScope Scope,
    AutomationStopReason? StopReason,
    string Reason);

/// <summary>
///     What <see cref="DeletionAuditor.ExecuteAutomatedAsync" /> did with one automated attempt. It never throws for an
///     attempt that stopped: <see cref="Error" /> is the exception that stopped it, null for a deletion.
///     <see cref="DeleteRequestSent" /> is true once the DELETE delegate has been invoked, whatever happened after.
///     <see cref="Outcome" /> is what the auditor recorded or tried to record; a failed outcome write leaves the entry
///     Pending, which the next lease check finds.
/// </summary>
internal sealed record AutomatedAttemptResult(
    Guid AuditId,
    DeletionAuditOutcome Outcome,
    bool DeleteRequestSent,
    Exception? Error);

/// <summary>
///     The automated replacement for the session gate (design 08 section 7). Only the automation runner creates one,
///     for one execute run, pinned to the run's automation policy version, ranking run, ranking policy version and
///     limits. It is never registered in DI and never implements <see cref="IDeletionSessionGate" />.
///     <para>
///         <see cref="CheckItemAsync" /> runs before revalidation, so a run wastes no source calls;
///         <see cref="EnsureActiveAsync" /> runs in the auditor's gate slot, after revalidation and before the pending
///         entry, which is the last point at which nothing has been sent. Both run the same checks (section 7.3). A
///         check that cannot read its data is a refusal, never a pass. The reads use no cancellation token, so a stop
///         request becomes a refusal with its reason, not a failed read.
///     </para>
/// </summary>
internal sealed class AutomationRunLease
{
    public const string StoppedReason = "The automation run was asked to stop.";
    public const string PausedReason = "Automation is paused.";
    public const string PolicyChangedReason = "The automation policy changed during the run.";
    public const string MasterSwitchOffReason = AutomationText.MasterSwitchOffReason;
    public const string RankingChangedReason = "The ranking changed during the run.";
    public const string UnresolvedReason = "An earlier deletion attempt needs review.";
    public const string AlreadyDeletedReason = "This item was deleted once before; automation never deletes it again.";
    public const string MaxItemsReason = "The run reached its item limit.";
    public const string MaxBytesReason = "The run reached its byte limit.";
    public const string WrongTargetReason = "The attempt does not match the run's current item.";
    public const string UnavailableReason = "Automation could not check whether the run may continue.";

    private readonly IDeletionAuditStore _audits;
    private readonly IAutomationControlStore _control;
    private readonly Lock _gate = new();
    private readonly CancellationToken _hostStopping;
    private readonly AutomationLimits _limits;
    private readonly IAutomationMasterSwitch _masterSwitch;
    private readonly IDeletionReviewService _reviews;
    private readonly IAutomationRunControl _runControl;
    private readonly IAutomationLibrarySource _source;
    private AutomationPreviewItem? _current;
    private AutomationLeaseRefusal? _lastRefusal;
    private int _passed;
    private long _passedBytes;

    internal AutomationRunLease(
        Guid runId,
        IAutomationLibrarySource source,
        int automationPolicyVersion,
        Guid rankingRunId,
        int rankingPolicyVersion,
        AutomationLimits limits,
        CancellationToken stopToken,
        CancellationToken hostStopping,
        IAutomationControlStore control,
        IAutomationMasterSwitch masterSwitch,
        IDeletionReviewService reviews,
        IDeletionAuditStore audits,
        IAutomationRunControl runControl)
    {
        if (runId == Guid.Empty)
            throw new ArgumentException("An automation run ID is required.", nameof(runId));

        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(automationPolicyVersion);
        ArgumentNullException.ThrowIfNull(limits);

        if (limits.MaxBytesPerRun is null)
            throw new ArgumentException("An execute run needs a byte limit.", nameof(limits));

        RunId = runId;
        _source = source;
        AutomationPolicyVersion = automationPolicyVersion;
        RankingRunId = rankingRunId;
        RankingPolicyVersion = rankingPolicyVersion;
        _limits = limits;
        StopToken = stopToken;
        _hostStopping = hostStopping;
        _control = control;
        _masterSwitch = masterSwitch;
        _reviews = reviews;
        _audits = audits;
        _runControl = runControl;
    }

    public Guid RunId { get; }

    public AutomationLibrary Library => _source.Library;

    public DeletionMediaKind MediaKind => _source.MediaKind;

    public int AutomationPolicyVersion { get; }

    public Guid RankingRunId { get; }

    public int RankingPolicyVersion { get; }

    /// <summary>The run's stop token: a pause, a policy save or host shutdown cancels it.</summary>
    public CancellationToken StopToken { get; }

    /// <summary>
    ///     Checks 1 to 8 before revalidation, and makes <paramref name="item" /> the lease's current item. A refusal is
    ///     returned, never thrown; nothing is audited, because no attempt was made.
    /// </summary>
    public async Task<AutomationLeaseRefusal?> CheckItemAsync(AutomationPreviewItem item)
    {
        ArgumentNullException.ThrowIfNull(item);

        lock (_gate)
        {
            _current = item;
            _lastRefusal = null;
        }

        return await CheckAsync(item)
            .ConfigureAwait(false);
    }

    /// <summary>
    ///     The gate slot: the same checks again, because revalidation can take seconds. On a refusal it keeps the typed
    ///     refusal for <see cref="TakeLastRefusal" /> and throws <see cref="DeletionRefusedException" />, so the
    ///     auditor records a Refused entry with no DELETE sent. When it passes, the item counts toward the run's
    ///     limits.
    /// </summary>
    public async Task EnsureActiveAsync(DeletionAuditContext audit, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(audit);

        AutomationPreviewItem? current;

        lock (_gate)
            current = _current;

        AutomationLeaseRefusal? refusal;

        if (current is null ||
            audit.AutomationRunId != RunId ||
            audit.MediaKind != MediaKind ||
            audit.ManagerId != current.ManagerId)
            refusal = new(AutomationLeaseRefusalScope.Run, null, WrongTargetReason);
        else
            refusal = await CheckAsync(current)
                .ConfigureAwait(false);

        lock (_gate)
        {
            // The last thing before the pass: a stop that arrived during the reads above still refuses.
            if (refusal is null && (StopToken.IsCancellationRequested || _hostStopping.IsCancellationRequested))
                refusal = Run(_hostStopping.IsCancellationRequested
                        ? AutomationStopReason.HostStopping
                        : _runControl.RequestedStopReason ?? AutomationStopReason.HostStopping,
                    StoppedReason);

            if (refusal is null && current is not null)
            {
                _passed++;
                _passedBytes = SaturatingAdd(_passedBytes, current.ExpectedBytes);

                // One pass per item: a second gate call for the same item must check again from the start.
                _current = null;

                return;
            }

            _lastRefusal = refusal;
        }

        throw new DeletionRefusedException([refusal!.Reason]);
    }

    /// <summary>
    ///     Returns the refusal of the latest gate-slot check and clears it, so it never leaks to the next item.
    /// </summary>
    public AutomationLeaseRefusal? TakeLastRefusal()
    {
        lock (_gate)
        {
            var refusal = _lastRefusal;
            _lastRefusal = null;

            return refusal;
        }
    }

    private async Task<AutomationLeaseRefusal?> CheckAsync(AutomationPreviewItem item)
    {
        try
        {
            return await CheckCoreAsync(item)
                .ConfigureAwait(false);
        }
        catch (Exception)
        {
            // A check that cannot read its data never passes. The exception may carry source text, so it is dropped.
            return new(AutomationLeaseRefusalScope.Run, null, UnavailableReason);
        }
    }

    private async Task<AutomationLeaseRefusal?> CheckCoreAsync(AutomationPreviewItem item)
    {
        if (_hostStopping.IsCancellationRequested)
            return Run(AutomationStopReason.HostStopping, StoppedReason);

        // Persisted state first, so a stop is labelled by what changed, whatever the in-process signal says.
        var control = await _control
            .GetCurrentAsync(CancellationToken.None)
            .ConfigureAwait(false);

        if (control.Paused)
            return Run(AutomationStopReason.KillSwitch, PausedReason);

        var policy = await _source
            .GetPolicyAsync(CancellationToken.None)
            .ConfigureAwait(false);

        if (policy.Version != AutomationPolicyVersion || policy.Mode != AutomationMode.Execute)
            return Run(AutomationStopReason.PolicyChanged, PolicyChangedReason);

        // Pinned at startup, so this is defensive.
        if (!_masterSwitch.AllowExecution)
            return Run(AutomationStopReason.MasterSwitchOff, MasterSwitchOffReason);

        var rankingPolicy = await _source
            .GetRankingPolicyAsync(CancellationToken.None)
            .ConfigureAwait(false);

        var latest = await _source
            .GetLatestCompletedRunAsync(CancellationToken.None)
            .ConfigureAwait(false);

        if (rankingPolicy.Version != RankingPolicyVersion || latest?.RunId != RankingRunId)
            return Run(AutomationStopReason.RankingChanged, RankingChangedReason);

        if (StopToken.IsCancellationRequested)
            return Run(_runControl.RequestedStopReason ?? AutomationStopReason.HostStopping, StoppedReason);

        // Live attempts are dropped by the review service, so an in-flight manual delete never stops the run, and an
        // entry this run's own earlier item left Pending stops it at once.
        var unresolved = await _reviews
            .GetUnresolvedAsync(Library, CancellationToken.None)
            .ConfigureAwait(false);

        if (unresolved.Count > 0)
            return Run(AutomationStopReason.UnresolvedAttempt, UnresolvedReason);

        // A manual delete may have happened during the run.
        if (await _audits
                .HasDeletedIdentityAsync(MediaKind, item.TmdbId, item.TvdbId, CancellationToken.None)
                .ConfigureAwait(false))
            return new(AutomationLeaseRefusalScope.Item, null, AlreadyDeletedReason);

        lock (_gate)
        {
            if (_passed >= _limits.MaxItemsPerRun)
                return Run(AutomationStopReason.MaxItemsReached, MaxItemsReason);

            if (SaturatingAdd(_passedBytes, item.ExpectedBytes) > _limits.MaxBytesPerRun!.Value)
                return Run(AutomationStopReason.MaxBytesReached, MaxBytesReason);
        }

        return null;
    }

    private static AutomationLeaseRefusal Run(AutomationStopReason reason, string text) =>
        new(AutomationLeaseRefusalScope.Run, reason, text);

    private static long SaturatingAdd(long left, long right)
    {
        var sum = unchecked(left + right);

        return sum < 0
            ? long.MaxValue
            : sum;
    }
}
