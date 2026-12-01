namespace Cleanarr.Persistence.Repositories;

/// <summary>
///     EF Core/SQLite-backed store for ranking run lifecycle records (started/completed timestamps, status, and
///     independent source failures).
/// </summary>
public sealed class RankingRunRepository(CleanarrDbContext db) : IRankingRunStore
{
    public Task<Guid> StartRunAsync(
        int policyVersion,
        DateTimeOffset startedUtc,
        CancellationToken cancellationToken = default) =>
        StartRunAsync(policyVersion, startedUtc, null, cancellationToken);

    public async Task<Guid> StartRunAsync(
        int policyVersion,
        DateTimeOffset startedUtc,
        string? storageLayoutFingerprint,
        CancellationToken cancellationToken = default)
    {
        var entity = new RankingRunEntity
        {
            Id = Guid.NewGuid(),
            StartedUtc = startedUtc,
            Status = RankingRunStatus.Running.ToString(),
            PolicyVersion = policyVersion,
            StorageLayoutFingerprint = storageLayoutFingerprint,
        };

        db.RankingRuns.Add(entity);

        await db
            .SaveChangesAsync(cancellationToken)
            .ConfigureAwait(false);

        return entity.Id;
    }

    public async Task CompleteRunAsync(
        Guid runId,
        DateTimeOffset completedUtc,
        long? storageFreeBytes,
        long? storageTotalBytes,
        DateTimeOffset? storageAsOfUtc,
        int? recommendationItemCount,
        long? recommendationTotalReclaimedBytes,
        IReadOnlyList<RankingRunSourceFailure>? failures = null,
        CancellationToken cancellationToken = default)
    {
        var entity = await GetRequiredAsync(runId, cancellationToken)
            .ConfigureAwait(false);

        entity.Status = RankingRunStatus.Completed.ToString();
        entity.CompletedUtc = completedUtc;
        entity.StorageFreeBytes = storageFreeBytes;
        entity.StorageTotalBytes = storageTotalBytes;
        entity.StorageAsOfUtc = storageAsOfUtc;
        entity.RecommendationItemCount = recommendationItemCount;
        entity.RecommendationTotalReclaimedBytes = recommendationTotalReclaimedBytes;

        if (failures is { Count: > 0 })
            // A completed run can still carry independent per-source failures (e.g. Tautulli or TMDb
            // was unreachable): those failures are recorded without demoting the run to failed, and the
            // affected movies were already handled conservatively during evaluation.
            db.RankingRunSourceFailures.AddRange(failures.Select(f => new RankingRunSourceFailureEntity
            {
                Id = Guid.NewGuid(),
                RunId = runId,
                Source = f.Source,
                ErrorMessage = f.ErrorMessage,
                OccurredUtc = f.OccurredUtc,
                Severity = f.Severity.ToString(),
            }));

        await db
            .SaveChangesAsync(cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task CompleteVolumeRunAsync(
        Guid runId,
        DateTimeOffset completedUtc,
        IReadOnlyList<RankingRunSourceFailure> failures,
        IReadOnlyList<RunVolumeMeasurement> volumeMeasurements,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(failures);
        ArgumentNullException.ThrowIfNull(volumeMeasurements);

        // Check the run exists before tracking anything, so a missing run leaves no orphan rows in the context.
        await GetRequiredAsync(runId, cancellationToken)
            .ConfigureAwait(false);

        // The volume rows are added to the same context, so one SaveChanges writes them with the completion.
        db.Set<RankingRunVolumeMeasurementEntity>().AddRange(volumeMeasurements.Select(m => new RankingRunVolumeMeasurementEntity
        {
            Id = Guid.NewGuid(),
            RunId = runId,
            VolumeName = m.VolumeName.Value,
            GroupName = m.GroupName,
            Status = StorageVolumeCodes.ToStored(m.Status),
            FailureCategory = StorageVolumeCodes.ToStored(m.FailureCategory),
            FreeBytes = m.FreeBytes,
            TotalBytes = m.TotalBytes,
            AsOfUtc = m.AsOfUtc,
            RecommendationItemCount = m.RecommendationItemCount,
            RecommendationReclaimedBytes = m.RecommendationReclaimedBytes,
        }));

        await CompleteRunAsync(runId, completedUtc, null, null, null, null, null, failures, cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task FailRunAsync(
        Guid runId,
        DateTimeOffset completedUtc,
        IReadOnlyList<RankingRunSourceFailure> failures,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(failures);

        var entity = await GetRequiredAsync(runId, cancellationToken)
            .ConfigureAwait(false);

        entity.Status = RankingRunStatus.Failed.ToString();
        entity.CompletedUtc = completedUtc;

        var failureEntities = failures
            .Select(f => new RankingRunSourceFailureEntity
            {
                Id = Guid.NewGuid(),
                RunId = runId,
                Source = f.Source,
                ErrorMessage = f.ErrorMessage,
                OccurredUtc = f.OccurredUtc,
                Severity = f.Severity.ToString(),
            })
            .ToList();

        // Add the new failure rows directly rather than assigning to entity.Failures: the
        // navigation was not loaded via Include, so EF Core cannot correctly diff it against the
        // (unloaded) existing collection and would otherwise try to update rows that don't exist yet.
        db.RankingRunSourceFailures.AddRange(failureEntities);

        await db
            .SaveChangesAsync(cancellationToken)
            .ConfigureAwait(false);
    }

    public Task<RankingRunRecord?> GetLatestAsync(CancellationToken cancellationToken = default) =>
        GetLatestCoreAsync(false, cancellationToken);

    public Task<RankingRunRecord?> GetLatestCompletedAsync(CancellationToken cancellationToken = default) =>
        GetLatestCoreAsync(true, cancellationToken);

    private async Task<RankingRunRecord?> GetLatestCoreAsync(bool completedOnly, CancellationToken cancellationToken)
    {
        var query = db.RankingRuns.AsQueryable();

        if (completedOnly)
            query = query.Where(r => r.Status == nameof(RankingRunStatus.Completed));

        // SQLite's EF Core provider cannot translate ORDER BY over DateTimeOffset columns, so the
        // (small) set of runs is ordered client-side instead.
        var entities = await query
            .Include(r => r.Failures)
            .AsNoTracking()
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        var entity = entities
            .OrderByDescending(r => r.StartedUtc)
            .FirstOrDefault();

        if (entity is null)
            return null;

        var volumes = await db
            .Set<RankingRunVolumeMeasurementEntity>()
            .AsNoTracking()
            .Where(m => m.RunId == entity.Id)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        return ToRecord(entity) with
        {
            VolumeMeasurements =
            [
                .. volumes
                    .Select(m => StorageVolumeCodes.Read(m.VolumeName,
                        m.GroupName,
                        m.Status,
                        m.FailureCategory,
                        m.FreeBytes,
                        m.TotalBytes,
                        m.AsOfUtc,
                        m.RecommendationItemCount,
                        m.RecommendationReclaimedBytes))
                    .OfType<RunVolumeMeasurement>()
                    .OrderBy(m => m.VolumeName),
            ],
        };
    }

    public Task<string?> GetStorageLayoutFingerprintAsync(
        Guid runId,
        CancellationToken cancellationToken = default) =>
        db
            .RankingRuns
            .Where(r => r.Id == runId)
            .Select(r => r.StorageLayoutFingerprint)
            .SingleOrDefaultAsync(cancellationToken);

    private async Task<RankingRunEntity> GetRequiredAsync(Guid runId, CancellationToken cancellationToken)
    {
        var entity = await db
            .RankingRuns
            .FirstOrDefaultAsync(r => r.Id == runId, cancellationToken)
            .ConfigureAwait(false);

        return entity ?? throw new InvalidOperationException($"No ranking run was found with ID '{runId}'.");
    }

    private static RankingRunRecord ToRecord(RankingRunEntity entity) =>
        new()
        {
            RunId = entity.Id,
            StartedUtc = entity.StartedUtc,
            CompletedUtc = entity.CompletedUtc,
            Status = Enum.Parse<RankingRunStatus>(entity.Status),
            PolicyVersion = entity.PolicyVersion,
            StorageFreeBytes = entity.StorageFreeBytes,
            StorageTotalBytes = entity.StorageTotalBytes,
            StorageAsOfUtc = entity.StorageAsOfUtc,
            RecommendationItemCount = entity.RecommendationItemCount,
            RecommendationTotalReclaimedBytes = entity.RecommendationTotalReclaimedBytes,
            StorageLayoutFingerprint = entity.StorageLayoutFingerprint,
            Failures = entity
                .Failures
                .Select(f => new RankingRunSourceFailure
                {
                    Source = f.Source,
                    ErrorMessage = f.ErrorMessage,
                    OccurredUtc = f.OccurredUtc,
                    Severity = SourceFailureSeverities.Parse(f.Severity),
                })
                .ToList(),
        };
}
