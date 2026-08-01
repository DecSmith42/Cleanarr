namespace Cleanarr.Persistence.Configurations;

internal sealed class EligibilityFindingEntityConfiguration : IEntityTypeConfiguration<EligibilityFindingEntity>
{
    public void Configure(EntityTypeBuilder<EligibilityFindingEntity> builder)
    {
        builder.ToTable("RankingSnapshotEligibilityFindings");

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
