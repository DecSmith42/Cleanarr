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

        await using var db = await factory
            .CreateDbContextAsync(cancellationToken)
            .ConfigureAwait(false);

        db.Add(new DeletionAuditEntity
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
        });

        await db
            .SaveChangesAsync(cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task CompleteAsync(
        Guid id,
        DeletionAuditOutcome outcome,
        DeletionFailureCategory? failureCategory,
        DateTimeOffset completedUtc,
        CancellationToken cancellationToken = default)
    {
        if (outcome == DeletionAuditOutcome.Pending)
            throw new ArgumentOutOfRangeException(nameof(outcome), outcome, "A completed outcome is required.");

        await using var db = await factory
            .CreateDbContextAsync(cancellationToken)
            .ConfigureAwait(false);

        var pending = nameof(DeletionAuditOutcome.Pending);
        var outcomeName = outcome.ToString();
        var categoryName = failureCategory?.ToString();

        // A single conditional UPDATE keeps the pending-to-final transition atomic and one-way.
        var updated = await db
            .Set<DeletionAuditEntity>()
            .Where(a => a.Id == id && a.Outcome == pending)
            .ExecuteUpdateAsync(setters => setters
                    .SetProperty(a => a.Outcome, outcomeName)
                    .SetProperty(a => a.FailureCategory, categoryName)
                    .SetProperty(a => a.CompletedUtc, completedUtc),
                cancellationToken)
            .ConfigureAwait(false);

        if (updated != 1)
            throw new InvalidOperationException($"Deletion audit entry '{id}' does not exist or is not pending.");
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
            .OrderByDescending(a => a.AttemptedUtc)
            .ThenByDescending(a => a.Sequence)
            .Take(limit)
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

    /// <summary>
    ///     The SQL form of <see cref="DeletionAttemptResolution.MayNeedReview" />: Pending, or Failed with the DELETE
    ///     sent. Keep the two in step.
    /// </summary>
    private static IQueryable<DeletionAuditEntity> MayNeedReview(CleanarrDbContext db)
    {
        var pending = nameof(DeletionAuditOutcome.Pending);
        var failed = nameof(DeletionAuditOutcome.Failed);

        return db
            .Set<DeletionAuditEntity>()
            .Where(a => a.Outcome == pending || (a.Outcome == failed && a.DeleteRequestSent));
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

        return entities
            .Select(entity => ToEntry(entity) with
            {
                Review = reviews.TryGetValue(entity.Id, out var review)
                    ? new DeletionAuditReview(review.AuditId,
                        Enum.Parse<DeletionAuditResolution>(review.Resolution),
                        review.ReviewedUtc)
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
        };
}
