namespace Cleanarr.Persistence.Configurations;

/// <summary>
///     The multi-volume storage tables: per-snapshot allocations and per-run volume measurements, separately for movies
///     and TV. Volume and group names are configuration labels, bounded by the volume-name rule (32 characters) and the
///     16-volume limit.
/// </summary>
internal static class StorageEntityConfigurations
{
    /// <summary>A volume name: <c>^[a-z][a-z0-9_]{0,31}$</c>.</summary>
    private const int VolumeNameLength = 32;

    /// <summary>A group name: up to 16 member names joined with <c>" + "</c>.</summary>
    private const int GroupNameLength = 600;

    /// <summary>A lowercase hex SHA-256.</summary>
    internal const int FingerprintLength = 64;

    public static void Configure(ModelBuilder model)
    {
        var movieAllocation = model.Entity<RankingSnapshotStorageAllocationEntity>();
        movieAllocation.ToTable("RankingSnapshotStorageAllocations");
        movieAllocation.HasKey(a => a.SnapshotId);

        movieAllocation
            .Property(a => a.VolumeName)
            .HasMaxLength(VolumeNameLength);

        movieAllocation
            .HasOne<RankingSnapshotEntity>()
            .WithOne()
            .HasForeignKey<RankingSnapshotStorageAllocationEntity>(a => a.SnapshotId)
            .OnDelete(DeleteBehavior.Cascade);

        var tvAllocation = model.Entity<TvSnapshotStorageAllocationEntity>();
        tvAllocation.ToTable("TvSnapshotStorageAllocations");

        tvAllocation.HasKey(a => new
        {
            a.RunId,
            a.SonarrId,
        });

        tvAllocation
            .Property(a => a.SonarrId)
            .ValueGeneratedNever();

        tvAllocation
            .Property(a => a.VolumeName)
            .HasMaxLength(VolumeNameLength);

        tvAllocation
            .HasOne<TvSnapshotEntity>()
            .WithOne()
            .HasForeignKey<TvSnapshotStorageAllocationEntity>(a => new
            {
                a.RunId,
                a.SonarrId,
            })
            .OnDelete(DeleteBehavior.Cascade);

        var movieMeasurement = model.Entity<RankingRunVolumeMeasurementEntity>();
        movieMeasurement.ToTable("RankingRunVolumeMeasurements");
        movieMeasurement.HasKey(m => m.Id);

        movieMeasurement
            .Property(m => m.VolumeName)
            .IsRequired()
            .HasMaxLength(VolumeNameLength);

        movieMeasurement
            .Property(m => m.GroupName)
            .HasMaxLength(GroupNameLength);

        movieMeasurement
            .HasIndex(m => new
            {
                m.RunId,
                m.VolumeName,
            })
            .IsUnique();

        movieMeasurement
            .HasOne<RankingRunEntity>()
            .WithMany()
            .HasForeignKey(m => m.RunId)
            .OnDelete(DeleteBehavior.Cascade);

        var tvMeasurement = model.Entity<TvRunVolumeMeasurementEntity>();
        tvMeasurement.ToTable("TvRunVolumeMeasurements");
        tvMeasurement.HasKey(m => m.Id);

        tvMeasurement
            .Property(m => m.VolumeName)
            .IsRequired()
            .HasMaxLength(VolumeNameLength);

        tvMeasurement
            .Property(m => m.GroupName)
            .HasMaxLength(GroupNameLength);

        tvMeasurement
            .HasIndex(m => new
            {
                m.RunId,
                m.VolumeName,
            })
            .IsUnique();

        tvMeasurement
            .HasOne<TvRunEntity>()
            .WithMany()
            .HasForeignKey(m => m.RunId)
            .HasPrincipalKey(r => r.Id)
            .OnDelete(DeleteBehavior.Cascade);

        model
            .Entity<RankingRunEntity>()
            .Property(r => r.StorageLayoutFingerprint)
            .HasMaxLength(FingerprintLength);

        model
            .Entity<TvRunEntity>()
            .Property(r => r.StorageLayoutFingerprint)
            .HasMaxLength(FingerprintLength);
    }
}
