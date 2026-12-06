using Cleanarr.Application.Automation;
using Cleanarr.Application.Deletion;
using Cleanarr.Application.Ranking;
using Cleanarr.Application.Storage;
using Cleanarr.Application.Tests.Deletion;
using Cleanarr.Domain.Automation;
using Cleanarr.Domain.Time;
using Microsoft.Extensions.Logging.Abstractions;

namespace Cleanarr.Application.Tests.Automation;

internal static class AutomationTestData
{
    public const long GiB = 1024L * 1024 * 1024;

    public static readonly DateTimeOffset Now = new(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);

    /// <summary>A valid dry-run policy: up to five items, 100 GiB per run, a 60 GiB target, approved against v3.</summary>
    public static AutomationPolicySettings DryRunPolicy() =>
        new()
        {
            Version = 1,
            CreatedUtc = Now.AddDays(-1),
            Mode = AutomationMode.DryRun,
            Limits = new()
            {
                MaxItemsPerRun = 5,
                MaxBytesPerRun = 100 * GiB,
            },
            TargetFreeBytes = 60 * GiB,
            ApprovedRankingPolicyVersion = 3,
        };

    public static AutomationRankingPolicy RankingPolicy() =>
        new(3, 100 * GiB, TimeSpan.FromDays(7), TimeSpan.FromHours(1));

    public static RankingRunRecord CleanRun(DateTimeOffset? startedUtc = null) =>
        new()
        {
            RunId = Guid.NewGuid(),
            StartedUtc = startedUtc ?? Now.AddMinutes(-30),
            CompletedUtc = (startedUtc ?? Now.AddMinutes(-30)).AddMinutes(10),
            Status = RankingRunStatus.Completed,
            PolicyVersion = 3,
            Failures = [],
        };

    public static StorageMeasurement Measurement(long freeBytes = 50 * GiB, DateTimeOffset? asOfUtc = null) =>
        new()
        {
            FreeBytes = freeBytes,
            TotalBytes = 1_000 * GiB,
            AsOfUtc = asOfUtc ?? Now.AddMinutes(-1),
        };

    public static AutomationPreviewItem Movie(int id, long bytes = 4 * GiB, double score = 10) =>
        new(new MoviePlanKey(id, 600 + id), id, 600 + id, null, $"Synthetic movie {id}", bytes, score);

    /// <summary>An available preview of three 4 GiB movies (IDs 1 to 3) measured at 50 GiB free.</summary>
    public static AutomationPreview Preview(params AutomationPreviewItem[] items) =>
        new()
        {
            IsAvailable = true,
            FreeBytes = 50 * GiB,
            TotalBytes = 1_000 * GiB,
            AsOfUtc = Now.AddMinutes(-1),
            Items = items.Length == 0
                ? [Movie(1), Movie(2), Movie(3)]
                : items,
        };

    public static RankingRunSourceFailure Failure(
        string source,
        SourceFailureSeverity severity = SourceFailureSeverity.Blocking) =>
        new()
        {
            Source = source,
            ErrorMessage = "Synthetic failure.",
            OccurredUtc = Now.AddMinutes(-25),
            Severity = severity,
        };
}

/// <summary>A clock whose time a test sets.</summary>
internal sealed class MutableClock(DateTimeOffset utcNow) : IClock
{
    public DateTimeOffset UtcNow { get; set; } = utcNow;
}

internal sealed class FixedVolumeModeIndicator(bool configured) : IVolumeModeIndicator
{
    public bool IsVolumeModeConfigured => configured;
}

internal sealed class FixedMasterSwitch(bool allowExecution) : IAutomationMasterSwitch
{
    public bool AllowExecution { get; set; } = allowExecution;
}

/// <summary>
///     The application's unresolved-attempt read over an in-memory audit store: the store's raw rows, less Pending rows
///     held by a live attempt, as <c>DeletionReviewService</c> filters them.
/// </summary>
internal sealed class StoreDeletionReviewService(MemoryDeletionAuditStore store, ILiveDeletionAttempts live)
    : IDeletionReviewService
{
    public Exception? Failure { get; set; }

    public async Task<IReadOnlyList<DeletionAuditEntry>> GetUnresolvedAsync(
        AutomationLibrary? library = null,
        CancellationToken cancellationToken = default)
    {
        if (Failure is not null)
            throw Failure;

        var entries = await store.GetUnresolvedSentAttemptsAsync(library is { } value
                ? DeletionAttemptResolution.KindsFor(value)
                : null,
            cancellationToken);

        var snapshot = live.Snapshot();

        return [.. entries.Where(entry => entry.Outcome != DeletionAuditOutcome.Pending || !snapshot.Contains(entry.Id))];
    }

    public Task<IReadOnlyDictionary<Guid, DeletionReviewHint>> GetHintsAsync(
        IReadOnlyList<DeletionAuditEntry> entries,
        CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    public Task ReviewAsync(
        Guid auditId,
        DeletionAuditResolution resolution,
        CancellationToken cancellationToken = default) =>
        store.AddReviewAsync(new(auditId, resolution, AutomationTestData.Now), cancellationToken);
}

/// <summary>
///     An executor that runs each attempt through the real <see cref="DeletionAuditor.ExecuteAutomatedAsync" />, with the
///     fake source's revalidator and a DELETE that is counted and, by default, succeeds. It stands in for a management
///     service's automated entry point, so the runner, the lease and the auditor are tested together.
/// </summary>
internal sealed class AuditingExecutor(FakeAutomationSource source, Func<DeletionAuditor> auditor) : IAutomationExecutor
{
    private readonly Lock _gate = new();

    public AutomationLibrary Library => source.Library;

    public List<int> Deletes { get; } = [];

    public int Calls { get; private set; }

    /// <summary>Decides each DELETE once it is sent; completes by default.</summary>
    public Func<AutomationPreviewItem, Task> DeleteHandler { get; set; } = _ => Task.CompletedTask;

    public List<AutomatedAttemptResult> Results { get; } = [];

    public async Task<AutomatedAttemptResult> DeleteAsync(AutomationPreviewItem item, AutomationRunLease lease)
    {
        lock (_gate)
            Calls++;

        var audit = new DeletionAuditContext(source.MediaKind, item.ManagerId, lease.RunId, lease.AutomationPolicyVersion)
        {
            TmdbId = item.TmdbId,
            TvdbId = item.TvdbId,
            Title = item.Title,
            Ranking = new()
            {
                RunId = lease.RankingRunId,
                PolicyVersion = lease.RankingPolicyVersion,
                TotalScore = item.Score,
            },
            RevalidationPolicyVersion = lease.RankingPolicyVersion,
        };

        var result = await auditor()
            .ExecuteAutomatedAsync(audit,
                lease,
                token => source.RevalidateAsync(item, audit, token),
                () =>
                {
                    lock (_gate)
                        Deletes.Add(item.ManagerId);

                    return DeleteHandler(item);
                });

        lock (_gate)
            Results.Add(result);

        return result;
    }
}

/// <summary>An executor a dry-run must never call.</summary>
internal sealed class ThrowingExecutor(AutomationLibrary library) : IAutomationExecutor
{
    public AutomationLibrary Library => library;

    public int Calls { get; private set; }

    public Task<AutomatedAttemptResult> DeleteAsync(AutomationPreviewItem item, AutomationRunLease lease)
    {
        Calls++;

        throw new InvalidOperationException("A dry-run must never call an executor.");
    }
}

/// <summary>An in-memory kill switch that counts its reads and can fail them.</summary>
internal sealed class MemoryAutomationControlStore : IAutomationControlStore
{
    private readonly Lock _gate = new();
    private AutomationControlState _state = AutomationControlState.NotPaused;

    public int Reads { get; private set; }

    /// <summary>Reads after this many successful reads throw.</summary>
    public int? FailAfterReads { get; set; }

    public List<(bool Paused, DateTimeOffset ChangedUtc)> Events { get; } = [];

    public Task<AutomationControlState> GetCurrentAsync(CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            if (FailAfterReads is { } limit && Reads >= limit)
                return Task.FromException<AutomationControlState>(new InvalidOperationException("Synthetic read."));

            Reads++;

            return Task.FromResult(_state);
        }
    }

    public Task SetPausedAsync(bool paused, DateTimeOffset changedUtc, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            Events.Add((paused, changedUtc));
            _state = new(paused, changedUtc);
        }

        return Task.CompletedTask;
    }

    /// <summary>Events in insertion order; an event's sequence is its position plus one, as the table numbers them.</summary>
    public Task<IReadOnlyList<AutomationControlEvent>> GetEventsSinceAsync(
        DateTimeOffset since,
        CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            var result = new List<AutomationControlEvent>();

            for (var index = 0; index < Events.Count; index++)
            {
                if (Events[index].ChangedUtc < since)
                    continue;

                result.Add(new(index + 1,
                    Events[index].Paused,
                    Events[index].ChangedUtc,
                    index == 0
                        ? null
                        : Events[index - 1].Paused));
            }

            return Task.FromResult<IReadOnlyList<AutomationControlEvent>>(result);
        }
    }
}

/// <summary>
///     An in-memory <see cref="IAutomationRunStore" /> that keeps the repository's contract: runs move from Running to a
///     final status once, item positions are unique, ModeOff and CoolDown are never recorded, the cool-down ignores
///     Skipped rows and counts Running ones, and recent runs come newest first.
/// </summary>
internal sealed class MemoryAutomationRunStore : IAutomationRunStore
{
    private readonly Lock _gate = new();
    private readonly List<AutomationRunRecord> _runs = [];
    private readonly Dictionary<Guid, List<AutomationRunItemRecord>> _items = [];

    public Exception? StartFailure { get; set; }

    public Exception? MarkInterruptedFailure { get; set; }

    /// <summary>Awaited at the start of every sweep.</summary>
    public Func<Task>? OnMarkInterrupted { get; set; }

    public int MarkInterruptedCalls { get; private set; }

    public int StartCalls { get; private set; }

    /// <summary>Runs inside every StartRunAsync, before the Running row is saved.</summary>
    public Action<AutomationRunStart>? OnStartRun { get; set; }

    public IReadOnlyList<AutomationRunRecord> Runs
    {
        get
        {
            lock (_gate)
                return [.. _runs];
        }
    }

    public AutomationRunRecord SingleRun() =>
        Assert.Single(Runs);

    public IReadOnlyList<AutomationRunItemRecord> Items(Guid runId)
    {
        lock (_gate)
            return _items.TryGetValue(runId, out var items)
                ? [.. items.OrderBy(item => item.Position)]
                : [];
    }

    /// <summary>Adds a finished run directly, for cool-down and query tests.</summary>
    public AutomationRunRecord Seed(AutomationRunRecord run, params AutomationRunItemRecord[] items)
    {
        lock (_gate)
        {
            _runs.Add(run);
            _items[run.Id] = [.. items];
        }

        return run;
    }

    public Task<Guid> StartRunAsync(AutomationRunStart start, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            StartCalls++;
            OnStartRun?.Invoke(start);

            if (StartFailure is not null)
                return Task.FromException<Guid>(StartFailure);

            var run = ToRecord(start, AutomationRunStatus.Running);
            _runs.Add(run);
            _items[run.Id] = [];

            return Task.FromResult(run.Id);
        }
    }

    public Task AddItemAsync(Guid runId, AutomationRunItemRecord item, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            if (!_items.TryGetValue(runId, out var items))
                return Task.FromException(new AutomationRunStoreException("The automation run does not exist."));

            if (FailItemsAfter is { } limit && _items.Values.Sum(list => list.Count) >= limit)
                return Task.FromException(new InvalidOperationException("Synthetic item write failure."));

            if (FailNextItemWrites > 0)
            {
                FailNextItemWrites--;

                return Task.FromException(new InvalidOperationException("Synthetic item write failure."));
            }

            if (items.Any(existing => existing.Position == item.Position))
                return Task.FromException(new AutomationRunStoreException("Already recorded."));

            items.Add(item);
        }

        return Task.CompletedTask;
    }

    public Task CompleteRunAsync(
        Guid runId,
        AutomationRunStatus status,
        AutomationStopReason? stopReason,
        AutomationSkipReason? skipReason,
        long? endFreeBytes,
        DateTimeOffset completedUtc,
        CancellationToken cancellationToken = default)
    {
        if (status is AutomationRunStatus.Running or AutomationRunStatus.Skipped)
            return Task.FromException(new ArgumentOutOfRangeException(nameof(status)));

        if (CompleteFailure is not null)
            return Task.FromException(CompleteFailure);

        lock (_gate)
        {
            var index = _runs.FindIndex(run => run.Id == runId && run.Status == AutomationRunStatus.Running);

            if (index < 0)
                return Task.FromException(new AutomationRunStoreException("Not running."));

            var counted = _items[runId]
                .Where(item => item.Outcome is AutomationItemOutcome.Deleted or AutomationItemOutcome.WouldDelete)
                .ToList();

            _runs[index] = _runs[index] with
            {
                Status = status,
                StopReason = stopReason,
                SkipReason = skipReason,
                EndFreeBytes = endFreeBytes,
                CompletedUtc = completedUtc,
                ItemsDeleted = counted.Count,
                ExpectedBytesDeleted = counted.Sum(item => item.ExpectedBytes),
            };
        }

        return Task.CompletedTask;
    }

    public Task<Guid> RecordSkippedAsync(
        AutomationRunStart start,
        AutomationSkipReason reason,
        string? skipDetail = null,
        CancellationToken cancellationToken = default)
    {
        if (reason is AutomationSkipReason.ModeOff or AutomationSkipReason.CoolDown)
            return Task.FromException<Guid>(new ArgumentOutOfRangeException(nameof(reason)));

        lock (_gate)
        {
            var run = ToRecord(start, AutomationRunStatus.Skipped) with
            {
                SkipReason = reason,
                SkipDetail = skipDetail,
                CompletedUtc = start.StartedUtc,
            };

            _runs.Add(run);
            _items[run.Id] = [];

            return Task.FromResult(run.Id);
        }
    }

    public async Task<int> MarkInterruptedAsync(DateTimeOffset utc, CancellationToken cancellationToken = default)
    {
        lock (_gate)
            MarkInterruptedCalls++;

        if (OnMarkInterrupted is { } hook)
            await hook();

        if (MarkInterruptedFailure is not null)
            throw MarkInterruptedFailure;

        lock (_gate)
        {
            var swept = 0;

            for (var index = 0; index < _runs.Count; index++)
                if (_runs[index].Status == AutomationRunStatus.Running)
                {
                    _runs[index] = _runs[index] with
                    {
                        Status = AutomationRunStatus.Interrupted,
                        CompletedUtc = utc,
                    };

                    swept++;
                }

            return swept;
        }
    }

    public Task<DateTimeOffset?> GetLastStartAsync(
        AutomationLibrary library,
        AutomationMode mode,
        CancellationToken cancellationToken = default)
    {
        lock (_gate)
            return Task.FromResult(_runs
                .Where(run => run.Library == library && run.Mode == mode && run.Status != AutomationRunStatus.Skipped)
                .Select(run => (DateTimeOffset?)run.StartedUtc)
                .Max());
    }

    public Exception? BlockingRunsFailure { get; set; }

    public int BlockingRunReads { get; private set; }

    /// <summary>Fails every item insert from the given item count on, to simulate a run-store write failing mid-run.</summary>
    public int? FailItemsAfter { get; set; }

    /// <summary>Fails this many item inserts, the next ones first, then lets them through.</summary>
    public int FailNextItemWrites { get; set; }

    public Exception? CompleteFailure { get; set; }

    public Task<IReadOnlyList<AutomationRunRecord>> GetUnacknowledgedBlockingRunsAsync(
        AutomationLibrary library,
        CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            BlockingRunReads++;

            if (BlockingRunsFailure is not null)
                return Task.FromException<IReadOnlyList<AutomationRunRecord>>(BlockingRunsFailure);

            return Task.FromResult<IReadOnlyList<AutomationRunRecord>>(_runs
                .Where(run => run.Library == library &&
                              run.Mode == AutomationMode.Execute &&
                              run.AcknowledgedUtc is null &&
                              (run.Status is AutomationRunStatus.Interrupted or AutomationRunStatus.Failed
                                   or AutomationRunStatus.Running ||
                               (run.Status == AutomationRunStatus.Stopped &&
                                run.StopReason is { } reason &&
                                AutomationStopRules.Latches(reason))))
                .ToList());
        }
    }

    public Task AcknowledgeAsync(Guid runId, DateTimeOffset utc, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            var index = _runs.FindIndex(run => run.Id == runId);

            if (index < 0)
                return Task.FromException(new AutomationRunStoreException("The automation run does not exist."));

            if (_runs[index].AcknowledgedUtc is not null)
                return Task.FromException(new AutomationRunStoreException("Already acknowledged."));

            _runs[index] = _runs[index] with
            {
                AcknowledgedUtc = utc,
            };
        }

        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<AutomationRunRecord>> GetRecentAsync(
        int limit,
        CancellationToken cancellationToken = default)
    {
        lock (_gate)
            return Task.FromResult<IReadOnlyList<AutomationRunRecord>>(_runs
                .Select((run, index) => (Run: run, Index: index))
                .OrderByDescending(entry => entry.Run.StartedUtc)
                .ThenByDescending(entry => entry.Index)
                .Select(entry => entry.Run)
                .Take(limit)
                .ToList());
    }

    public Task<IReadOnlyList<AutomationRunRecord>> GetRecentAsync(
        int limit,
        AutomationLibrary library,
        bool includeSkipped,
        CancellationToken cancellationToken = default)
    {
        lock (_gate)
            return Task.FromResult<IReadOnlyList<AutomationRunRecord>>(_runs
                .Select((run, index) => (Run: run, Index: index))
                .Where(entry => entry.Run.Library == library &&
                                (includeSkipped || entry.Run.Status != AutomationRunStatus.Skipped))
                .OrderByDescending(entry => entry.Run.StartedUtc)
                .ThenByDescending(entry => entry.Index)
                .Select(entry => entry.Run)
                .Take(limit)
                .ToList());
    }

    public Task<AutomationRunDetail?> GetAsync(Guid runId, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            var run = _runs.FirstOrDefault(candidate => candidate.Id == runId);

            return Task.FromResult(run is null
                ? null
                : new AutomationRunDetail(run, [.. _items[runId].OrderBy(item => item.Position)]));
        }
    }

    public Task<IReadOnlyList<AutomationFinishedRun>> GetFinishedSinceAsync(
        DateTimeOffset since,
        CancellationToken cancellationToken = default)
    {
        lock (_gate)
            return Task.FromResult<IReadOnlyList<AutomationFinishedRun>>([
                .. _runs
                    .Where(run => run.Status is not (AutomationRunStatus.Running or AutomationRunStatus.Skipped) &&
                                  run.CompletedUtc >= since)
                    .OrderBy(run => run.CompletedUtc)
                    .Select(run => new AutomationFinishedRun(run,
                        (_items.TryGetValue(run.Id, out var items)
                            ? items
                            : [])
                        .GroupBy(item => item.Outcome)
                        .ToDictionary(group => group.Key, group => group.Count()))),
            ]);
    }

    private static AutomationRunRecord ToRecord(AutomationRunStart start, AutomationRunStatus status) =>
        new()
        {
            Id = start.Id ?? Guid.NewGuid(),
            Library = start.Library,
            Mode = start.Mode,
            Trigger = start.Trigger,
            Status = status,
            Warnings = start.Warnings,
            AutomationPolicyVersion = start.AutomationPolicyVersion,
            RankingRunId = start.RankingRunId,
            RankingPolicyVersion = start.RankingPolicyVersion,
            MaxItemsPerRun = start.MaxItemsPerRun,
            MaxBytesPerRun = start.MaxBytesPerRun,
            TargetFreeBytes = start.TargetFreeBytes,
            StartedUtc = start.StartedUtc,
            StartFreeBytes = start.StartFreeBytes,
            StartTotalBytes = start.StartTotalBytes,
            StartMeasuredUtc = start.StartMeasuredUtc,
            ItemsPlanned = start.ItemsPlanned,
        };
}

/// <summary>
///     A configurable <see cref="IAutomationLibrarySource" />. By default it describes a clean, fresh ranking, a valid
///     measurement and an available three-item preview, so a test changes only what it is about.
/// </summary>
internal sealed class FakeAutomationSource(AutomationLibrary library = AutomationLibrary.Movies)
    : IAutomationLibrarySource
{
    private readonly Lock _gate = new();

    public AutomationLibrary Library { get; } = library;

    public DeletionMediaKind MediaKind => Library == AutomationLibrary.Movies
        ? DeletionMediaKind.Movie
        : DeletionMediaKind.Series;

    public AutomationPolicySettings Policy { get; set; } = AutomationTestData.DryRunPolicy();

    public List<AutomationPolicySettings> SavedPolicies { get; } = [];

    public AutomationRankingPolicy RankingPolicy { get; set; } = AutomationTestData.RankingPolicy();

    public RankingRunRecord? LatestRun { get; set; }

    public RankingRunRecord? LatestCompletedRun { get; set; }

    public StorageMeasurement? Measurement { get; set; } = AutomationTestData.Measurement();

    public Exception? MeasureFailure { get; set; }

    public int MeasureCalls { get; private set; }

    public AutomationPreview Preview { get; set; } = AutomationTestData.Preview();

    public List<Guid> PreviewRunIds { get; } = [];

    public int PolicyReads { get; private set; }

    /// <summary>Runs at the start of every policy read, which is the first call of a run.</summary>
    public Func<Task>? OnGetPolicy { get; set; }

    /// <summary>Decides each revalidation; completes by default.</summary>
    public Func<AutomationPreviewItem, CancellationToken, Task> Revalidator { get; set; } =
        (_, _) => Task.CompletedTask;

    public List<(AutomationPreviewItem Item, DeletionAuditContext Audit)> Revalidations { get; } = [];

    /// <summary>Sets both the latest run and the latest completed run.</summary>
    public RankingRunRecord UseRun(RankingRunRecord run)
    {
        LatestRun = run;

        if (run.Status == RankingRunStatus.Completed)
            LatestCompletedRun = run;

        return run;
    }

    public async Task<AutomationPolicySettings> GetPolicyAsync(CancellationToken cancellationToken)
    {
        lock (_gate)
            PolicyReads++;

        if (OnGetPolicy is { } hook)
            await hook();

        return Policy;
    }

    public Task<AutomationPolicySettings> SavePolicyAsync(
        AutomationPolicySettings policy,
        CancellationToken cancellationToken)
    {
        var saved = policy with
        {
            Version = Policy.Version + 1,
            CreatedUtc = AutomationTestData.Now,
        };

        SavedPolicies.Add(saved);
        Policy = saved;

        return Task.FromResult(saved);
    }

    public Task<IReadOnlyList<AutomationPolicySettings>> GetPolicyHistoryAsync(
        int limit,
        CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<AutomationPolicySettings>>([.. SavedPolicies.AsEnumerable().Reverse().Take(limit)]);

    public Task<AutomationRankingPolicy> GetRankingPolicyAsync(CancellationToken cancellationToken) =>
        Task.FromResult(RankingPolicy);

    public Task<RankingRunRecord?> GetLatestRunAsync(CancellationToken cancellationToken) =>
        Task.FromResult(LatestRun);

    public Task<RankingRunRecord?> GetLatestCompletedRunAsync(CancellationToken cancellationToken) =>
        Task.FromResult(LatestCompletedRun);

    /// <summary>Builds the measurement when set, as a real provider reads the clock while it measures.</summary>
    public Func<StorageMeasurement?>? MeasureFactory { get; set; }

    /// <summary>Builds the preview when set, as a real workflow measures while it previews.</summary>
    public Func<AutomationPreview>? PreviewFactory { get; set; }

    public Task<StorageMeasurement?> MeasureAsync(CancellationToken cancellationToken)
    {
        MeasureCalls++;

        if (MeasureFactory is not null && MeasureFailure is null)
            return Task.FromResult(MeasureFactory());

        return MeasureFailure is null
            ? Task.FromResult(Measurement)
            : Task.FromException<StorageMeasurement?>(MeasureFailure);
    }

    public Task<AutomationPreview> PreviewAsync(Guid rankingRunId, CancellationToken cancellationToken)
    {
        PreviewRunIds.Add(rankingRunId);

        return Task.FromResult(PreviewFactory?.Invoke() ?? Preview);
    }

    public Task RevalidateAsync(
        AutomationPreviewItem item,
        DeletionAuditContext audit,
        CancellationToken cancellationToken)
    {
        lock (_gate)
            Revalidations.Add((item, audit));

        return Revalidator(item, cancellationToken);
    }
}

/// <summary>Builds an <see cref="AutomationRunner" /> over in-memory stores and one fake source per library.</summary>
internal sealed class RunnerHarness
{
    public RunnerHarness()
    {
        Movies.UseRun(AutomationTestData.CleanRun());
        Television.UseRun(AutomationTestData.CleanRun());
    }

    public FakeAutomationSource Movies { get; } = new();

    public FakeAutomationSource Television { get; } = new(AutomationLibrary.Television);

    public MemoryAutomationRunStore Runs { get; } = new();

    public MemoryAutomationControlStore Control { get; } = new();

    public AutomationRunControl RunControl { get; } = new();

    public MemoryDeletionAuditStore Audits { get; } = new();

    public bool VolumeMode { get; set; }

    public MutableClock Clock { get; } = new(AutomationTestData.Now);

    public FixedMasterSwitch MasterSwitch { get; } = new(false);

    public LiveDeletionAttempts Live { get; } = new();

    public DeletionTargetLocks Locks { get; set; } = new();

    public StoreDeletionReviewService Reviews => _reviews ??= new(Audits, Live);

    private StoreDeletionReviewService? _reviews;

    /// <summary>Executors that throw: a dry-run must never call one. Execute tests replace them.</summary>
    public IAutomationExecutor MovieExecutor { get; set; } = new ThrowingExecutor(AutomationLibrary.Movies);

    public IAutomationExecutor TelevisionExecutor { get; set; } = new ThrowingExecutor(AutomationLibrary.Television);

    /// <summary>Every settle wait, in order. The wait advances the clock instead of sleeping.</summary>
    public List<TimeSpan> Waits { get; } = [];

    /// <summary>Runs inside each settle wait, before the clock moves.</summary>
    public Func<TimeSpan, CancellationToken, Task>? OnWait { get; set; }

    public DeletionAuditor CreateAuditor() =>
        new(Audits,
            new AllowingDeletionSessionGate(),
            Locks,
            Live,
            Clock,
            NullLogger<DeletionAuditor>.Instance);

    /// <summary>Uses real auditing executors for both libraries and returns the movie one.</summary>
    public AuditingExecutor UseAuditingExecutors()
    {
        var movies = new AuditingExecutor(Movies, CreateAuditor);
        MovieExecutor = movies;
        TelevisionExecutor = new AuditingExecutor(Television, CreateAuditor);

        return movies;
    }

    public AutomationRunner CreateRunner() =>
        new([Movies, Television],
            [MovieExecutor, TelevisionExecutor],
            Runs,
            Control,
            RunControl,
            Audits,
            Reviews,
            MasterSwitch,
            new FixedVolumeModeIndicator(VolumeMode),
            Clock,
            NullLogger<AutomationRunner>.Instance)
        {
            Delay = async (delay, token) =>
            {
                Waits.Add(delay);

                if (OnWait is { } hook)
                    await hook(delay, token);

                token.ThrowIfCancellationRequested();
                Clock.UtcNow += delay;
            },
        };

    /// <summary>Runs movie automation. A scheduled run's cycle starts an hour before now by default.</summary>
    public Task<AutomationRunOutcome> RunAsync(
        AutomationRunTrigger trigger = AutomationRunTrigger.ManualDryRun,
        DateTimeOffset? cycleStartUtc = null,
        CancellationToken hostStopping = default,
        AutomationLibrary library = AutomationLibrary.Movies) =>
        CreateRunner()
            .RunAsync(library, trigger, cycleStartUtc ?? AutomationTestData.Now.AddHours(-1), hostStopping);

    /// <summary>The only recorded run and its items, in position order.</summary>
    public (AutomationRunRecord Run, IReadOnlyList<AutomationRunItemRecord> Items) Single()
    {
        var run = Runs.SingleRun();

        return (run, Runs.Items(run.Id));
    }
}
