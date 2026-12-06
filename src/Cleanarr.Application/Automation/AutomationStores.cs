namespace Cleanarr.Application.Automation;

/// <summary>
///     The versioned movie automation policy, insert only. Implemented by infrastructure; it never shares a table or
///     version sequence with <see cref="ITvAutomationPolicyStore" />.
/// </summary>
public interface IMovieAutomationPolicyStore
{
    /// <summary>The highest saved version, or <see cref="AutomationPolicySettings.Default" /> saved as version 1.</summary>
    Task<AutomationPolicySettings> GetCurrentAsync(CancellationToken cancellationToken = default);

    /// <summary>Validates <paramref name="policy" /> and inserts it as a new version, which it returns.</summary>
    Task<AutomationPolicySettings> SaveNewVersionAsync(
        AutomationPolicySettings policy,
        CancellationToken cancellationToken = default);

    /// <summary>Up to <paramref name="limit" /> versions, newest first.</summary>
    Task<IReadOnlyList<AutomationPolicySettings>> GetHistoryAsync(
        int limit,
        CancellationToken cancellationToken = default);
}

/// <summary>The versioned TV automation policy: the same shape as the movie store, with its own table.</summary>
public interface ITvAutomationPolicyStore
{
    /// <inheritdoc cref="IMovieAutomationPolicyStore.GetCurrentAsync" />
    Task<AutomationPolicySettings> GetCurrentAsync(CancellationToken cancellationToken = default);

    /// <inheritdoc cref="IMovieAutomationPolicyStore.SaveNewVersionAsync" />
    Task<AutomationPolicySettings> SaveNewVersionAsync(
        AutomationPolicySettings policy,
        CancellationToken cancellationToken = default);

    /// <inheritdoc cref="IMovieAutomationPolicyStore.GetHistoryAsync" />
    Task<IReadOnlyList<AutomationPolicySettings>> GetHistoryAsync(
        int limit,
        CancellationToken cancellationToken = default);
}

/// <summary>The global kill switch's current state. With no event saved, automation is not paused.</summary>
public sealed record AutomationControlState(bool Paused, DateTimeOffset? ChangedUtc)
{
    public static AutomationControlState NotPaused { get; } = new(false, null);
}

/// <summary>
///     One kill-switch event as stored, with the state of the event before it, so a reader can tell a change from a
///     row that repeats the previous state. <see cref="PreviousPaused" /> is null for the first event ever saved.
/// </summary>
public sealed record AutomationControlEvent(long Sequence, bool Paused, DateTimeOffset ChangedUtc, bool? PreviousPaused)
{
    /// <summary>Whether the event changed the state. With no earlier event, the state before it was not paused.</summary>
    public bool IsChange =>
        Paused != (PreviousPaused ?? false);
}

/// <summary>The global kill switch, kept as an append-only event log. The latest event is the current state.</summary>
public interface IAutomationControlStore
{
    Task<AutomationControlState> GetCurrentAsync(CancellationToken cancellationToken = default);

    Task SetPausedAsync(bool paused, DateTimeOffset changedUtc, CancellationToken cancellationToken = default);

    /// <summary>
    ///     The events whose <c>ChangedUtc</c> is at or after <paramref name="since" />, in sequence order, each with the
    ///     state of the event before it (design 10 section 6.1).
    /// </summary>
    Task<IReadOnlyList<AutomationControlEvent>> GetEventsSinceAsync(
        DateTimeOffset since,
        CancellationToken cancellationToken = default);
}

/// <summary>
///     The values one run is pinned to when it starts, and its start measurement. A skipped run may lack the ranking and
///     measurement values.
/// </summary>
public sealed record AutomationRunStart
{
    /// <summary>
    ///     The run's ID when the caller chooses it, so the run can be registered as in progress before its Running row
    ///     is saved; null lets the store assign one.
    /// </summary>
    public Guid? Id { get; init; }

    public required AutomationLibrary Library { get; init; }

    /// <summary>The effective mode: a manual dry-run is DryRun whatever the policy says.</summary>
    public required AutomationMode Mode { get; init; }

    public required AutomationRunTrigger Trigger { get; init; }

    public required DateTimeOffset StartedUtc { get; init; }

    public required int AutomationPolicyVersion { get; init; }

    public Guid? RankingRunId { get; init; }

    public int? RankingPolicyVersion { get; init; }

    /// <summary>The limits that applied, copied so history shows them after the policy changes.</summary>
    public required int MaxItemsPerRun { get; init; }

    public long? MaxBytesPerRun { get; init; }

    public long? TargetFreeBytes { get; init; }

    public long? StartFreeBytes { get; init; }

    public long? StartTotalBytes { get; init; }

    public DateTimeOffset? StartMeasuredUtc { get; init; }

    public int ItemsPlanned { get; init; }

    public AutomationRunWarnings Warnings { get; init; }
}

/// <summary>One planned item's record. Execute items link to their deletion audit entry by value.</summary>
public sealed record AutomationRunItemRecord
{
    public required int Position { get; init; }

    public required DeletionMediaKind MediaKind { get; init; }

    /// <summary>The Radarr movie ID or Sonarr series ID.</summary>
    public required int ManagerId { get; init; }

    public int? TmdbId { get; init; }

    public int? TvdbId { get; init; }

    public string? Title { get; init; }

    public required long ExpectedBytes { get; init; }

    public required long CumulativeExpectedBytes { get; init; }

    public required double RankingScore { get; init; }

    public required AutomationItemOutcome Outcome { get; init; }

    public Guid? DeletionAuditId { get; init; }

    /// <summary>Execute: the free bytes measured after the deletion.</summary>
    public long? FreeBytesAfter { get; init; }

    /// <summary>Dry run: the projected free bytes after the item. Never a measurement.</summary>
    public long? ProjectedFreeBytesAfter { get; init; }

    public required DateTimeOffset RecordedUtc { get; init; }

    /// <summary>Dry-run refusal reasons. Execute items keep theirs on the linked audit entry.</summary>
    public IReadOnlyList<string> Reasons { get; init; } = [];
}

/// <summary>One automation run as stored.</summary>
public sealed record AutomationRunRecord
{
    public required Guid Id { get; init; }

    public required AutomationLibrary Library { get; init; }

    public required AutomationMode Mode { get; init; }

    public required AutomationRunTrigger Trigger { get; init; }

    public required AutomationRunStatus Status { get; init; }

    public AutomationStopReason? StopReason { get; init; }

    public AutomationSkipReason? SkipReason { get; init; }

    /// <summary>The preview workflow's withheld reason for a skipped run: code-authored text, never source text.</summary>
    public string? SkipDetail { get; init; }

    public AutomationRunWarnings Warnings { get; init; }

    public required int AutomationPolicyVersion { get; init; }

    public Guid? RankingRunId { get; init; }

    public int? RankingPolicyVersion { get; init; }

    public required int MaxItemsPerRun { get; init; }

    public long? MaxBytesPerRun { get; init; }

    public long? TargetFreeBytes { get; init; }

    public required DateTimeOffset StartedUtc { get; init; }

    public DateTimeOffset? CompletedUtc { get; init; }

    public long? StartFreeBytes { get; init; }

    public long? StartTotalBytes { get; init; }

    public DateTimeOffset? StartMeasuredUtc { get; init; }

    public long? EndFreeBytes { get; init; }

    public int ItemsPlanned { get; init; }

    /// <summary>Items Deleted (execute) or WouldDelete (dry run), counted when the run completed.</summary>
    public int ItemsDeleted { get; init; }

    /// <summary>The expected bytes of those items, from the ranking.</summary>
    public long ExpectedBytesDeleted { get; init; }

    /// <summary>When an admin acknowledged the run; null when nobody has.</summary>
    public DateTimeOffset? AcknowledgedUtc { get; init; }
}

/// <summary>One run with its items, in plan order.</summary>
public sealed record AutomationRunDetail(AutomationRunRecord Run, IReadOnlyList<AutomationRunItemRecord> Items);

/// <summary>A finished run with the number of its items per outcome. An outcome with no item is absent.</summary>
public sealed record AutomationFinishedRun(
    AutomationRunRecord Run,
    IReadOnlyDictionary<AutomationItemOutcome, int> OutcomeCounts)
{
    /// <summary>The number of items with <paramref name="outcome" />.</summary>
    public int Count(AutomationItemOutcome outcome) =>
        OutcomeCounts.TryGetValue(outcome, out var count)
            ? count
            : 0;
}

/// <summary>A run-store change that is not allowed. The message is fixed text and names no media.</summary>
public sealed class AutomationRunStoreException(string message) : InvalidOperationException(message);

/// <summary>
///     Persists automation runs and their items. Rows are insert only, except that a Running row moves once to a final
///     status, and the startup sweep moves every Running row to Interrupted.
/// </summary>
public interface IAutomationRunStore
{
    /// <summary>Saves the run's write-ahead Running row and returns its ID.</summary>
    Task<Guid> StartRunAsync(AutomationRunStart start, CancellationToken cancellationToken = default);

    /// <summary>
    ///     Inserts one item. Throws <see cref="AutomationRunStoreException" /> when the run does not exist or the
    ///     position is already recorded.
    /// </summary>
    Task AddItemAsync(Guid runId, AutomationRunItemRecord item, CancellationToken cancellationToken = default);

    /// <summary>
    ///     Moves a Running run to <paramref name="status" />, once, counting its Deleted or WouldDelete items in the
    ///     same transaction. Throws <see cref="AutomationRunStoreException" /> when the run does not exist or is not
    ///     Running, and <see cref="ArgumentOutOfRangeException" /> for a status that is not final or is Skipped (a run
    ///     skipped before planning is saved with <see cref="RecordSkippedAsync" />). A skip reason may still accompany
    ///     another final status, for a run that started and then found nothing to plan.
    /// </summary>
    Task CompleteRunAsync(
        Guid runId,
        AutomationRunStatus status,
        AutomationStopReason? stopReason,
        AutomationSkipReason? skipReason,
        long? endFreeBytes,
        DateTimeOffset completedUtc,
        CancellationToken cancellationToken = default);

    /// <summary>
    ///     Saves a run that was skipped before planning, already final. <see cref="AutomationSkipReason.ModeOff" /> and
    ///     <see cref="AutomationSkipReason.CoolDown" /> are never recorded and throw.
    /// </summary>
    Task<Guid> RecordSkippedAsync(
        AutomationRunStart start,
        AutomationSkipReason reason,
        string? skipDetail = null,
        CancellationToken cancellationToken = default);

    /// <summary>
    ///     Startup sweep: every Running row becomes Interrupted, with its totals counted from the items it recorded, as
    ///     <see cref="CompleteRunAsync" /> counts them. Returns how many rows changed.
    /// </summary>
    Task<int> MarkInterruptedAsync(DateTimeOffset utc, CancellationToken cancellationToken = default);

    /// <summary>
    ///     The latest start of a run of <paramref name="mode" /> for the library that counts toward the cool-down:
    ///     every status except Skipped. A Running row counts too, so a run left Running by a failed write can never
    ///     shorten the gap.
    /// </summary>
    Task<DateTimeOffset?> GetLastStartAsync(
        AutomationLibrary library,
        AutomationMode mode,
        CancellationToken cancellationToken = default);

    /// <summary>
    ///     Execute runs of the library with no acknowledgement whose status is Interrupted, Failed or Running, or
    ///     Stopped with a reason for which <see cref="AutomationStopRules.Latches" /> is true. Runs are serialized by the
    ///     scheduler lock, so the runner sees no Running row of its own here; readers outside that lock must drop the
    ///     run that is in progress.
    /// </summary>
    Task<IReadOnlyList<AutomationRunRecord>> GetUnacknowledgedBlockingRunsAsync(
        AutomationLibrary library,
        CancellationToken cancellationToken = default);

    /// <summary>
    ///     Appends the acknowledgement of a run. Throws <see cref="AutomationRunStoreException" /> when the run does not
    ///     exist or was already acknowledged.
    /// </summary>
    Task AcknowledgeAsync(Guid runId, DateTimeOffset utc, CancellationToken cancellationToken = default);

    /// <summary>Up to <paramref name="limit" /> runs, newest first.</summary>
    Task<IReadOnlyList<AutomationRunRecord>> GetRecentAsync(int limit, CancellationToken cancellationToken = default);

    /// <summary>
    ///     Up to <paramref name="limit" /> runs of one library, newest first, with Skipped runs left out unless
    ///     <paramref name="includeSkipped" />. Unlike the bounded history, other libraries' and skipped runs never push
    ///     an older run out of the result.
    /// </summary>
    Task<IReadOnlyList<AutomationRunRecord>> GetRecentAsync(
        int limit,
        AutomationLibrary library,
        bool includeSkipped,
        CancellationToken cancellationToken = default);

    /// <summary>One run with its items, or null.</summary>
    Task<AutomationRunDetail?> GetAsync(Guid runId, CancellationToken cancellationToken = default);

    /// <summary>
    ///     Runs with a final status other than Skipped whose <see cref="AutomationRunRecord.CompletedUtc" /> is at or
    ///     after <paramref name="since" />, oldest completion first, each with its item counts per outcome (design 10
    ///     section 6.1).
    /// </summary>
    Task<IReadOnlyList<AutomationFinishedRun>> GetFinishedSinceAsync(
        DateTimeOffset since,
        CancellationToken cancellationToken = default);
}
