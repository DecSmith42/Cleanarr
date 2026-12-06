namespace Cleanarr.Persistence;

/// <summary>
///     The EF Core SQLite context for Cleanarr's versioned scoring policy, protection rules, cached
///     movie identity mappings, ranking run/snapshot/contribution history, the deletion audit trail and its reviews, and
///     automation policies, runs and the kill switch, and the notification settings and delivery records. Stores no
///     API credentials and no individual user activity: only stable identifiers, aggregate scoring inputs/outputs,
///     configuration, and deletion outcomes.
/// </summary>
public sealed class CleanarrDbContext(DbContextOptions<CleanarrDbContext> options) : DbContext(options)
{
    public DbSet<ScoringPolicyEntity> ScoringPolicies => Set<ScoringPolicyEntity>();

    public DbSet<ScoringRuleWeightEntity> ScoringRuleWeights => Set<ScoringRuleWeightEntity>();

    public DbSet<ProtectionRuleEntity> ProtectionRules => Set<ProtectionRuleEntity>();

    public DbSet<MovieIdentityMappingEntity> MovieIdentityMappings => Set<MovieIdentityMappingEntity>();

    public DbSet<TmdbMovieMetadataEntity> TmdbMovieMetadata => Set<TmdbMovieMetadataEntity>();

    public DbSet<TmdbMovieCreditEntity> TmdbMovieCredits => Set<TmdbMovieCreditEntity>();

    public DbSet<TmdbMovieProductionCompanyEntity> TmdbMovieProductionCompanies =>
        Set<TmdbMovieProductionCompanyEntity>();

    public DbSet<RankingRunEntity> RankingRuns => Set<RankingRunEntity>();

    public DbSet<RankingRunSourceFailureEntity> RankingRunSourceFailures => Set<RankingRunSourceFailureEntity>();

    public DbSet<RankingSnapshotEntity> RankingSnapshots => Set<RankingSnapshotEntity>();

    public DbSet<EligibilityFindingEntity> EligibilityFindings => Set<EligibilityFindingEntity>();

    public DbSet<ProtectionFindingEntity> ProtectionFindings => Set<ProtectionFindingEntity>();

    public DbSet<SnapshotPersonCreditEntity> SnapshotPersonCredits => Set<SnapshotPersonCreditEntity>();

    public DbSet<SnapshotSourceTimestampEntity> SnapshotSourceTimestamps => Set<SnapshotSourceTimestampEntity>();

    public DbSet<ScoreContributionEntity> ScoreContributions => Set<ScoreContributionEntity>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.ApplyConfiguration(new ScoringPolicyEntityConfiguration());
        modelBuilder.ApplyConfiguration(new ScoringRuleWeightEntityConfiguration());
        modelBuilder.ApplyConfiguration(new ProtectionRuleEntityConfiguration());
        modelBuilder.ApplyConfiguration(new MovieIdentityMappingEntityConfiguration());
        modelBuilder.ApplyConfiguration(new TmdbMovieMetadataEntityConfiguration());
        modelBuilder.ApplyConfiguration(new TmdbMovieCreditEntityConfiguration());
        modelBuilder.ApplyConfiguration(new TmdbMovieProductionCompanyEntityConfiguration());
        modelBuilder.ApplyConfiguration(new RankingRunEntityConfiguration());
        modelBuilder.ApplyConfiguration(new RankingRunSourceFailureEntityConfiguration());
        modelBuilder.ApplyConfiguration(new RankingSnapshotEntityConfiguration());
        modelBuilder.ApplyConfiguration(new EligibilityFindingEntityConfiguration());
        modelBuilder.ApplyConfiguration(new ProtectionFindingEntityConfiguration());
        modelBuilder.ApplyConfiguration(new SnapshotPersonCreditEntityConfiguration());
        modelBuilder.ApplyConfiguration(new SnapshotSourceTimestampEntityConfiguration());
        modelBuilder.ApplyConfiguration(new ScoreContributionEntityConfiguration());
        TvEntityConfigurations.Configure(modelBuilder);
        StorageEntityConfigurations.Configure(modelBuilder);
        DeletionAuditEntityConfigurations.Configure(modelBuilder);
        AutomationEntityConfigurations.Configure(modelBuilder);
        NotificationEntityConfigurations.Configure(modelBuilder);
    }
}
