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

        return entities
            .Select(ToEntry)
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
