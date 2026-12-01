using Cleanarr.Domain.Storage;

namespace Cleanarr.Persistence.Repositories;

/// <summary>
///     EF Core/SQLite-backed store for ranking snapshots. Saves every snapshot belonging to a run
///     atomically inside a single transaction, so a failed or partial save never leaves a mix of old and
///     new snapshots visible as the latest result. "Latest" is the most recently started completed
///     ranking run, so snapshots from a running or failed run are never exposed.
/// </summary>
public sealed class RankingSnapshotRepository(CleanarrDbContext db) : IRankingSnapshotStore
{
    public Task SaveAsync(
        Guid runId,
        IReadOnlyList<RankingSnapshot> snapshots,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(snapshots);

        return SaveCoreAsync(runId, snapshots, null, cancellationToken);
    }

    public Task SaveAsync(
        Guid runId,
        IReadOnlyList<RankingSnapshot> snapshots,
        IReadOnlyDictionary<int, StorageAllocation> allocations,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(snapshots);
        ArgumentNullException.ThrowIfNull(allocations);

        var tmdbIds = snapshots
            .Select(s => s.Movie.TmdbId)
            .ToHashSet();

        if (tmdbIds.Count != snapshots.Count)
            throw new ArgumentException("A run with storage allocations can hold only one snapshot per movie.",
                nameof(snapshots));

        StorageAllocationCodes.EnsureMatches(allocations, tmdbIds, nameof(allocations));

        return SaveCoreAsync(runId, snapshots, allocations, cancellationToken);
    }

    public async Task<IReadOnlyDictionary<int, StorageAllocation>> GetAllocationsAsync(
        Guid runId,
        CancellationToken cancellationToken = default)
    {
        // As for TV, only a completed run's allocations are read; a run that failed after saving has none to offer.
        if (!await db
                .RankingRuns
                .AnyAsync(r => r.Id == runId && r.Status == nameof(RankingRunStatus.Completed), cancellationToken)
                .ConfigureAwait(false))
            return new Dictionary<int, StorageAllocation>();

        var rows = await db
            .RankingSnapshots
            .Where(s => s.RunId == runId)
            .Join(db.Set<RankingSnapshotStorageAllocationEntity>(),
                s => s.Id,
                a => a.SnapshotId,
                (s, a) => new
                {
                    s.TmdbId,
                    a.Code,
                    a.VolumeName,
                })
            .AsNoTracking()
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        // A movie that appears twice in one run cannot be allocated unambiguously, so both rows read as unallocated.
        return rows
            .GroupBy(r => r.TmdbId)
            .ToDictionary(g => g.Key,
                g => g.Count() == 1
                    ? StorageAllocationCodes.Read(g.Single().Code, g.Single().VolumeName)
                    : StorageAllocationCodes.Unreadable);
    }

    private async Task SaveCoreAsync(
        Guid runId,
        IReadOnlyList<RankingSnapshot> snapshots,
        IReadOnlyDictionary<int, StorageAllocation>? allocations,
        CancellationToken cancellationToken)
    {
        await using var transaction = await db
            .Database
            .BeginTransactionAsync(cancellationToken)
            .ConfigureAwait(false);

        try
        {
            var existingSnapshotIds = await db
                .RankingSnapshots
                .Where(s => s.RunId == runId)
                .Select(s => s.Id)
                .ToListAsync(cancellationToken)
                .ConfigureAwait(false);

            if (existingSnapshotIds.Count > 0)
            {
                await db
                    .EligibilityFindings
                    .Where(f => existingSnapshotIds.Contains(f.SnapshotId))
                    .ExecuteDeleteAsync(cancellationToken)
                    .ConfigureAwait(false);

                await db
                    .ProtectionFindings
                    .Where(f => existingSnapshotIds.Contains(f.SnapshotId))
                    .ExecuteDeleteAsync(cancellationToken)
                    .ConfigureAwait(false);

                await db
                    .SnapshotPersonCredits
                    .Where(c => existingSnapshotIds.Contains(c.SnapshotId))
                    .ExecuteDeleteAsync(cancellationToken)
                    .ConfigureAwait(false);

                await db
                    .SnapshotSourceTimestamps
                    .Where(t => existingSnapshotIds.Contains(t.SnapshotId))
                    .ExecuteDeleteAsync(cancellationToken)
                    .ConfigureAwait(false);

                await db
                    .ScoreContributions
                    .Where(c => existingSnapshotIds.Contains(c.SnapshotId))
                    .ExecuteDeleteAsync(cancellationToken)
                    .ConfigureAwait(false);

                await db
                    .Set<RankingSnapshotStorageAllocationEntity>()
                    .Where(a => existingSnapshotIds.Contains(a.SnapshotId))
                    .ExecuteDeleteAsync(cancellationToken)
                    .ConfigureAwait(false);

                await db
                    .RankingSnapshots
                    .Where(s => s.RunId == runId)
                    .ExecuteDeleteAsync(cancellationToken)
                    .ConfigureAwait(false);
            }

            var entities = snapshots
                .Select(s => ToEntity(runId, s))
                .ToList();

            db.RankingSnapshots.AddRange(entities);

            if (allocations is not null)
                db
                    .Set<RankingSnapshotStorageAllocationEntity>()
                    .AddRange(entities.Select(entity =>
                    {
                        var (code, volumeName) = StorageAllocationCodes.ToStored(allocations[entity.TmdbId]);

                        return new RankingSnapshotStorageAllocationEntity
                        {
                            SnapshotId = entity.Id,
                            Code = code,
                            VolumeName = volumeName,
                        };
                    }));

            await db
                .SaveChangesAsync(cancellationToken)
                .ConfigureAwait(false);

            await transaction
                .CommitAsync(cancellationToken)
                .ConfigureAwait(false);
        }
        catch
        {
            await transaction
                .RollbackAsync(cancellationToken)
                .ConfigureAwait(false);

            throw;
        }
    }

    public async Task<IReadOnlyList<RankingSnapshot>> GetLatestAsync(CancellationToken cancellationToken = default)
    {
        var latestRunId = await GetLatestCompletedRunIdAsync(cancellationToken)
            .ConfigureAwait(false);

        if (latestRunId is null)
            return [];

        var entities = await db
            .RankingSnapshots
            .Where(s => s.RunId == latestRunId.Value)
            .Include(s => s.EligibilityFindings)
            .Include(s => s.ProtectionFindings)
            .Include(s => s.PersonCredits)
            .Include(s => s.SourceDataTimestamps)
            .Include(s => s.ScoreContributions)
            .AsSplitQuery()
            .AsNoTracking()
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        return entities
            .Select(ToDomain)
            .ToList();
    }

    public async Task<RankingSnapshot?> GetLatestForMovieAsync(
        int tmdbId,
        CancellationToken cancellationToken = default)
    {
        var latestRunId = await GetLatestCompletedRunIdAsync(cancellationToken)
            .ConfigureAwait(false);

        if (latestRunId is null)
            return null;

        var entity = await db
            .RankingSnapshots
            .Where(s => s.RunId == latestRunId.Value && s.TmdbId == tmdbId)
            .Include(s => s.EligibilityFindings)
            .Include(s => s.ProtectionFindings)
            .Include(s => s.PersonCredits)
            .Include(s => s.SourceDataTimestamps)
            .Include(s => s.ScoreContributions)
            .AsSplitQuery()
            .AsNoTracking()
            .SingleOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);

        return entity is null
            ? null
            : ToDomain(entity);
    }

    private async Task<Guid?> GetLatestCompletedRunIdAsync(CancellationToken cancellationToken)
    {
        // SQLite's EF Core provider cannot translate ORDER BY over DateTimeOffset columns, so the
        // small set of completed runs is ordered client-side instead of loading every historical snapshot.
        var completedRuns = await db
            .RankingRuns
            .Where(r => r.Status == nameof(RankingRunStatus.Completed))
            .Select(r => new
            {
                RunId = r.Id,
                r.StartedUtc,
            })
            .AsNoTracking()
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        return completedRuns.Count == 0
            ? null
            : completedRuns
                .OrderByDescending(x => x.StartedUtc)
                .First()
                .RunId;
    }

    private static RankingSnapshotEntity ToEntity(Guid runId, RankingSnapshot snapshot)
    {
        var id = Guid.NewGuid();

        return new()
        {
            Id = id,
            RunId = runId,
            TmdbId = snapshot.Movie.TmdbId,
            ImdbId = snapshot.Movie.ImdbId,
            MovieTitle = snapshot.MovieTitle,
            ReleaseYear = snapshot.ReleaseYear,
            RadarrId = snapshot.Movie.RadarrId,
            PlexRatingKey = snapshot.Movie.PlexRatingKey,
            IsEligible = snapshot.Eligibility.IsEligible,
            IsProtected = snapshot.Protection.IsProtected,
            ScorePolicyVersion = snapshot.Score?.PolicyVersion,
            ScoreCalculatedAtUtc = snapshot.Score?.CalculatedAtUtc,
            ReclaimableBytes = snapshot.ReclaimableBytes,
            LastWatchedUtc = snapshot.LastWatchedUtc,
            DistinctViewersInLookback = snapshot.DistinctViewersInLookback,
            SeerrRequestCount = snapshot.Requests?.RequestCount,
            SeerrLatestRequestedUtc = snapshot.Requests?.LatestRequestedUtc,
            SeerrLatestRequesterId = snapshot.SeerrLatestRequesterId,
            PolicyVersion = snapshot.PolicyVersion,
            CalculatedAtUtc = snapshot.CalculatedAtUtc,
            EligibilityFindings = snapshot
                .Eligibility
                .Findings
                .Select(f => new EligibilityFindingEntity
                {
                    Id = Guid.NewGuid(),
                    SnapshotId = id,
                    Reason = f.Reason.ToString(),
                    Explanation = f.Explanation,
                })
                .ToList(),
            ProtectionFindings = snapshot
                .Protection
                .Findings
                .Select(f => new ProtectionFindingEntity
                {
                    Id = Guid.NewGuid(),
                    SnapshotId = id,
                    Reason = f.Reason.ToString(),
                    Explanation = f.Explanation,
                })
                .ToList(),
            PersonCredits = snapshot
                .People
                .Select((credit, position) => new SnapshotPersonCreditEntity
                {
                    Id = Guid.NewGuid(),
                    SnapshotId = id,
                    TmdbPersonId = credit.TmdbPersonId,
                    DisplayName = credit.DisplayName,
                    Role = credit.Role.ToString(),
                    Position = position,
                })
                .ToList(),
            SourceDataTimestamps = SourceTimestampsToStore(snapshot)
                .Select(kv => new SnapshotSourceTimestampEntity
                {
                    Id = Guid.NewGuid(),
                    SnapshotId = id,
                    SourceName = kv.Key,
                    TimestampUtc = kv.Value,
                })
                .ToList(),
            ScoreContributions = snapshot
                .Score
                ?.Contributions
                .Select(c => new ScoreContributionEntity
                {
                    Id = Guid.NewGuid(),
                    SnapshotId = id,
                    RuleId = c.RuleId,
                    DisplayName = c.DisplayName,
                    NormalizedValue = c.NormalizedValue,
                    Weight = c.Weight,
                    Explanation = c.Explanation,
                })
                .ToList() ?? [],
        };
    }

    /// <summary>
    ///     The source timestamps to store for a snapshot. A non-null request summary is authoritative for the
    ///     <c>"Seerr"</c> key, so the summary's read time survives a round trip even if the caller left it out.
    /// </summary>
    private static IEnumerable<KeyValuePair<string, DateTimeOffset?>> SourceTimestampsToStore(
        RankingSnapshot snapshot)
    {
        if (snapshot.Requests is null)
            return snapshot.SourceDataTimestamps;

        var timestamps = new Dictionary<string, DateTimeOffset?>(snapshot.SourceDataTimestamps, StringComparer.Ordinal)
        {
            [RankingInputGatherer.SourceNames.Seerr] = snapshot.Requests.AsOfUtc,
        };

        return timestamps;
    }

    /// <summary>
    ///     Rebuilds the request summary from its columns and the <c>"Seerr"</c> timestamp. Missing or inconsistent
    ///     values give null, which every consumer treats as unavailable request history.
    /// </summary>
    private static RequestHistorySummary? ToRequestSummary(
        RankingSnapshotEntity entity,
        IReadOnlyDictionary<string, DateTimeOffset?> timestamps)
    {
        if (entity.SeerrRequestCount is not { } count ||
            count < 0 ||
            count == 0 != entity.SeerrLatestRequestedUtc is null ||
            !timestamps.TryGetValue(RankingInputGatherer.SourceNames.Seerr, out var asOfUtc) ||
            asOfUtc is null)
            return null;

        return new(count, entity.SeerrLatestRequestedUtc, asOfUtc.Value);
    }

    private static RankingSnapshot ToDomain(RankingSnapshotEntity entity)
    {
        var timestamps = entity.SourceDataTimestamps.ToDictionary(t => t.SourceName, t => t.TimestampUtc);
        var requests = ToRequestSummary(entity, timestamps);
        var eligibility = entity.IsEligible
            ? EligibilityResult.Eligible()
            : EligibilityResult.Ineligible(entity
                .EligibilityFindings
                .Select(f => new EligibilityFinding
                {
                    Reason = Enum.Parse<EligibilityReason>(f.Reason),
                    Explanation = f.Explanation,
                })
                .ToArray());

        var protection = entity.IsProtected
            ? ProtectionResult.Protect(entity
                .ProtectionFindings
                .Select(f => new ProtectionFinding
                {
                    Reason = Enum.Parse<ProtectionReason>(f.Reason),
                    Explanation = f.Explanation,
                })
                .ToArray())
            : ProtectionResult.NotProtected();

        var score = entity.ScorePolicyVersion is null || entity.ScoreCalculatedAtUtc is null
            ? null
            : new ScoreBreakdown
            {
                PolicyVersion = entity.ScorePolicyVersion.Value,
                CalculatedAtUtc = entity.ScoreCalculatedAtUtc.Value,
                Contributions = entity
                    .ScoreContributions
                    .Select(c => new ScoreContribution
                    {
                        RuleId = c.RuleId,
                        DisplayName = c.DisplayName,
                        NormalizedValue = c.NormalizedValue,
                        Weight = c.Weight,
                        Explanation = c.Explanation,
                    })
                    .ToList(),
            };

        return new()
        {
            RunId = entity.RunId,
            Movie = new()
            {
                TmdbId = entity.TmdbId,
                ImdbId = entity.ImdbId,
                RadarrId = entity.RadarrId,
                PlexRatingKey = entity.PlexRatingKey,
            },
            MovieTitle = entity.MovieTitle,
            ReleaseYear = entity.ReleaseYear,
            People = entity
                .PersonCredits
                .OrderBy(c => c.Position)
                .Select(c => new MoviePersonCredit
                {
                    TmdbPersonId = c.TmdbPersonId,
                    DisplayName = c.DisplayName,
                    Role = Enum.Parse<CreditRole>(c.Role),
                })
                .ToList(),
            Eligibility = eligibility,
            Protection = protection,
            Score = score,
            ReclaimableBytes = entity.ReclaimableBytes,
            LastWatchedUtc = entity.LastWatchedUtc,
            DistinctViewersInLookback = entity.DistinctViewersInLookback,
            Requests = requests,
            SeerrLatestRequesterId = requests is null
                ? null
                : entity.SeerrLatestRequesterId,
            SourceDataTimestamps = timestamps,
            PolicyVersion = entity.PolicyVersion,
            CalculatedAtUtc = entity.CalculatedAtUtc,
        };
    }
}
