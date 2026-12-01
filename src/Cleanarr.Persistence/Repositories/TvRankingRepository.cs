using Cleanarr.Application.Television;
using Cleanarr.Domain.Storage;

namespace Cleanarr.Persistence.Repositories;

public sealed class TvRankingRepository(IDbContextFactory<CleanarrDbContext> factory) : ITvRankingStore
{
    public async Task StartRunAsync(RankingRunRecord run, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(run);

        if (run.RunId == Guid.Empty || run.Status != RankingRunStatus.Running || run.CompletedUtc is not null)
            throw new ArgumentException("A new TV run must have an ID and be running without a completion time.",
                nameof(run));

        await using var db = await factory
            .CreateDbContextAsync(cancellationToken)
            .ConfigureAwait(false);

        var entity = new TvRunEntity
        {
            Id = run.RunId,
            StartedUtc = run.StartedUtc,
            PolicyVersion = run.PolicyVersion,
            StorageLayoutFingerprint = run.StorageLayoutFingerprint,
        };

        ApplyRun(entity, run);
        db.Add(entity);

        await db
            .SaveChangesAsync(cancellationToken)
            .ConfigureAwait(false);
    }

    public Task CompleteRunAsync(
        RankingRunRecord run,
        IReadOnlyList<TvRankingItem> snapshots,
        CancellationToken cancellationToken = default) =>
        CompleteRunAsync(run, snapshots, null, cancellationToken);

    public Task CompleteRunAsync(
        RankingRunRecord run,
        IReadOnlyList<TvRankingItem> snapshots,
        IReadOnlyDictionary<int, StorageAllocation>? allocations,
        CancellationToken cancellationToken = default) =>
        CompleteRunAsync(run, snapshots, allocations, [], cancellationToken);

    public async Task CompleteRunAsync(
        RankingRunRecord run,
        IReadOnlyList<TvRankingItem> snapshots,
        IReadOnlyDictionary<int, StorageAllocation>? allocations,
        IReadOnlyList<TvSeasonRankingItem> seasons,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(run);
        ArgumentNullException.ThrowIfNull(snapshots);
        ArgumentNullException.ThrowIfNull(seasons);
        ValidateTerminalRun(run, RankingRunStatus.Completed);

        if (snapshots.Any(s => s.SonarrId <= 0 || s.PolicyVersion != run.PolicyVersion))
            throw new ArgumentException("TV snapshots require a positive Sonarr ID and the run's policy version.",
                nameof(snapshots));

        if (snapshots
                .Select(s => s.SonarrId)
                .Distinct()
                .Count() !=
            snapshots.Count)
            throw new ArgumentException("A TV run can contain only one snapshot per Sonarr series.", nameof(snapshots));

        if (allocations is not null)
            StorageAllocationCodes.EnsureMatches(allocations,
                snapshots
                    .Select(s => s.SonarrId)
                    .ToArray(),
                nameof(allocations));

        ValidateSeasons(run,
            snapshots
                .Select(s => s.SonarrId)
                .ToHashSet(),
            seasons);

        await using var db = await factory
            .CreateDbContextAsync(cancellationToken)
            .ConfigureAwait(false);

        await using var transaction = await db
            .Database
            .BeginTransactionAsync(cancellationToken)
            .ConfigureAwait(false);

        var entity = await GetRunningAsync(db, run, cancellationToken)
            .ConfigureAwait(false);

        await db
            .Set<TvRunFailureEntity>()
            .Where(f => f.RunId == run.RunId)
            .ExecuteDeleteAsync(cancellationToken)
            .ConfigureAwait(false);

        ApplyRun(entity, run);
        db.AddRange(snapshots.Select((s, position) => ToEntity(run.RunId, s, position)));

        db.AddRange(run.VolumeMeasurements.Select(measurement => ToEntity(run.RunId, measurement)));

        if (allocations is not null)
            db.AddRange(snapshots.Select(s =>
            {
                var (code, volumeName) = StorageAllocationCodes.ToStored(allocations[s.SonarrId]);

                return new TvSnapshotStorageAllocationEntity
                {
                    RunId = run.RunId,
                    SonarrId = s.SonarrId,
                    Code = code,
                    VolumeName = volumeName,
                };
            }));

        db.AddRange(seasons.Select((s, position) => ToEntity(run.RunId, s, position)));

        await db
            .SaveChangesAsync(cancellationToken)
            .ConfigureAwait(false);

        await transaction
            .CommitAsync(cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task FailRunAsync(RankingRunRecord run, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(run);
        ValidateTerminalRun(run, RankingRunStatus.Failed);

        await using var db = await factory
            .CreateDbContextAsync(cancellationToken)
            .ConfigureAwait(false);

        await using var transaction = await db
            .Database
            .BeginTransactionAsync(cancellationToken)
            .ConfigureAwait(false);

        var entity = await GetRunningAsync(db, run, cancellationToken)
            .ConfigureAwait(false);

        await db
            .Set<TvRunFailureEntity>()
            .Where(f => f.RunId == run.RunId)
            .ExecuteDeleteAsync(cancellationToken)
            .ConfigureAwait(false);

        ApplyRun(entity, run);

        await db
            .SaveChangesAsync(cancellationToken)
            .ConfigureAwait(false);

        await transaction
            .CommitAsync(cancellationToken)
            .ConfigureAwait(false);
    }

    public Task<RankingRunRecord?> GetLatestRunAsync(CancellationToken cancellationToken = default) =>
        GetLatestAsync(false, cancellationToken);

    public Task<RankingRunRecord?> GetLatestCompletedRunAsync(CancellationToken cancellationToken = default) =>
        GetLatestAsync(true, cancellationToken);

    public Task<IReadOnlyList<TvRankingItem>> GetSnapshotsAsync(
        Guid runId,
        CancellationToken cancellationToken = default) =>
        GetCompletedSnapshotsAsync(runId, null, cancellationToken);

    public async Task<TvRankingItem?> GetSnapshotAsync(
        Guid runId,
        int sonarrId,
        CancellationToken cancellationToken = default) =>
        (await GetCompletedSnapshotsAsync(runId, sonarrId, cancellationToken)
            .ConfigureAwait(false)).SingleOrDefault();

    public async Task<IReadOnlyDictionary<int, StorageAllocation>> GetAllocationsAsync(
        Guid runId,
        CancellationToken cancellationToken = default)
    {
        await using var db = await factory
            .CreateDbContextAsync(cancellationToken)
            .ConfigureAwait(false);

        if (!await db
                .Set<TvRunEntity>()
                .AnyAsync(r => r.Id == runId && r.Status == nameof(RankingRunStatus.Completed), cancellationToken)
                .ConfigureAwait(false))
            return new Dictionary<int, StorageAllocation>();

        var rows = await db
            .Set<TvSnapshotStorageAllocationEntity>()
            .AsNoTracking()
            .Where(a => a.RunId == runId)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        return rows.ToDictionary(a => a.SonarrId, a => StorageAllocationCodes.Read(a.Code, a.VolumeName));
    }

    public Task<IReadOnlyList<TvSeasonRankingItem>> GetSeasonSnapshotsAsync(
        Guid runId,
        CancellationToken cancellationToken = default) =>
        GetCompletedSeasonsAsync(runId, null, cancellationToken);

    public async Task<TvSeasonRankingItem?> GetSeasonSnapshotAsync(
        Guid runId,
        int sonarrId,
        int seasonNumber,
        CancellationToken cancellationToken = default) =>
        (await GetCompletedSeasonsAsync(runId, (sonarrId, seasonNumber), cancellationToken)
            .ConfigureAwait(false)).SingleOrDefault();

    private async Task<IReadOnlyList<TvSeasonRankingItem>> GetCompletedSeasonsAsync(
        Guid runId,
        (int SonarrId, int SeasonNumber)? key,
        CancellationToken cancellationToken)
    {
        await using var db = await factory
            .CreateDbContextAsync(cancellationToken)
            .ConfigureAwait(false);

        if (!await db
                .Set<TvRunEntity>()
                .AnyAsync(r => r.Id == runId && r.Status == nameof(RankingRunStatus.Completed), cancellationToken)
                .ConfigureAwait(false))
            return [];

        var query = db
            .Set<TvSeasonSnapshotEntity>()
            .AsNoTracking()
            .AsSplitQuery()
            .Where(s => s.RunId == runId);

        if (key is { } season)
        {
            var (sonarrId, seasonNumber) = season;
            query = query.Where(s => s.SonarrId == sonarrId && s.SeasonNumber == seasonNumber);
        }

        var entities = await query
            .Include(s => s.Findings)
            .Include(s => s.Contributions)
            .Include(s => s.Files)
            .Include(s => s.Episodes)
            .OrderBy(s => s.Position)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        return entities
            .Select(ToSeasonItem)
            .ToList();
    }

    private async Task<IReadOnlyList<TvRankingItem>> GetCompletedSnapshotsAsync(
        Guid runId,
        int? sonarrId,
        CancellationToken cancellationToken)
    {
        await using var db = await factory
            .CreateDbContextAsync(cancellationToken)
            .ConfigureAwait(false);

        if (!await db
                .Set<TvRunEntity>()
                .AnyAsync(r => r.Id == runId && r.Status == nameof(RankingRunStatus.Completed), cancellationToken)
                .ConfigureAwait(false))
            return [];

        var query = db
            .Set<TvSnapshotEntity>()
            .AsNoTracking()
            .AsSplitQuery()
            .Where(s => s.RunId == runId);

        if (sonarrId is { } id)
            query = query.Where(s => s.SonarrId == id);

        var entities = await query
            .Include(s => s.Findings)
            .Include(s => s.Contributions)
            .Include(s => s.Credits)
            .Include(s => s.SourceTimestamps)
            .OrderBy(s => s.Position)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        return entities
            .Select(ToItem)
            .ToList();
    }

    private async Task<RankingRunRecord?> GetLatestAsync(bool completedOnly, CancellationToken cancellationToken)
    {
        await using var db = await factory
            .CreateDbContextAsync(cancellationToken)
            .ConfigureAwait(false);

        var query = db
            .Set<TvRunEntity>()
            .AsNoTracking();

        if (completedOnly)
            query = query.Where(r => r.Status == nameof(RankingRunStatus.Completed));

        var entity = await query
            .Include(r => r.Failures)
            .OrderByDescending(r => r.StartedUtc)
            .ThenByDescending(r => r.Sequence)
            .FirstOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);

        if (entity is null)
            return null;

        var volumes = await db
            .Set<TvRunVolumeMeasurementEntity>()
            .AsNoTracking()
            .Where(m => m.RunId == entity.Id)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        return new()
            {
                VolumeMeasurements = ReadVolumes(volumes),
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
                SeasonDiagnostics = SeasonDiagnostics(entity),
                Failures = entity
                    .Failures
                    .OrderBy(f => f.Position)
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

    /// <summary>The stored season diagnostics, or null unless all four counts are stored.</summary>
    private static TvSeasonDiagnostics? SeasonDiagnostics(TvRunEntity entity) =>
        entity is
        {
            DiagSeasonsNumberingOnly: { } numberingOnly,
            DiagSeasonsSharedFileOnly: { } sharedFileOnly,
            DiagBytesSingleSeasonOrDaily: { } singleSeasonOrDailyBytes,
            DiagSeasonsPlaysInOneEpisode: { } playsInOneEpisode,
        }
            ? new(numberingOnly, sharedFileOnly, singleSeasonOrDailyBytes, playsInOneEpisode)
            : null;

    /// <summary>
    ///     Checks season rows before anything is written: each belongs to a series snapshot of the same call, has a
    ///     nonnegative season number and the run's policy version, occurs once per (Sonarr ID, season number), and lists
    ///     each episode file and episode once.
    /// </summary>
    private static void ValidateSeasons(
        RankingRunRecord run,
        IReadOnlySet<int> seriesIds,
        IReadOnlyList<TvSeasonRankingItem> seasons)
    {
        if (seasons.Any(s => s is null))
            throw new ArgumentException("TV season rows cannot be null.", nameof(seasons));

        if (seasons.Any(s => !seriesIds.Contains(s.SonarrId)))
            throw new ArgumentException("Every TV season row needs a series snapshot in the same run.",
                nameof(seasons));

        if (seasons.Any(s => s.SeasonNumber < 0 || s.PolicyVersion != run.PolicyVersion))
            throw new ArgumentException(
                "TV season rows require a nonnegative season number and the run's policy version.",
                nameof(seasons));

        if (seasons
                .Select(s => (s.SonarrId, s.SeasonNumber))
                .Distinct()
                .Count() !=
            seasons.Count)
            throw new ArgumentException("A TV run can contain only one row per series season.", nameof(seasons));

        if (seasons.Any(s => s.Files is null ||
                             s.Episodes is null ||
                             s
                                 .Files
                                 .Select(f => f.EpisodeFileId)
                                 .Distinct()
                                 .Count() !=
                             s.Files.Count ||
                             s
                                 .Episodes
                                 .Select(e => e.EpisodeId)
                                 .Distinct()
                                 .Count() !=
                             s.Episodes.Count))
            throw new ArgumentException("A TV season row lists each episode file and episode once.", nameof(seasons));
    }

    private static List<RunVolumeMeasurement> ReadVolumes(IEnumerable<TvRunVolumeMeasurementEntity> rows) =>
    [
        .. rows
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
    ];

    private static TvRunVolumeMeasurementEntity ToEntity(Guid runId, RunVolumeMeasurement measurement) =>
        new()
        {
            Id = Guid.NewGuid(),
            RunId = runId,
            VolumeName = measurement.VolumeName.Value,
            GroupName = measurement.GroupName,
            Status = StorageVolumeCodes.ToStored(measurement.Status),
            FailureCategory = StorageVolumeCodes.ToStored(measurement.FailureCategory),
            FreeBytes = measurement.FreeBytes,
            TotalBytes = measurement.TotalBytes,
            AsOfUtc = measurement.AsOfUtc,
            RecommendationItemCount = measurement.RecommendationItemCount,
            RecommendationReclaimedBytes = measurement.RecommendationReclaimedBytes,
        };

    private static void ValidateTerminalRun(RankingRunRecord run, RankingRunStatus status)
    {
        if (run.Status != status || run.CompletedUtc is null || run.CompletedUtc < run.StartedUtc)
            throw new ArgumentException(
                "The TV run must have the requested terminal status and a valid completion time.",
                nameof(run));
    }

    private static async Task<TvRunEntity> GetRunningAsync(
        CleanarrDbContext db,
        RankingRunRecord run,
        CancellationToken cancellationToken)
    {
        var entity = await db
                         .Set<TvRunEntity>()
                         .SingleOrDefaultAsync(r => r.Id == run.RunId, cancellationToken)
                         .ConfigureAwait(false) ??
                     throw new InvalidOperationException("The TV run has not been started.");

        if (entity.Status != nameof(RankingRunStatus.Running))
            throw new InvalidOperationException("Only a running TV run can be completed or failed.");

        if (entity.PolicyVersion != run.PolicyVersion || entity.StartedUtc != run.StartedUtc)
            throw new InvalidOperationException("A TV run's policy and start time cannot be changed.");

        if (!string.Equals(entity.StorageLayoutFingerprint, run.StorageLayoutFingerprint, StringComparison.Ordinal))
            throw new InvalidOperationException("A TV run's storage layout fingerprint cannot be changed.");

        return entity;
    }

    private static void ApplyRun(TvRunEntity entity, RankingRunRecord run)
    {
        entity.Status = run.Status.ToString();
        entity.CompletedUtc = run.CompletedUtc;
        entity.StorageFreeBytes = run.StorageFreeBytes;
        entity.StorageTotalBytes = run.StorageTotalBytes;
        entity.StorageAsOfUtc = run.StorageAsOfUtc;
        entity.RecommendationItemCount = run.RecommendationItemCount;
        entity.RecommendationTotalReclaimedBytes = run.RecommendationTotalReclaimedBytes;
        entity.DiagSeasonsNumberingOnly = run.SeasonDiagnostics?.SeasonsNumberingOnly;
        entity.DiagSeasonsSharedFileOnly = run.SeasonDiagnostics?.SeasonsSharedFileOnly;
        entity.DiagBytesSingleSeasonOrDaily = run.SeasonDiagnostics?.BytesSingleSeasonOrDaily;
        entity.DiagSeasonsPlaysInOneEpisode = run.SeasonDiagnostics?.SeasonsPlaysInOneEpisode;

        entity.Failures = run
            .Failures
            .Select((f, position) => new TvRunFailureEntity
            {
                RunId = run.RunId,
                Position = position,
                Source = f.Source,
                ErrorMessage = f.ErrorMessage,
                OccurredUtc = f.OccurredUtc,
                Severity = f.Severity.ToString(),
            })
            .ToList();
    }

    private static TvSnapshotEntity ToEntity(Guid runId, TvRankingItem item, int position)
    {
        var entity = new TvSnapshotEntity
        {
            RunId = runId,
            SonarrId = item.SonarrId,
            Position = position,
            TvdbId = item.TvdbId,
            TmdbId = item.TmdbId,
            ImdbId = item.ImdbId,
            Title = item.Title,
            Year = item.Year,
            Lifecycle = item.Lifecycle,
            StoredFileCount = item.StoredFileCount,
            StoredEpisodeCount = item.StoredEpisodeCount,
            InventoryComplete = item.InventoryComplete,
            StoredBytes = item.StoredBytes,
            LatestAiredUtc = item.LatestAiredUtc,
            LatestAddedUtc = item.LatestAddedUtc,
            EpisodePlays = item.EpisodePlays,
            DistinctViewers = item.DistinctViewers,
            LastWatchedUtc = item.LastWatchedUtc,
            AudienceRating = item.AudienceRating,
            AudienceVotes = item.AudienceVotes,
            PolicyVersion = item.PolicyVersion,
            EvaluatedUtc = item.EvaluatedUtc,
            WatchWindowStartUtc = item.WatchWindowStartUtc,
            SeerrRequestCount = item.SeerrRequestCount,
            SeerrLatestRequestedUtc = item.SeerrLatestRequestedUtc,
            SeerrLatestRequesterId = item.SeerrLatestRequesterId,
            IsEligible = item.IsEligible,
            IsProtected = item.IsProtected,
            TotalScore = item.TotalScore,
            Contributions = item
                .Contributions
                .Select((c, index) => new TvSnapshotContributionEntity
                {
                    RunId = runId,
                    SonarrId = item.SonarrId,
                    Position = index,
                    RuleId = c.RuleId,
                    DisplayName = c.DisplayName,
                    NormalizedValue = c.NormalizedValue,
                    Weight = c.Weight,
                    WeightedValue = c.WeightedValue,
                    Explanation = c.Explanation,
                })
                .ToList(),
            Credits = item
                .Credits
                .Select((c, index) => new TvSnapshotCreditEntity
                {
                    RunId = runId,
                    SonarrId = item.SonarrId,
                    Position = index,
                    PersonId = c.PersonId,
                    Name = c.Name,
                    Role = c.Role.ToString(),
                })
                .ToList(),
        };

        AddFindings("Eligibility", item.EligibilityFindings);
        AddFindings("Protection", item.ProtectionFindings);
        AddFindings("Scoring", item.ScoringFindings);
        AddTimestamp("Sonarr", item.InventoryAsOfUtc);
        AddTimestamp("Tmdb", item.MetadataAsOfUtc);
        AddTimestamp("Tautulli", item.WatchAsOfUtc);
        AddTimestamp("Seerr", item.SeerrAsOfUtc);

        return entity;

        void AddFindings(string stage, IReadOnlyList<TvFinding> findings)
        {
            entity.Findings.AddRange(findings.Select((f, index) => new TvSnapshotFindingEntity
            {
                RunId = runId,
                SonarrId = item.SonarrId,
                Stage = stage,
                Position = index,
                Code = f.Code,
                Message = f.Message,
            }));
        }

        void AddTimestamp(string source, DateTimeOffset? timestamp)
        {
            if (timestamp is { } asOf)
                entity.SourceTimestamps.Add(new()
                {
                    RunId = runId,
                    SonarrId = item.SonarrId,
                    Source = source,
                    AsOfUtc = asOf,
                });
        }
    }

    private static TvSeasonSnapshotEntity ToEntity(Guid runId, TvSeasonRankingItem item, int position)
    {
        var entity = new TvSeasonSnapshotEntity
        {
            RunId = runId,
            SonarrId = item.SonarrId,
            SeasonNumber = item.SeasonNumber,
            SeriesTvdbId = item.SeriesTvdbId,
            Position = position,
            StoredFileCount = item.StoredFileCount,
            StoredEpisodeCount = item.StoredEpisodeCount,
            StoredBytes = item.StoredBytes,
            LatestAiredUtc = item.LatestAiredUtc,
            LatestAddedUtc = item.LatestAddedUtc,
            EpisodePlays = item.EpisodePlays,
            DistinctViewers = item.DistinctViewers,
            LastWatchedUtc = item.LastWatchedUtc,
            WatchWindowStartUtc = item.WatchWindowStartUtc,
            PolicyVersion = item.PolicyVersion,
            EvaluatedUtc = item.EvaluatedUtc,
            IsEligible = item.IsEligible,
            IsProtected = item.IsProtected,
            TotalScore = item.TotalScore,
            Contributions = item
                .Contributions
                .Select((c, index) => new TvSeasonSnapshotContributionEntity
                {
                    RunId = runId,
                    SonarrId = item.SonarrId,
                    SeasonNumber = item.SeasonNumber,
                    Position = index,
                    RuleId = c.RuleId,
                    DisplayName = c.DisplayName,
                    NormalizedValue = c.NormalizedValue,
                    Weight = c.Weight,
                    WeightedValue = c.WeightedValue,
                    Explanation = c.Explanation,
                })
                .ToList(),
            Files = item
                .Files
                .Select(f => new TvSeasonSnapshotFileEntity
                {
                    RunId = runId,
                    SonarrId = item.SonarrId,
                    SeasonNumber = item.SeasonNumber,
                    EpisodeFileId = f.EpisodeFileId,
                    SizeBytes = f.SizeBytes,
                })
                .ToList(),
            Episodes = item
                .Episodes
                .Select(e => new TvSeasonSnapshotEpisodeEntity
                {
                    RunId = runId,
                    SonarrId = item.SonarrId,
                    SeasonNumber = item.SeasonNumber,
                    EpisodeId = e.EpisodeId,
                    EpisodeFileId = e.EpisodeFileId,
                })
                .ToList(),
        };

        AddFindings("Eligibility", item.EligibilityFindings);
        AddFindings("Protection", item.ProtectionFindings);
        AddFindings("Scoring", item.ScoringFindings);

        return entity;

        void AddFindings(string stage, IReadOnlyList<TvFinding> findings)
        {
            entity.Findings.AddRange(findings.Select((f, index) => new TvSeasonSnapshotFindingEntity
            {
                RunId = runId,
                SonarrId = item.SonarrId,
                SeasonNumber = item.SeasonNumber,
                Stage = stage,
                Position = index,
                Code = f.Code,
                Message = f.Message,
            }));
        }
    }

    /// <summary>
    ///     Rebuilds a season row. Files and episodes have no stored position and come back in ID order, the order the
    ///     ranking writes them in.
    /// </summary>
    private static TvSeasonRankingItem ToSeasonItem(TvSeasonSnapshotEntity entity) =>
        new()
        {
            SonarrId = entity.SonarrId,
            SeriesTvdbId = entity.SeriesTvdbId,
            SeasonNumber = entity.SeasonNumber,
            StoredFileCount = entity.StoredFileCount,
            StoredEpisodeCount = entity.StoredEpisodeCount,
            StoredBytes = entity.StoredBytes,
            LatestAiredUtc = entity.LatestAiredUtc,
            LatestAddedUtc = entity.LatestAddedUtc,
            EpisodePlays = entity.EpisodePlays,
            DistinctViewers = entity.DistinctViewers,
            LastWatchedUtc = entity.LastWatchedUtc,
            WatchWindowStartUtc = entity.WatchWindowStartUtc,
            PolicyVersion = entity.PolicyVersion,
            EvaluatedUtc = entity.EvaluatedUtc,
            IsEligible = entity.IsEligible,
            IsProtected = entity.IsProtected,
            TotalScore = entity.TotalScore,
            EligibilityFindings = SeasonFindings(entity, "Eligibility"),
            ProtectionFindings = SeasonFindings(entity, "Protection"),
            ScoringFindings = SeasonFindings(entity, "Scoring"),
            Contributions = entity
                .Contributions
                .OrderBy(c => c.Position)
                .Select(c => new TvScoreContribution(c.RuleId,
                    c.DisplayName,
                    c.NormalizedValue,
                    c.Weight,
                    c.WeightedValue,
                    c.Explanation))
                .ToList(),
            Files = entity
                .Files
                .OrderBy(f => f.EpisodeFileId)
                .Select(f => new TvSeasonFile(f.EpisodeFileId, f.SizeBytes))
                .ToList(),
            Episodes = entity
                .Episodes
                .OrderBy(e => e.EpisodeId)
                .Select(e => new TvSeasonEpisode(e.EpisodeId, e.EpisodeFileId))
                .ToList(),
        };

    private static IReadOnlyList<TvFinding> SeasonFindings(TvSeasonSnapshotEntity entity, string stage) =>
        entity
            .Findings
            .Where(f => f.Stage == stage)
            .OrderBy(f => f.Position)
            .Select(f => new TvFinding(f.Code, f.Message))
            .ToList();

    /// <summary>
    ///     Rebuilds the stored Seerr request summary. A missing or inconsistent count, latest date, or "Seerr" timestamp
    ///     gives null, which means unavailable, as for movies.
    /// </summary>
    private static RequestHistorySummary? SeerrRequests(TvSnapshotEntity entity)
    {
        if (entity.SeerrRequestCount is not { } count ||
            count < 0 ||
            count == 0 != entity.SeerrLatestRequestedUtc is null ||
            entity.SourceTimestamps.SingleOrDefault(t => t.Source == "Seerr") is not { } asOf)
            return null;

        return new(count, entity.SeerrLatestRequestedUtc, asOf.AsOfUtc);
    }

    private static TvRankingItem ToItem(TvSnapshotEntity entity) =>
        new()
        {
            SonarrId = entity.SonarrId,
            TvdbId = entity.TvdbId,
            TmdbId = entity.TmdbId,
            ImdbId = entity.ImdbId,
            Title = entity.Title,
            Year = entity.Year,
            Lifecycle = entity.Lifecycle,
            InventoryComplete = entity.InventoryComplete,
            StoredFileCount = entity.StoredFileCount,
            StoredEpisodeCount = entity.StoredEpisodeCount,
            StoredBytes = entity.StoredBytes,
            LatestAiredUtc = entity.LatestAiredUtc,
            LatestAddedUtc = entity.LatestAddedUtc,
            EpisodePlays = entity.EpisodePlays,
            DistinctViewers = entity.DistinctViewers,
            LastWatchedUtc = entity.LastWatchedUtc,
            AudienceRating = entity.AudienceRating,
            AudienceVotes = entity.AudienceVotes,
            PolicyVersion = entity.PolicyVersion,
            EvaluatedUtc = entity.EvaluatedUtc,
            InventoryAsOfUtc = entity.SourceTimestamps.Single(t => t.Source == "Sonarr")
                .AsOfUtc,
            MetadataAsOfUtc = entity.SourceTimestamps.SingleOrDefault(t => t.Source == "Tmdb")
                ?.AsOfUtc,
            WatchAsOfUtc = entity.SourceTimestamps.SingleOrDefault(t => t.Source == "Tautulli")
                ?.AsOfUtc,
            SeerrAsOfUtc = SeerrRequests(entity)
                ?.AsOfUtc,
            SeerrRequestCount = SeerrRequests(entity)
                ?.RequestCount,
            SeerrLatestRequestedUtc = SeerrRequests(entity)
                ?.LatestRequestedUtc,
            SeerrLatestRequesterId = SeerrRequests(entity) is null
                ? null
                : entity.SeerrLatestRequesterId,
            WatchWindowStartUtc = entity.WatchWindowStartUtc,
            IsEligible = entity.IsEligible,
            IsProtected = entity.IsProtected,
            TotalScore = entity.TotalScore,
            EligibilityFindings = Findings(entity, "Eligibility"),
            ProtectionFindings = Findings(entity, "Protection"),
            ScoringFindings = Findings(entity, "Scoring"),
            Contributions = entity
                .Contributions
                .OrderBy(c => c.Position)
                .Select(c => new TvScoreContribution(c.RuleId,
                    c.DisplayName,
                    c.NormalizedValue,
                    c.Weight,
                    c.WeightedValue,
                    c.Explanation))
                .ToList(),
            Credits = entity
                .Credits
                .OrderBy(c => c.Position)
                .Select(c => new TvPersonCredit(c.PersonId, c.Name, Enum.Parse<TvCreditRole>(c.Role)))
                .ToList(),
        };

    private static IReadOnlyList<TvFinding> Findings(TvSnapshotEntity entity, string stage) =>
        entity
            .Findings
            .Where(f => f.Stage == stage)
            .OrderBy(f => f.Position)
            .Select(f => new TvFinding(f.Code, f.Message))
            .ToList();
}
