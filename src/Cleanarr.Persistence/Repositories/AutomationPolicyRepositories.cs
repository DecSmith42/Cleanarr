using Cleanarr.Application.Automation;
using Cleanarr.Domain.Automation;

namespace Cleanarr.Persistence.Repositories;

/// <summary>
///     Insert-only automation policy versions in one table. Movies and TV each have a sealed subclass with its own
///     table and version sequence, so a movie policy can never be read as a TV policy.
/// </summary>
public abstract class AutomationPolicyRepository<TEntity>(IDbContextFactory<CleanarrDbContext> factory, IClock clock)
    where TEntity : AutomationPolicyEntity, new()
{
    public async Task<AutomationPolicySettings> GetCurrentAsync(CancellationToken cancellationToken = default)
    {
        await using var db = await factory
            .CreateDbContextAsync(cancellationToken)
            .ConfigureAwait(false);

        var entity = await db
            .Set<TEntity>()
            .AsNoTracking()
            .OrderByDescending(p => p.Version)
            .FirstOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);

        if (entity is not null)
            return ToSettings(entity);

        return await SaveDefaultIfEmptyAsync(cancellationToken)
            .ConfigureAwait(false);
    }

    /// <summary>
    ///     Saves the default as the first version, unless a version appeared since the read. The recheck and the insert
    ///     share one write transaction, so a concurrent explicit save is never superseded by a later default.
    /// </summary>
    private async Task<AutomationPolicySettings> SaveDefaultIfEmptyAsync(CancellationToken cancellationToken)
    {
        await using var db = await factory
            .CreateDbContextAsync(cancellationToken)
            .ConfigureAwait(false);

        // SQLite takes the write lock when this transaction begins, so two first reads cannot both see an empty table.
        await using var transaction = await db
            .Database
            .BeginTransactionAsync(cancellationToken)
            .ConfigureAwait(false);

        var existing = await db
            .Set<TEntity>()
            .AsNoTracking()
            .OrderByDescending(p => p.Version)
            .FirstOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);

        if (existing is not null)
            return ToSettings(existing);

        var entity = ToEntity(AutomationPolicySettings.Default);
        db.Add(entity);

        await db
            .SaveChangesAsync(cancellationToken)
            .ConfigureAwait(false);

        await transaction
            .CommitAsync(cancellationToken)
            .ConfigureAwait(false);

        return ToSettings(entity);
    }

    public async Task<AutomationPolicySettings> SaveNewVersionAsync(
        AutomationPolicySettings policy,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(policy);

        // Refuses Execute, so no stored version can ever ask for execution before it is implemented.
        policy.Validate();

        await using var db = await factory
            .CreateDbContextAsync(cancellationToken)
            .ConfigureAwait(false);

        var entity = ToEntity(policy);
        db.Add(entity);

        await db
            .SaveChangesAsync(cancellationToken)
            .ConfigureAwait(false);

        return ToSettings(entity);
    }

    public async Task<IReadOnlyList<AutomationPolicySettings>> GetHistoryAsync(
        int limit,
        CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(limit);

        await using var db = await factory
            .CreateDbContextAsync(cancellationToken)
            .ConfigureAwait(false);

        var entities = await db
            .Set<TEntity>()
            .AsNoTracking()
            .OrderByDescending(p => p.Version)
            .Take(limit)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        return entities
            .Select(ToSettings)
            .ToList();
    }

    private TEntity ToEntity(AutomationPolicySettings policy) =>
        new()
        {
            CreatedUtc = clock.UtcNow,
            Mode = policy.Mode.ToString(),
            MaxItemsPerRun = policy.Limits.MaxItemsPerRun,
            MaxBytesPerRun = policy.Limits.MaxBytesPerRun,
            TargetFreeBytes = policy.TargetFreeBytes,
            MinimumGapTicks = policy.Limits.MinimumGapBetweenRuns.Ticks,
            ApprovedRankingPolicyVersion = policy.ApprovedRankingPolicyVersion,
        };

    /// <summary>
    ///     Reads a stored version back. A mode this binary does not know fails closed with an exception rather than
    ///     being read as another mode.
    /// </summary>
    private static AutomationPolicySettings ToSettings(TEntity entity) =>
        new()
        {
            Version = entity.Version,
            CreatedUtc = entity.CreatedUtc,
            Mode = Enum.Parse<AutomationMode>(entity.Mode),
            Limits = new()
            {
                MaxItemsPerRun = entity.MaxItemsPerRun,
                MaxBytesPerRun = entity.MaxBytesPerRun,
                MinimumGapBetweenRuns = TimeSpan.FromTicks(entity.MinimumGapTicks),
            },
            TargetFreeBytes = entity.TargetFreeBytes,
            ApprovedRankingPolicyVersion = entity.ApprovedRankingPolicyVersion,
        };
}

/// <summary>EF Core/SQLite-backed <see cref="IMovieAutomationPolicyStore" />.</summary>
public sealed class MovieAutomationPolicyRepository(IDbContextFactory<CleanarrDbContext> factory, IClock clock)
    : AutomationPolicyRepository<MovieAutomationPolicyEntity>(factory, clock), IMovieAutomationPolicyStore;

/// <summary>EF Core/SQLite-backed <see cref="ITvAutomationPolicyStore" />.</summary>
public sealed class TvAutomationPolicyRepository(IDbContextFactory<CleanarrDbContext> factory, IClock clock)
    : AutomationPolicyRepository<TvAutomationPolicyEntity>(factory, clock), ITvAutomationPolicyStore;

/// <summary>EF Core/SQLite-backed <see cref="IAutomationControlStore" />: an append-only kill-switch event log.</summary>
public sealed class AutomationControlRepository(IDbContextFactory<CleanarrDbContext> factory)
    : IAutomationControlStore
{
    public async Task<AutomationControlState> GetCurrentAsync(CancellationToken cancellationToken = default)
    {
        await using var db = await factory
            .CreateDbContextAsync(cancellationToken)
            .ConfigureAwait(false);

        var latest = await db
            .Set<AutomationControlEventEntity>()
            .AsNoTracking()
            .OrderByDescending(e => e.Sequence)
            .FirstOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);

        return latest is null
            ? AutomationControlState.NotPaused
            : new(latest.Paused, latest.ChangedUtc);
    }

    public async Task SetPausedAsync(
        bool paused,
        DateTimeOffset changedUtc,
        CancellationToken cancellationToken = default)
    {
        await using var db = await factory
            .CreateDbContextAsync(cancellationToken)
            .ConfigureAwait(false);

        db.Add(new AutomationControlEventEntity
        {
            Paused = paused,
            ChangedUtc = changedUtc,
        });

        await db
            .SaveChangesAsync(cancellationToken)
            .ConfigureAwait(false);
    }
}
