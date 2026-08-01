namespace Cleanarr.Persistence.Configurations;

internal sealed class ProtectionFindingEntityConfiguration : IEntityTypeConfiguration<ProtectionFindingEntity>
{
    public void Configure(EntityTypeBuilder<ProtectionFindingEntity> builder)
    {
        builder.ToTable("RankingSnapshotProtectionFindings");

        builder.HasKey(f => f.Id);

        builder
            .Property(f => f.Reason)
            .IsRequired()
            .HasMaxLength(50);

        builder
            .Property(f => f.Explanation)
            .IsRequired()
            .HasMaxLength(2000);
    }
}
