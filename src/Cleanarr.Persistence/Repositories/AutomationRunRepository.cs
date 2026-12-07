using Cleanarr.Application.Automation;
using Cleanarr.Application.Deletion;
using Cleanarr.Domain.Automation;

namespace Cleanarr.Persistence.Repositories;

/// <summary>
///     EF Core/SQLite-backed <see cref="IAutomationRunStore" />. Each call uses its own context. A run row changes only
///     from Running to a final status, once, by a conditional UPDATE; items, acknowledgements and skipped runs are
///     insert only.
/// </summary>
public sealed class AutomationRunRepository(IDbContextFactory<CleanarrDbContext> factory) : IAutomationRunStore
{
    private static readonly string Running = nameof(AutomationRunStatus.Running);

    public async Task<Guid> StartRunAsync(AutomationRunStart start, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(start);

        var entity = ToEntity(start, AutomationRunStatus.Running);

        await InsertAsync(entity, cancellationToken)
            .ConfigureAwait(false);

        return entity.Id;
    }

    public async Task<Guid> RecordSkippedAsync(
        AutomationRunStart start,
        AutomationSkipReason reason,
        string? skipDetail = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(start);

        if (!Enum.IsDefined(reason) || reason is AutomationSkipReason.ModeOff or AutomationSkipReason.CoolDown)
            throw new ArgumentOutOfRangeException(nameof(reason), reason, "This skip reason is never recorded.");

        if (skipDetail is { Length: > 500 })
            throw new ArgumentOutOfRangeException(nameof(skipDetail), "A skip detail is at most 500 characters.");

        var entity = ToEntity(start, AutomationRunStatus.Skipped);
        entity.SkipReason = reason.ToString();
        entity.SkipDetail = skipDetail;
        entity.CompletedUtc = start.StartedUtc;

        await InsertAsync(entity, cancellationToken)
            .ConfigureAwait(false);

        return entity.Id;
    }

    public async Task AddItemAsync(
        Guid runId,
        AutomationRunItemRecord item,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(item);
        ArgumentOutOfRangeException.ThrowIfNegative(item.Position);

        if (!Enum.IsDefined(item.Outcome) || !Enum.IsDefined(item.MediaKind))
            throw new ArgumentOutOfRangeException(nameof(item), "Unknown item outcome or media kind.");

        await using var db = await factory
            .CreateDbContextAsync(cancellationToken)
            .ConfigureAwait(false);

        var exists = await db
            .Set<AutomationRunEntity>()
            .AnyAsync(r => r.Id == runId, cancellationToken)
            .ConfigureAwait(false);

        if (!exists)
            throw new AutomationRunStoreException("The automation run does not exist.");

        db.Add(new AutomationRunItemEntity
        {
            RunId = runId,
            Position = item.Position,
            MediaKind = item.MediaKind.ToString(),
            ManagerId = item.ManagerId,
            TmdbId = item.TmdbId,
            TvdbId = item.TvdbId,
            Title = item.Title,
            ExpectedBytes = item.ExpectedBytes,
            CumulativeExpectedBytes = item.CumulativeExpectedBytes,
            RankingScore = item.RankingScore,
            Outcome = item.Outcome.ToString(),
            DeletionAuditId = item.DeletionAuditId,
            FreeBytesAfter = item.FreeBytesAfter,
            ProjectedFreeBytesAfter = item.ProjectedFreeBytesAfter,
            RecordedUtc = item.RecordedUtc,
            Reasons = item
                .Reasons
                .Select((reason, index) => new AutomationRunItemReasonEntity
                {
                    RunId = runId,
                    Position = item.Position,
                    Index = index,
                    Reason = reason,
                })
                .ToList(),
        });

        try
        {
            await db
                .SaveChangesAsync(cancellationToken)
                .ConfigureAwait(false);
        }
        catch (DbUpdateException exception) when (SqliteErrors.IsConstraintViolation(exception))
        {
            // The (RunId, Position) primary key keeps one row per planned item.
            throw new AutomationRunStoreException("This automation run item is already recorded.");
        }
    }

    public async Task CompleteRunAsync(
        Guid runId,
        AutomationRunStatus status,
        AutomationStopReason? stopReason,
        AutomationSkipReason? skipReason,
        long? endFreeBytes,
        DateTimeOffset completedUtc,
        CancellationToken cancellationToken = default)
    {
        if (!Enum.IsDefined(status) || status is AutomationRunStatus.Running or AutomationRunStatus.Skipped)
            throw new ArgumentOutOfRangeException(nameof(status),
                status,
                "A run completes with a final status other than Skipped.");

        if (stopReason is { } stop && !Enum.IsDefined(stop))
            throw new ArgumentOutOfRangeException(nameof(stopReason), stop, "Unknown stop reason.");

        if (skipReason is { } skip && !Enum.IsDefined(skip))
            throw new ArgumentOutOfRangeException(nameof(skipReason), skip, "Unknown skip reason.");

        await using var db = await factory
            .CreateDbContextAsync(cancellationToken)
            .ConfigureAwait(false);

        // The counts and the status change commit together, so a completed run always matches its items.
        await using var transaction = await db
            .Database
            .BeginTransactionAsync(cancellationToken)
            .ConfigureAwait(false);

        var (itemsDeleted, expectedBytesDeleted) = await CountDeletedAsync(db, runId, cancellationToken)
            .ConfigureAwait(false);

        var statusName = status.ToString();
        var stopName = stopReason?.ToString();
        var skipName = skipReason?.ToString();

        var updated = await db
            .Set<AutomationRunEntity>()
            .Where(r => r.Id == runId && r.Status == Running)
            .ExecuteUpdateAsync(setters => setters
                    .SetProperty(r => r.Status, statusName)
                    .SetProperty(r => r.StopReason, stopName)
                    .SetProperty(r => r.SkipReason, skipName)
                    .SetProperty(r => r.EndFreeBytes, endFreeBytes)
                    .SetProperty(r => r.CompletedUtc, completedUtc)
                    .SetProperty(r => r.ItemsDeleted, itemsDeleted)
                    .SetProperty(r => r.ExpectedBytesDeleted, expectedBytesDeleted),
                cancellationToken)
            .ConfigureAwait(false);

        if (updated != 1)
            throw new AutomationRunStoreException("The automation run does not exist or is not running.");

        await transaction
            .CommitAsync(cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task<int> MarkInterruptedAsync(DateTimeOffset utc, CancellationToken cancellationToken = default)
    {
        await using var db = await factory
            .CreateDbContextAsync(cancellationToken)
            .ConfigureAwait(false);

        var interrupted = nameof(AutomationRunStatus.Interrupted);

        // One transaction, so each interrupted run's totals match the items it recorded before the process stopped.
        await using var transaction = await db
            .Database
            .BeginTransactionAsync(cancellationToken)
            .ConfigureAwait(false);

        var runIds = await db
            .Set<AutomationRunEntity>()
            .Where(r => r.Status == Running)
            .Select(r => r.Id)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        var swept = 0;

        foreach (var runId in runIds)
        {
            var (itemsDeleted, expectedBytesDeleted) = await CountDeletedAsync(db, runId, cancellationToken)
                .ConfigureAwait(false);

            swept += await db
                .Set<AutomationRunEntity>()
                .Where(r => r.Id == runId && r.Status == Running)
                .ExecuteUpdateAsync(setters => setters
                        .SetProperty(r => r.Status, interrupted)
                        .SetProperty(r => r.CompletedUtc, utc)
                        .SetProperty(r => r.ItemsDeleted, itemsDeleted)
                        .SetProperty(r => r.ExpectedBytesDeleted, expectedBytesDeleted),
                    cancellationToken)
                .ConfigureAwait(false);
        }

        await transaction
            .CommitAsync(cancellationToken)
            .ConfigureAwait(false);

        return swept;
    }

    /// <summary>
    ///     Counts a run's Deleted (execute) or WouldDelete (dry run) items and their expected bytes. The byte sum
    ///     saturates, like the planner's, so a corrupt row cannot wrap the total negative.
    /// </summary>
    private static async Task<(int Items, long ExpectedBytes)> CountDeletedAsync(
        CleanarrDbContext db,
        Guid runId,
        CancellationToken cancellationToken)
    {
        var counted = new[]
        {
            nameof(AutomationItemOutcome.Deleted),
            nameof(AutomationItemOutcome.WouldDelete),
        };

        var deletedBytes = await db
            .Set<AutomationRunItemEntity>()
            .Where(i => i.RunId == runId && counted.Contains(i.Outcome))
            .Select(i => i.ExpectedBytes)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        var expectedBytes = deletedBytes.Aggregate(0L,
            (sum, bytes) => bytes > long.MaxValue - sum
                ? long.MaxValue
                : sum + Math.Max(0, bytes));

        return (deletedBytes.Count, expectedBytes);
    }

    public async Task<DateTimeOffset?> GetLastStartAsync(
        AutomationLibrary library,
        AutomationMode mode,
        CancellationToken cancellationToken = default)
    {
        await using var db = await factory
            .CreateDbContextAsync(cancellationToken)
            .ConfigureAwait(false);

        var libraryName = library.ToString();
        var modeName = mode.ToString();
        var skipped = nameof(AutomationRunStatus.Skipped);

        var latest = await db
            .Set<AutomationRunEntity>()
            .AsNoTracking()
            .Where(r => r.Library == libraryName && r.Mode == modeName && r.Status != skipped)
            .OrderByDescending(r => r.StartedUtc)
            .Select(r => (DateTimeOffset?)r.StartedUtc)
            .FirstOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);

        return latest;
    }

    public async Task<IReadOnlyList<AutomationRunRecord>> GetUnacknowledgedBlockingRunsAsync(
        AutomationLibrary library,
        CancellationToken cancellationToken = default)
    {
        await using var db = await factory
            .CreateDbContextAsync(cancellationToken)
            .ConfigureAwait(false);

        var libraryName = library.ToString();
        var execute = nameof(AutomationMode.Execute);
        var stopped = nameof(AutomationRunStatus.Stopped);

        var blockingStatuses = new[]
        {
            nameof(AutomationRunStatus.Interrupted),
            nameof(AutomationRunStatus.Failed),
            nameof(AutomationRunStatus.Running),
        };

        var latchingReasons = AutomationStopRules
            .LatchingReasons
            .Select(reason => reason.ToString())
            .ToList();

        var entities = await db
            .Set<AutomationRunEntity>()
            .AsNoTracking()
            .Where(r => r.Library == libraryName && r.Mode == execute)
            .Where(r => blockingStatuses.Contains(r.Status) ||
                        (r.Status == stopped && r.StopReason != null && latchingReasons.Contains(r.StopReason)))
            .Where(r => !db
                .Set<AutomationRunReviewEntity>()
                .Any(review => review.RunId == r.Id))
            .OrderBy(r => r.Sequence)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        return entities
            .Select(entity => ToRecord(entity, null))
            .ToList();
    }

    public async Task AcknowledgeAsync(Guid runId, DateTimeOffset utc, CancellationToken cancellationToken = default)
    {
        await using var db = await factory
            .CreateDbContextAsync(cancellationToken)
            .ConfigureAwait(false);

        await using var transaction = await db
            .Database
            .BeginTransactionAsync(cancellationToken)
            .ConfigureAwait(false);

        var exists = await db
            .Set<AutomationRunEntity>()
            .AnyAsync(r => r.Id == runId, cancellationToken)
            .ConfigureAwait(false);

        if (!exists)
            throw new AutomationRunStoreException("The automation run does not exist.");

        var acknowledged = await db
            .Set<AutomationRunReviewEntity>()
            .AnyAsync(r => r.RunId == runId, cancellationToken)
            .ConfigureAwait(false);

        if (acknowledged)
            throw new AutomationRunStoreException("The automation run has already been acknowledged.");

        db.Add(new AutomationRunReviewEntity
        {
            RunId = runId,
            AcknowledgedUtc = utc,
        });

        try
        {
            await db
                .SaveChangesAsync(cancellationToken)
                .ConfigureAwait(false);
        }
        catch (DbUpdateException exception) when (SqliteErrors.IsConstraintViolation(exception))
        {
            throw new AutomationRunStoreException("The automation run has already been acknowledged.");
        }

        await transaction
            .CommitAsync(cancellationToken)
            .ConfigureAwait(false);
    }

    public Task<IReadOnlyList<AutomationRunRecord>> GetRecentAsync(
        int limit,
        CancellationToken cancellationToken = default) =>
        GetRecentCoreAsync(limit, null, true, cancellationToken);

    public Task<IReadOnlyList<AutomationRunRecord>> GetRecentAsync(
        int limit,
        AutomationLibrary library,
        bool includeSkipped,
        CancellationToken cancellationToken = default)
    {
        if (!Enum.IsDefined(library))
            throw new ArgumentOutOfRangeException(nameof(library));

        return GetRecentCoreAsync(limit, library, includeSkipped, cancellationToken);
    }

    private async Task<IReadOnlyList<AutomationRunRecord>> GetRecentCoreAsync(
        int limit,
        AutomationLibrary? library,
        bool includeSkipped,
        CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(limit);

        await using var db = await factory
            .CreateDbContextAsync(cancellationToken)
            .ConfigureAwait(false);

        var query = db
            .Set<AutomationRunEntity>()
            .AsNoTracking();

        if (library is { } only)
        {
            var name = only.ToString();
            query = query.Where(r => r.Library == name);
        }

        if (!includeSkipped)
        {
            const string skipped = nameof(AutomationRunStatus.Skipped);
            query = query.Where(r => r.Status != skipped);
        }

        var entities = await query
            .OrderByDescending(r => r.StartedUtc)
            .ThenByDescending(r => r.Sequence)
            .Take(limit)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        var ids = entities
            .Select(r => r.Id)
            .ToList();

        var acknowledgements = await db
            .Set<AutomationRunReviewEntity>()
            .AsNoTracking()
            .Where(r => ids.Contains(r.RunId))
            .ToDictionaryAsync(r => r.RunId, r => r.AcknowledgedUtc, cancellationToken)
            .ConfigureAwait(false);

        return entities
            .Select(entity => ToRecord(entity,
                acknowledgements.TryGetValue(entity.Id, out var acknowledgedUtc)
                    ? acknowledgedUtc
                    : null))
            .ToList();
    }

    public async Task<AutomationRunDetail?> GetAsync(Guid runId, CancellationToken cancellationToken = default)
    {
        await using var db = await factory
            .CreateDbContextAsync(cancellationToken)
            .ConfigureAwait(false);

        var run = await db
            .Set<AutomationRunEntity>()
            .AsNoTracking()
            .FirstOrDefaultAsync(r => r.Id == runId, cancellationToken)
            .ConfigureAwait(false);

        if (run is null)
            return null;

        var acknowledgement = await db
            .Set<AutomationRunReviewEntity>()
            .AsNoTracking()
            .FirstOrDefaultAsync(r => r.RunId == runId, cancellationToken)
            .ConfigureAwait(false);

        var items = await db
            .Set<AutomationRunItemEntity>()
            .AsNoTracking()
            .AsSplitQuery()
            .Include(i => i.Reasons)
            .Where(i => i.RunId == runId)
            .OrderBy(i => i.Position)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        return new(ToRecord(run, acknowledgement?.AcknowledgedUtc),
            items
                .Select(ToItem)
                .ToList());
    }

    /// <summary>
    ///     <c>CompletedUtc</c> is stored as text, which EF Core cannot compare as a time on SQLite. The SQL read filters
    ///     the status and bounds the completion time coarsely with SQLite's own date parsing: whole seconds, one second
    ///     early, and any value SQLite cannot parse kept. That bound only ever keeps a row too many, so the exact
    ///     comparison then runs in memory, and the item counts are read for the runs that remain. Skipped runs, by far
    ///     the most numerous, and runs completed more than two seconds before the window never leave the database.
    /// </summary>
    public async Task<IReadOnlyList<AutomationFinishedRun>> GetFinishedSinceAsync(
        DateTimeOffset since,
        CancellationToken cancellationToken = default)
    {
        await using var db = await factory
            .CreateDbContextAsync(cancellationToken)
            .ConfigureAwait(false);

        var skipped = nameof(AutomationRunStatus.Skipped);

        var candidates = await db
            .Set<AutomationRunEntity>()
            .FromSql(CompletedNoEarlierThan(since))
            .AsNoTracking()
            .Where(r => r.Status != Running && r.Status != skipped && r.CompletedUtc != null)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        var finished = candidates
            .Where(r => r.CompletedUtc >= since)
            .OrderBy(r => r.CompletedUtc)
            .ThenBy(r => r.Sequence)
            .ToList();

        if (finished.Count == 0)
            return [];

        var ids = finished
            .Select(r => r.Id)
            .ToList();

        var counts = await db
            .Set<AutomationRunItemEntity>()
            .AsNoTracking()
            .Where(i => ids.Contains(i.RunId))
            .GroupBy(i => new
            {
                i.RunId,
                i.Outcome,
            })
            .Select(group => new
            {
                group.Key.RunId,
                group.Key.Outcome,
                Count = group.Count(),
            })
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        var acknowledgements = await db
            .Set<AutomationRunReviewEntity>()
            .AsNoTracking()
            .Where(r => ids.Contains(r.RunId))
            .ToDictionaryAsync(r => r.RunId, r => r.AcknowledgedUtc, cancellationToken)
            .ConfigureAwait(false);

        return finished
            .Select(entity => new AutomationFinishedRun(ToRecord(entity,
                    acknowledgements.TryGetValue(entity.Id, out var acknowledgedUtc)
                        ? acknowledgedUtc
                        : null),
                counts
                    .Where(count => count.RunId == entity.Id)
                    // An outcome this version cannot read is left out rather than guessed.
                    .Select(count => (Parsed: Enum.TryParse<AutomationItemOutcome>(count.Outcome, out var outcome),
                        Outcome: outcome,
                        count.Count))
                    .Where(count => count.Parsed)
                    .ToDictionary(count => count.Outcome, count => count.Count)))
            .ToList();
    }

    /// <summary>
    ///     The run rows whose <c>CompletedUtc</c>, read by SQLite's <c>strftime('%s')</c> as whole UTC seconds (an offset
    ///     suffix applied), is no earlier than one second before <paramref name="since" />. Truncation and the spare
    ///     second make it a superset of the exact window; a value SQLite cannot parse is kept, so it is never silently
    ///     dropped.
    /// </summary>
    private static FormattableString CompletedNoEarlierThan(DateTimeOffset since)
    {
        var bound = since.ToUnixTimeSeconds() - 1;

        return $"""
                SELECT * FROM "AutomationRuns"
                WHERE "CompletedUtc" IS NOT NULL
                  AND (strftime('%s', "CompletedUtc") IS NULL
                       OR CAST(strftime('%s', "CompletedUtc") AS INTEGER) >= {bound})
                """;
    }

    private async Task InsertAsync(AutomationRunEntity entity, CancellationToken cancellationToken)
    {
        await using var db = await factory
            .CreateDbContextAsync(cancellationToken)
            .ConfigureAwait(false);

        db.Add(entity);

        await db
            .SaveChangesAsync(cancellationToken)
            .ConfigureAwait(false);
    }

    private static AutomationRunEntity ToEntity(AutomationRunStart start, AutomationRunStatus status)
    {
        if (!Enum.IsDefined(start.Library) || !Enum.IsDefined(start.Mode) || !Enum.IsDefined(start.Trigger))
            throw new ArgumentOutOfRangeException(nameof(start), "Unknown library, mode or trigger.");

        ArgumentOutOfRangeException.ThrowIfNegative(start.ItemsPlanned);

        return new()
        {
            // A caller-chosen ID lets the runner register the run as in progress before its Running row exists.
            Id = start.Id is { } id && id != Guid.Empty
                ? id
                : Guid.NewGuid(),
            Library = start.Library.ToString(),
            Mode = start.Mode.ToString(),
            Trigger = start.Trigger.ToString(),
            Status = status.ToString(),
            Warnings = start.Warnings.ToString(),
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

    private static AutomationRunRecord ToRecord(AutomationRunEntity entity, DateTimeOffset? acknowledgedUtc) =>
        new()
        {
            Id = entity.Id,
            Library = Enum.Parse<AutomationLibrary>(entity.Library),
            Mode = Enum.Parse<AutomationMode>(entity.Mode),
            Trigger = Enum.Parse<AutomationRunTrigger>(entity.Trigger),
            Status = Enum.Parse<AutomationRunStatus>(entity.Status),
            StopReason = entity.StopReason is null
                ? null
                : Enum.Parse<AutomationStopReason>(entity.StopReason),
            SkipReason = entity.SkipReason is null
                ? null
                : Enum.Parse<AutomationSkipReason>(entity.SkipReason),
            SkipDetail = entity.SkipDetail,
            Warnings = Enum.Parse<AutomationRunWarnings>(entity.Warnings),
            AutomationPolicyVersion = entity.AutomationPolicyVersion,
            RankingRunId = entity.RankingRunId,
            RankingPolicyVersion = entity.RankingPolicyVersion,
            MaxItemsPerRun = entity.MaxItemsPerRun,
            MaxBytesPerRun = entity.MaxBytesPerRun,
            TargetFreeBytes = entity.TargetFreeBytes,
            StartedUtc = entity.StartedUtc,
            CompletedUtc = entity.CompletedUtc,
            StartFreeBytes = entity.StartFreeBytes,
            StartTotalBytes = entity.StartTotalBytes,
            StartMeasuredUtc = entity.StartMeasuredUtc,
            EndFreeBytes = entity.EndFreeBytes,
            ItemsPlanned = entity.ItemsPlanned,
            ItemsDeleted = entity.ItemsDeleted,
            ExpectedBytesDeleted = entity.ExpectedBytesDeleted,
            AcknowledgedUtc = acknowledgedUtc,
        };

    private static AutomationRunItemRecord ToItem(AutomationRunItemEntity entity) =>
        new()
        {
            Position = entity.Position,
            MediaKind = Enum.Parse<DeletionMediaKind>(entity.MediaKind),
            ManagerId = entity.ManagerId,
            TmdbId = entity.TmdbId,
            TvdbId = entity.TvdbId,
            Title = entity.Title,
            ExpectedBytes = entity.ExpectedBytes,
            CumulativeExpectedBytes = entity.CumulativeExpectedBytes,
            RankingScore = entity.RankingScore,
            Outcome = Enum.Parse<AutomationItemOutcome>(entity.Outcome),
            DeletionAuditId = entity.DeletionAuditId,
            FreeBytesAfter = entity.FreeBytesAfter,
            ProjectedFreeBytesAfter = entity.ProjectedFreeBytesAfter,
            RecordedUtc = entity.RecordedUtc,
            Reasons = entity
                .Reasons
                .OrderBy(r => r.Index)
                .Select(r => r.Reason)
                .ToList(),
        };
}
