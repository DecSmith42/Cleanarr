namespace Cleanarr.Persistence.Configurations;

internal sealed class RankingSnapshotEntityConfiguration : IEntityTypeConfiguration<RankingSnapshotEntity>
{
    public void Configure(EntityTypeBuilder<RankingSnapshotEntity> builder)
    {
        builder.ToTable("RankingSnapshots");

        builder.HasKey(s => s.Id);

        builder
            .Property(s => s.ImdbId)
            .HasMaxLength(20);

        builder
            .Property(s => s.MovieTitle)
            .HasMaxLength(500);

        builder
            .Property(s => s.PlexRatingKey)
            .HasMaxLength(200);

        // RunId intentionally has no FK to RankingRunEntity: the snapshot store and run store are
        // independently usable, joined only by the shared run identifier value.
        builder.HasIndex(s => s.RunId);
        builder.HasIndex(s => s.CalculatedAtUtc);
        builder.HasIndex(s => s.TmdbId);

        builder
            .HasMany(s => s.EligibilityFindings)
            .WithOne(f => f.Snapshot)
            .HasForeignKey(f => f.SnapshotId)
            .OnDelete(DeleteBehavior.Cascade);

        builder
            .HasMany(s => s.ProtectionFindings)
            .WithOne(f => f.Snapshot)
            .HasForeignKey(f => f.SnapshotId)
            .OnDelete(DeleteBehavior.Cascade);

        builder
            .HasMany(s => s.PersonCredits)
            .WithOne(c => c.Snapshot)
            .HasForeignKey(c => c.SnapshotId)
            .OnDelete(DeleteBehavior.Cascade);

        builder
            .HasMany(s => s.SourceDataTimestamps)
            .WithOne(t => t.Snapshot)
            .HasForeignKey(t => t.SnapshotId)
            .OnDelete(DeleteBehavior.Cascade);

        builder
            .HasMany(s => s.ScoreContributions)
            .WithOne(c => c.Snapshot)
            .HasForeignKey(c => c.SnapshotId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}
