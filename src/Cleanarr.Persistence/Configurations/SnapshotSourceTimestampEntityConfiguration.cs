namespace Cleanarr.Persistence.Configurations;

internal sealed class
    SnapshotSourceTimestampEntityConfiguration : IEntityTypeConfiguration<SnapshotSourceTimestampEntity>
{
    public void Configure(EntityTypeBuilder<SnapshotSourceTimestampEntity> builder)
    {
        builder.ToTable("RankingSnapshotSourceTimestamps");

        builder.HasKey(t => t.Id);

        builder
            .Property(t => t.SourceName)
            .IsRequired()
            .HasMaxLength(50);
    }
}
