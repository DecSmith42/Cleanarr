using Cleanarr.Application.Deletion;

namespace Cleanarr.Persistence.Repositories;

/// <summary>
///     EF Core/SQLite-backed, append-only deletion audit trail. Each call uses its own context so audit writes from
///     concurrent Blazor circuits never share change tracking.
/// </summary>
public sealed class DeletionAuditRepository(IDbContextFactory<CleanarrDbContext> factory) : IDeletionAuditStore
{
    public async Task AddAsync(DeletionAuditEntry entry, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(entry);

        // Steps exist only through the write-ahead, so their states start where the transitions expect them.
        if (entry.Steps.Count > 0)
            throw new ArgumentException("An entry with steps is saved with AddWithStepsAsync.", nameof(entry));

        await using var db = await factory
            .CreateDbContextAsync(cancellationToken)
            .ConfigureAwait(false);

        db.Add(ToEntity(entry));

        await db
            .SaveChangesAsync(cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task AddWithStepsAsync(DeletionAuditEntry entry, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(entry);

        if (entry.Outcome != DeletionAuditOutcome.Pending ||
            entry.DeleteRequestSent ||
            entry.CompletedUtc is not null ||
            entry.Steps.Count == 0 ||
            entry.Steps.Any(step => step.State != DeletionStepState.Planned || !HasValidShape(step)) ||
            !entry
                .Steps
                .Select(step => step.Position)
                .SequenceEqual(Enumerable.Range(0, entry.Steps.Count)))
            throw new ArgumentException(
                "A write-ahead is a Pending entry with no DELETE sent and every step Planned, in position order.",
                nameof(entry));

        await using var db = await factory
            .CreateDbContextAsync(cancellationToken)
            .ConfigureAwait(false);

        // One SaveChanges is one transaction: the entry and every step land together, or nothing does.
        db.Add(ToEntity(entry));

        await db
            .SaveChangesAsync(cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task MarkStepSentAsync(
        Guid auditId,
        int position,
        DateTimeOffset updatedUtc,
        CancellationToken cancellationToken = default)
    {
        await using var db = await factory
            .CreateDbContextAsync(cancellationToken)
            .ConfigureAwait(false);

        await using var transaction = await db
            .Database
            .BeginTransactionAsync(cancellationToken)
            .ConfigureAwait(false);

        var pending = nameof(DeletionAuditOutcome.Pending);
        var planned = nameof(DeletionStepState.Planned);
        var sent = nameof(DeletionStepState.Sent);
        var deleteFile = nameof(DeletionStepKind.DeleteEpisodeFile);

        var isFileStep = await db
            .Set<DeletionAuditStepEntity>()
            .AnyAsync(s => s.AuditId == auditId && s.Position == position && s.Kind == deleteFile,
                cancellationToken)
            .ConfigureAwait(false);

        // The first file step sets the flag, one way; a later file step finds it already set and leaves it.
        if (isFileStep)
            await db
                .Set<DeletionAuditEntity>()
                .Where(a => a.Id == auditId && a.Outcome == pending && !a.DeleteRequestSent)
                .ExecuteUpdateAsync(setters => setters.SetProperty(a => a.DeleteRequestSent, true),
                    cancellationToken)
                .ConfigureAwait(false);

        var updated = await db
            .Set<DeletionAuditStepEntity>()
            .Where(s => s.AuditId == auditId && s.Position == position && s.State == planned)
            .Where(s => db
                .Set<DeletionAuditEntity>()
                .Any(a => a.Id == s.AuditId && a.Outcome == pending && (a.DeleteRequestSent || !isFileStep)))
            .ExecuteUpdateAsync(setters => setters
                    .SetProperty(s => s.State, sent)
                    .SetProperty(s => s.UpdatedUtc, updatedUtc),
                cancellationToken)
            .ConfigureAwait(false);

        if (updated != 1)
            throw new InvalidOperationException(
                $"Step {position} of deletion audit entry '{auditId}' is not a planned step of a pending entry.");

        await transaction
            .CommitAsync(cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task RecordStepResultAsync(
        Guid auditId,
        int position,
        DeletionStepState state,
        DeletionFailureCategory? failureCategory,
        DateTimeOffset updatedUtc,
        CancellationToken cancellationToken = default)
    {
        if (state is not (DeletionStepState.Succeeded
            or DeletionStepState.AlreadyAbsent
            or DeletionStepState.Failed
            or DeletionStepState.Unknown))
            throw new ArgumentOutOfRangeException(nameof(state), state, "A step result is required.");

        await using var db = await factory
            .CreateDbContextAsync(cancellationToken)
            .ConfigureAwait(false);

        var sent = nameof(DeletionStepState.Sent);
        var stateName = state.ToString();
        var categoryName = failureCategory?.ToString();

        var updated = await db
            .Set<DeletionAuditStepEntity>()
            .Where(s => s.AuditId == auditId && s.Position == position && s.State == sent)
            .ExecuteUpdateAsync(setters => setters
                    .SetProperty(s => s.State, stateName)
                    .SetProperty(s => s.FailureCategory, categoryName)
                    .SetProperty(s => s.UpdatedUtc, updatedUtc),
                cancellationToken)
            .ConfigureAwait(false);

        if (updated != 1)
            throw new InvalidOperationException(
                $"Step {position} of deletion audit entry '{auditId}' does not exist or is not sent.");
    }

    public async Task<int> MarkStepsNotAttemptedAsync(
        Guid auditId,
        int fromPosition,
        DeletionFailureCategory? failureCategory,
        DateTimeOffset updatedUtc,
        CancellationToken cancellationToken = default)
    {
        await using var db = await factory
            .CreateDbContextAsync(cancellationToken)
            .ConfigureAwait(false);

        var planned = nameof(DeletionStepState.Planned);
        var notAttempted = nameof(DeletionStepState.NotAttempted);
        var categoryName = failureCategory?.ToString();

        return await db
            .Set<DeletionAuditStepEntity>()
            .Where(s => s.AuditId == auditId && s.Position >= fromPosition && s.State == planned)
            .ExecuteUpdateAsync(setters => setters
                    .SetProperty(s => s.State, notAttempted)
                    .SetProperty(s => s.FailureCategory, categoryName)
                    .SetProperty(s => s.UpdatedUtc, updatedUtc),
                cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task CompleteStepsAsync(
        Guid id,
        DeletionAuditOutcome outcome,
        DeletionFailureCategory? failureCategory,
        DeletionPostCheck? postCheck,
        DateTimeOffset completedUtc,
        CancellationToken cancellationToken = default)
    {
        if (outcome is not (DeletionAuditOutcome.Deleted or DeletionAuditOutcome.Incomplete
            or DeletionAuditOutcome.Failed))
            throw new ArgumentOutOfRangeException(nameof(outcome),
                outcome,
                "A stepped attempt completes as Deleted, Incomplete, or Failed.");

        await using var db = await factory
            .CreateDbContextAsync(cancellationToken)
            .ConfigureAwait(false);

        var pending = nameof(DeletionAuditOutcome.Pending);
        var outcomeName = outcome.ToString();
        var categoryName = failureCategory?.ToString();
        var remaining = postCheck?.RemainingFileCount;
        var added = postCheck?.NewFileCount;

        var updated = await db
            .Set<DeletionAuditEntity>()
            .Where(a => a.Id == id && a.Outcome == pending && a.Steps.Any())
            .ExecuteUpdateAsync(setters => setters
                    .SetProperty(a => a.Outcome, outcomeName)
                    .SetProperty(a => a.FailureCategory, categoryName)
                    .SetProperty(a => a.PostCheckRemainingFileCount, remaining)
                    .SetProperty(a => a.PostCheckNewFileCount, added)
                    .SetProperty(a => a.CompletedUtc, completedUtc),
                cancellationToken)
            .ConfigureAwait(false);

        if (updated != 1)
            throw new InvalidOperationException(
                $"Deletion audit entry '{id}' does not exist, has no steps, or is not pending.");
    }

    public async Task CompleteRefusedAsync(
        Guid id,
        DeletionFailureCategory failureCategory,
        string reason,
        DateTimeOffset completedUtc,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);

        await using var db = await factory
            .CreateDbContextAsync(cancellationToken)
            .ConfigureAwait(false);

        await using var transaction = await db
            .Database
            .BeginTransactionAsync(cancellationToken)
            .ConfigureAwait(false);

        var pending = nameof(DeletionAuditOutcome.Pending);
        var refused = nameof(DeletionAuditOutcome.Refused);
        var categoryName = failureCategory.ToString();

        // Only while no file DELETE was sent: once one was, the attempt may have deleted something.
        var updated = await db
            .Set<DeletionAuditEntity>()
            .Where(a => a.Id == id && a.Outcome == pending && !a.DeleteRequestSent && a.Steps.Any())
            .ExecuteUpdateAsync(setters => setters
                    .SetProperty(a => a.Outcome, refused)
                    .SetProperty(a => a.FailureCategory, categoryName)
                    .SetProperty(a => a.CompletedUtc, completedUtc),
                cancellationToken)
            .ConfigureAwait(false);

        if (updated != 1)
            throw new InvalidOperationException(
                $"Deletion audit entry '{id}' does not exist, has no steps, is not pending, or sent a file DELETE.");

        db.Add(new DeletionAuditReasonEntity
        {
            AuditId = id,
            Position = 0,
            Reason = reason,
        });

        await db
            .SaveChangesAsync(cancellationToken)
            .ConfigureAwait(false);

        await transaction
            .CommitAsync(cancellationToken)
            .ConfigureAwait(false);
    }

    /// <summary>
    ///     A file step names one positive file ID and no episode count; an unmonitor step has a positive episode count
    ///     and no file. <see cref="MarkStepSentAsync" /> decides the DeleteRequestSent flag from the kind, so it must be
    ///     one this version knows.
    /// </summary>
    private static bool HasValidShape(DeletionAuditStep step) =>
        step.Kind switch
        {
            DeletionStepKind.DeleteEpisodeFile => step.EpisodeFileId is > 0 && step.EpisodeCount is null &&
                                                  step.SizeBytes is null or >= 0,
            DeletionStepKind.UnmonitorEpisodes => step.EpisodeCount is > 0 && step.EpisodeFileId is null &&
                                                  step.SizeBytes is null,
            _ => false,
        };

    /// <summary>
    ///     Reads a stored member name, falling back to <paramref name="fallback" /> for a value this version cannot read,
    ///     so one unreadable row never breaks the whole audit trail. Each fallback is the reading that claims the least.
    /// </summary>
    private static T ParseOr<T>(string value, T fallback)
        where T : struct, Enum =>
        Enum.TryParse<T>(value, out var parsed) && Enum.IsDefined(parsed)
            ? parsed
            : fallback;

    private static DeletionAuditEntity ToEntity(DeletionAuditEntry entry) =>
        new()
        {
            Id = entry.Id,
            MediaKind = entry.MediaKind.ToString(),
            ManagerId = entry.ManagerId,
            TmdbId = entry.TmdbId,
            TvdbId = entry.TvdbId,
            Title = entry.Title,
            Trigger = entry.Trigger.ToString(),
            AttemptedUtc = entry.AttemptedUtc,
            CompletedUtc = entry.CompletedUtc,
            RankingRunId = entry.Ranking?.RunId,
            RankingPolicyVersion = entry.Ranking?.PolicyVersion,
            RankingTotalScore = entry.Ranking?.TotalScore,
            RevalidationPolicyVersion = entry.RevalidationPolicyVersion,
            AutomationRunId = entry.AutomationRunId,
            AutomationPolicyVersion = entry.AutomationPolicyVersion,
            Outcome = entry.Outcome.ToString(),
            DeleteRequestSent = entry.DeleteRequestSent,
            FailureCategory = entry.FailureCategory?.ToString(),
            SeasonNumber = entry.SeasonNumber,
            MonitoringChoice = entry.MonitoringChoice?.ToString(),
            SonarrAutoUnmonitor = entry.SonarrAutoUnmonitor,
            RecycleBinConfigured = entry.RecycleBinConfigured,
            PostCheckRemainingFileCount = entry.PostCheckRemainingFileCount,
            PostCheckNewFileCount = entry.PostCheckNewFileCount,
            Steps = entry
                .Steps
                .Select(step => new DeletionAuditStepEntity
                {
                    AuditId = entry.Id,
                    Position = step.Position,
                    Kind = step.Kind.ToString(),
                    EpisodeFileId = step.EpisodeFileId,
                    EpisodeCount = step.EpisodeCount,
                    SizeBytes = step.SizeBytes,
                    State = step.State.ToString(),
                    FailureCategory = step.FailureCategory?.ToString(),
                    UpdatedUtc = step.UpdatedUtc,
                })
                .ToList(),
            RefusalReasons = entry
                .RefusalReasons
                .Select((reason, position) => new DeletionAuditReasonEntity
                {
                    AuditId = entry.Id,
                    Position = position,
                    Reason = reason,
                })
                .ToList(),
            Contributions = (entry.Ranking?.Contributions ?? [])
                .Select((contribution, position) => new DeletionAuditContributionEntity
                {
                    AuditId = entry.Id,
                    Position = position,
                    RuleId = contribution.RuleId,
                    DisplayName = contribution.DisplayName,
                    NormalizedValue = contribution.NormalizedValue,
                    Weight = contribution.Weight,
                    WeightedValue = contribution.WeightedValue,
                })
                .ToList(),
        };

    public async Task CompleteAsync(
        Guid id,
        DeletionAuditOutcome outcome,
        DeletionFailureCategory? failureCategory,
        DateTimeOffset completedUtc,
        CancellationToken cancellationToken = default)
    {
        // A single request either went through or failed. Refused and IdentityChanged are written straight as final
        // before anything is sent, and Incomplete belongs to stepped attempts.
        if (outcome is not (DeletionAuditOutcome.Deleted or DeletionAuditOutcome.Failed))
            throw new ArgumentOutOfRangeException(nameof(outcome), outcome, "A single request completes as Deleted or Failed.");

        await using var db = await factory
            .CreateDbContextAsync(cancellationToken)
            .ConfigureAwait(false);

        var pending = nameof(DeletionAuditOutcome.Pending);
        var outcomeName = outcome.ToString();
        var categoryName = failureCategory?.ToString();

        // A single conditional UPDATE keeps the pending-to-final transition atomic and one-way.
        var updated = await db
            .Set<DeletionAuditEntity>()
            .Where(a => a.Id == id && a.Outcome == pending && !a.Steps.Any())
            .ExecuteUpdateAsync(setters => setters
                    .SetProperty(a => a.Outcome, outcomeName)
                    .SetProperty(a => a.FailureCategory, categoryName)
                    .SetProperty(a => a.CompletedUtc, completedUtc),
                cancellationToken)
            .ConfigureAwait(false);

        if (updated != 1)
            throw new InvalidOperationException(
                $"Deletion audit entry '{id}' does not exist, has steps, or is not pending.");
    }

    public async Task<IReadOnlyList<DeletionAuditEntry>> GetRecentAsync(
        int limit,
        CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(limit);

        await using var db = await factory
            .CreateDbContextAsync(cancellationToken)
            .ConfigureAwait(false);

        var entities = await db
            .Set<DeletionAuditEntity>()
            .AsNoTracking()
            .AsSplitQuery()
            .Include(a => a.RefusalReasons)
            .Include(a => a.Contributions)
            .Include(a => a.Steps)
            .OrderByDescending(a => a.AttemptedUtc)
            .ThenByDescending(a => a.Sequence)
            .Take(limit)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        return await ToEntriesAsync(db, entities, cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<DeletionAuditEntry>> GetLatestSeasonAttemptsAsync(
        CancellationToken cancellationToken = default)
    {
        await using var db = await factory
            .CreateDbContextAsync(cancellationToken)
            .ConfigureAwait(false);

        var season = nameof(DeletionMediaKind.Season);

        // Season attempts are few, so the latest per season is picked in memory from their keys alone.
        var keys = await db
            .Set<DeletionAuditEntity>()
            .AsNoTracking()
            .Where(a => a.MediaKind == season)
            .Select(a => new
            {
                a.Id,
                a.ManagerId,
                a.SeasonNumber,
                a.AttemptedUtc,
                a.Sequence,
            })
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        var latestIds = keys
            .GroupBy(a => (a.ManagerId, a.SeasonNumber))
            .Select(group => group
                .OrderByDescending(a => a.AttemptedUtc)
                .ThenByDescending(a => a.Sequence)
                .First()
                .Id)
            .ToList();

        if (latestIds.Count == 0)
            return [];

        var entities = await db
            .Set<DeletionAuditEntity>()
            .AsNoTracking()
            .AsSplitQuery()
            .Include(a => a.RefusalReasons)
            .Include(a => a.Contributions)
            .Include(a => a.Steps)
            .Where(a => latestIds.Contains(a.Id))
            .OrderByDescending(a => a.AttemptedUtc)
            .ThenByDescending(a => a.Sequence)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        return await ToEntriesAsync(db, entities, cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<DeletionAuditEntry>> GetUnresolvedSentAttemptsAsync(
        IReadOnlySet<DeletionMediaKind>? kinds,
        CancellationToken cancellationToken = default)
    {
        await using var db = await factory
            .CreateDbContextAsync(cancellationToken)
            .ConfigureAwait(false);

        var kindNames = kinds?
            .Select(kind => kind.ToString())
            .ToList();

        var entities = await MayNeedReview(db)
            .Where(a => kindNames == null || kindNames.Contains(a.MediaKind))
            .Where(a => !db
                .Set<DeletionAuditReviewEntity>()
                .Any(r => r.AuditId == a.Id))
            .AsNoTracking()
            .AsSplitQuery()
            .Include(a => a.RefusalReasons)
            .Include(a => a.Contributions)
            .Include(a => a.Steps)
            .OrderBy(a => a.AttemptedUtc)
            .ThenBy(a => a.Sequence)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        return await ToEntriesAsync(db, entities, cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task<DeletionChangedTargets> GetSentSinceAsync(
        DateTimeOffset since,
        IReadOnlySet<DeletionMediaKind> kinds,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(kinds);

        await using var db = await factory
            .CreateDbContextAsync(cancellationToken)
            .ConfigureAwait(false);

        var kindNames = kinds
            .Select(kind => kind.ToString())
            .ToList();

        var pending = nameof(DeletionAuditOutcome.Pending);

        // Only the rows that can count; the time comparison runs in memory, after the read.
        var rows = await db
            .Set<DeletionAuditEntity>()
            .AsNoTracking()
            .Where(a => kindNames.Contains(a.MediaKind) && (a.Outcome == pending || a.DeleteRequestSent))
            .Select(a => new
            {
                a.ManagerId,
                a.Outcome,
                a.DeleteRequestSent,
                a.CompletedUtc,
                ReviewedUtc = db
                    .Set<DeletionAuditReviewEntity>()
                    .Where(r => r.AuditId == a.Id)
                    .Select(r => (DateTimeOffset?)r.ReviewedUtc)
                    .FirstOrDefault(),
            })
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        return DeletionChanges.Classify(rows.Select(row => new DeletionAttemptChange(row.ManagerId,
                // An outcome this version cannot read counts as Pending, so it can only exclude more.
                Enum.TryParse<DeletionAuditOutcome>(row.Outcome, out var outcome)
                    ? outcome
                    : DeletionAuditOutcome.Pending,
                row.DeleteRequestSent,
                row.CompletedUtc,
                row.ReviewedUtc)),
            since);
    }

    public async Task<bool> HasDeletedIdentityAsync(
        DeletionMediaKind kind,
        int? tmdbId,
        int? tvdbId,
        CancellationToken cancellationToken = default)
    {
        if (tmdbId is null && tvdbId is null)
            return false;

        await using var db = await factory
            .CreateDbContextAsync(cancellationToken)
            .ConfigureAwait(false);

        var kindName = kind.ToString();
        var deleted = nameof(DeletionAuditOutcome.Deleted);
        var confirmedDeleted = nameof(DeletionAuditResolution.ConfirmedDeleted);

        return await db
            .Set<DeletionAuditEntity>()
            .Where(a => a.MediaKind == kindName)
            .Where(a => (tmdbId != null && a.TmdbId == tmdbId) || (tvdbId != null && a.TvdbId == tvdbId))
            .Where(a => a.Outcome == deleted ||
                        db
                            .Set<DeletionAuditReviewEntity>()
                            .Any(r => r.AuditId == a.Id && r.Resolution == confirmedDeleted))
            .AnyAsync(cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task AddReviewAsync(DeletionAuditReview review, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(review);

        if (!Enum.IsDefined(review.Resolution))
            throw new ArgumentOutOfRangeException(nameof(review), review.Resolution, "Unknown review resolution.");

        await using var db = await factory
            .CreateDbContextAsync(cancellationToken)
            .ConfigureAwait(false);

        // One transaction for the check and the insert, so a review can only land on an entry that needed one.
        await using var transaction = await db
            .Database
            .BeginTransactionAsync(cancellationToken)
            .ConfigureAwait(false);

        var needsReview = await MayNeedReview(db)
            .AnyAsync(a => a.Id == review.AuditId, cancellationToken)
            .ConfigureAwait(false);

        if (!needsReview)
            throw new DeletionReviewRejectedException(
                "This deletion attempt does not exist or its outcome needs no review.");

        var reviewed = await db
            .Set<DeletionAuditReviewEntity>()
            .AnyAsync(r => r.AuditId == review.AuditId, cancellationToken)
            .ConfigureAwait(false);

        if (reviewed)
            throw new DeletionReviewRejectedException("This deletion attempt has already been reviewed.");

        db.Add(new DeletionAuditReviewEntity
        {
            AuditId = review.AuditId,
            ReviewedUtc = review.ReviewedUtc,
            Resolution = review.Resolution.ToString(),
        });

        try
        {
            await db
                .SaveChangesAsync(cancellationToken)
                .ConfigureAwait(false);
        }
        catch (DbUpdateException exception) when (SqliteErrors.IsConstraintViolation(exception))
        {
            // The primary key allows one review per entry; a concurrent review got there first.
            throw new DeletionReviewRejectedException("This deletion attempt has already been reviewed.");
        }

        await transaction
            .CommitAsync(cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task AddFollowUpAsync(DeletionAuditFollowUp followUp, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(followUp);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(followUp.PolicyVersion);

        var kind = DeletionFollowUpCodes.Kind(followUp.Kind);

        await using var db = await factory
            .CreateDbContextAsync(cancellationToken)
            .ConfigureAwait(false);

        // One transaction for the check and the insert, so a row can only follow a recorded movie or series deletion.
        await using var transaction = await db
            .Database
            .BeginTransactionAsync(cancellationToken)
            .ConfigureAwait(false);

        var deleted = nameof(DeletionAuditOutcome.Deleted);
        var movie = nameof(DeletionMediaKind.Movie);
        var series = nameof(DeletionMediaKind.Series);

        var follows = await db
            .Set<DeletionAuditEntity>()
            .AnyAsync(a => a.Id == followUp.AuditEntryId &&
                           a.Outcome == deleted &&
                           (a.MediaKind == movie || a.MediaKind == series),
                cancellationToken)
            .ConfigureAwait(false);

        if (!follows)
            throw new InvalidOperationException(
                $"Deletion audit entry '{followUp.AuditEntryId}' is not a deleted movie or series entry.");

        db.Add(new DeletionAuditFollowUpEntity
        {
            AuditEntryId = followUp.AuditEntryId,
            Kind = kind,
            State = DeletionFollowUpCodes.State(SeerrClearState.Planned),
            PolicyVersion = followUp.PolicyVersion,
            PlannedUtc = followUp.PlannedUtc,
        });

        try
        {
            await db
                .SaveChangesAsync(cancellationToken)
                .ConfigureAwait(false);
        }
        catch (DbUpdateException exception) when (SqliteErrors.IsConstraintViolation(exception))
        {
            // The primary key allows one row per entry and kind.
            throw new InvalidOperationException(
                $"Deletion audit entry '{followUp.AuditEntryId}' already has a follow-up of this kind.");
        }

        await transaction
            .CommitAsync(cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task MarkFollowUpSentAsync(
        Guid auditEntryId,
        DeletionFollowUpKind kind,
        int seerrMediaId,
        DateTimeOffset sentUtc,
        CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(seerrMediaId);

        var kindCode = DeletionFollowUpCodes.Kind(kind);
        var planned = DeletionFollowUpCodes.State(SeerrClearState.Planned);
        var sent = DeletionFollowUpCodes.State(SeerrClearState.Sent);

        await using var db = await factory
            .CreateDbContextAsync(cancellationToken)
            .ConfigureAwait(false);

        var updated = await db
            .Set<DeletionAuditFollowUpEntity>()
            .Where(f => f.AuditEntryId == auditEntryId && f.Kind == kindCode && f.State == planned)
            .ExecuteUpdateAsync(setters => setters
                    .SetProperty(f => f.State, sent)
                    .SetProperty(f => f.SeerrMediaId, seerrMediaId)
                    .SetProperty(f => f.SentUtc, sentUtc),
                cancellationToken)
            .ConfigureAwait(false);

        if (updated != 1)
            throw new InvalidOperationException(
                $"The follow-up of deletion audit entry '{auditEntryId}' is not planned.");
    }

    public async Task CompleteFollowUpAsync(
        Guid auditEntryId,
        DeletionFollowUpKind kind,
        SeerrClearState expectedState,
        SeerrClearResult result,
        DateTimeOffset completedUtc,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(result);

        if (!result.IsValidFrom(expectedState))
            throw new ArgumentException($"A follow-up cannot move from {expectedState} to {result.State}.",
                nameof(result));

        var kindCode = DeletionFollowUpCodes.Kind(kind);
        var expected = DeletionFollowUpCodes.State(expectedState);
        var state = DeletionFollowUpCodes.State(result.State);
        var reason = DeletionFollowUpCodes.Reason(result.Reason);
        var category = DeletionFollowUpCodes.Category(result.FailureCategory);

        await using var db = await factory
            .CreateDbContextAsync(cancellationToken)
            .ConfigureAwait(false);

        var updated = await db
            .Set<DeletionAuditFollowUpEntity>()
            .Where(f => f.AuditEntryId == auditEntryId && f.Kind == kindCode && f.State == expected)
            .ExecuteUpdateAsync(setters => setters
                    .SetProperty(f => f.State, state)
                    .SetProperty(f => f.Reason, reason)
                    .SetProperty(f => f.FailureCategory, category)
                    .SetProperty(f => f.CompletedUtc, completedUtc),
                cancellationToken)
            .ConfigureAwait(false);

        if (updated != 1)
            throw new InvalidOperationException(
                $"The follow-up of deletion audit entry '{auditEntryId}' is not {expectedState}.");
    }

    /// <summary>
    ///     The SQL form of <see cref="DeletionAttemptResolution.MayNeedReview" />: Pending, Incomplete, or Failed with
    ///     the DELETE sent. Keep the two in step.
    /// </summary>
    private static IQueryable<DeletionAuditEntity> MayNeedReview(CleanarrDbContext db)
    {
        var pending = nameof(DeletionAuditOutcome.Pending);
        var incomplete = nameof(DeletionAuditOutcome.Incomplete);
        var failed = nameof(DeletionAuditOutcome.Failed);

        return db
            .Set<DeletionAuditEntity>()
            .Where(a => a.Outcome == pending ||
                        a.Outcome == incomplete ||
                        (a.Outcome == failed && a.DeleteRequestSent));
    }

    private static async Task<IReadOnlyList<DeletionAuditEntry>> ToEntriesAsync(
        CleanarrDbContext db,
        List<DeletionAuditEntity> entities,
        CancellationToken cancellationToken)
    {
        if (entities.Count == 0)
            return [];

        var ids = entities
            .Select(a => a.Id)
            .ToList();

        var reviews = await db
            .Set<DeletionAuditReviewEntity>()
            .AsNoTracking()
            .Where(r => ids.Contains(r.AuditId))
            .ToDictionaryAsync(r => r.AuditId, cancellationToken)
            .ConfigureAwait(false);

        var seerrClear = DeletionFollowUpCodes.ClearSeerrMediaRecord;

        var clears = await db
            .Set<DeletionAuditFollowUpEntity>()
            .AsNoTracking()
            .Where(f => ids.Contains(f.AuditEntryId) && f.Kind == seerrClear)
            .ToDictionaryAsync(f => f.AuditEntryId, cancellationToken)
            .ConfigureAwait(false);

        return entities
            .Select(entity => ToEntry(entity) with
            {
                Review = reviews.TryGetValue(entity.Id, out var review)
                    ? new DeletionAuditReview(review.AuditId,
                        Enum.Parse<DeletionAuditResolution>(review.Resolution),
                        review.ReviewedUtc)
                    : null,
                SeerrClear = clears.TryGetValue(entity.Id, out var clear)
                    ? DeletionFollowUpCodes.ToSummary(clear)
                    : null,
            })
            .ToList();
    }

    private static DeletionAuditEntry ToEntry(DeletionAuditEntity entity) =>
        new()
        {
            Id = entity.Id,
            MediaKind = Enum.Parse<DeletionMediaKind>(entity.MediaKind),
            ManagerId = entity.ManagerId,
            TmdbId = entity.TmdbId,
            TvdbId = entity.TvdbId,
            Title = entity.Title,
            Trigger = Enum.Parse<DeletionTrigger>(entity.Trigger),
            AttemptedUtc = entity.AttemptedUtc,
            CompletedUtc = entity.CompletedUtc,
            Ranking = entity.RankingRunId is { } runId && entity.RankingPolicyVersion is { } policyVersion
                ? new()
                {
                    RunId = runId,
                    PolicyVersion = policyVersion,
                    TotalScore = entity.RankingTotalScore,
                    Contributions = entity
                        .Contributions
                        .OrderBy(c => c.Position)
                        .Select(c => new DeletionAuditScoreContribution(c.RuleId,
                            c.DisplayName,
                            c.NormalizedValue,
                            c.Weight,
                            c.WeightedValue))
                        .ToList(),
                }
                : null,
            RevalidationPolicyVersion = entity.RevalidationPolicyVersion,
            AutomationRunId = entity.AutomationRunId,
            AutomationPolicyVersion = entity.AutomationPolicyVersion,
            Outcome = Enum.Parse<DeletionAuditOutcome>(entity.Outcome),
            DeleteRequestSent = entity.DeleteRequestSent,
            FailureCategory = entity.FailureCategory is null
                ? null
                : Enum.Parse<DeletionFailureCategory>(entity.FailureCategory),
            RefusalReasons = entity
                .RefusalReasons
                .OrderBy(r => r.Position)
                .Select(r => r.Reason)
                .ToList(),
            SeasonNumber = entity.SeasonNumber,
            MonitoringChoice = entity.MonitoringChoice is not null &&
                               Enum.TryParse<DeletionMonitoringChoice>(entity.MonitoringChoice, out var choice) &&
                               Enum.IsDefined(choice)
                ? choice
                : null,
            SonarrAutoUnmonitor = entity.SonarrAutoUnmonitor,
            RecycleBinConfigured = entity.RecycleBinConfigured,
            PostCheckRemainingFileCount = entity.PostCheckRemainingFileCount,
            PostCheckNewFileCount = entity.PostCheckNewFileCount,
            Steps = entity
                .Steps
                .OrderBy(s => s.Position)
                .Select(s => new DeletionAuditStep
                {
                    Position = s.Position,
                    // An unknown kind reads as a file step and an unknown state as Sent: the step may have deleted
                    // a file, and its result is unknown.
                    Kind = ParseOr(s.Kind, DeletionStepKind.DeleteEpisodeFile),
                    EpisodeFileId = s.EpisodeFileId,
                    EpisodeCount = s.EpisodeCount,
                    SizeBytes = s.SizeBytes,
                    State = ParseOr(s.State, DeletionStepState.Sent),
                    FailureCategory = s.FailureCategory is null
                        ? null
                        : ParseOr(s.FailureCategory, DeletionFailureCategory.Unexpected),
                    UpdatedUtc = s.UpdatedUtc,
                })
                .ToList(),
        };
}
