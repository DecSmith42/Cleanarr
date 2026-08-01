namespace Cleanarr.Persistence.Configurations;

internal sealed class SnapshotPersonCreditEntityConfiguration : IEntityTypeConfiguration<SnapshotPersonCreditEntity>
{
    public void Configure(EntityTypeBuilder<SnapshotPersonCreditEntity> builder)
    {
        builder.ToTable("RankingSnapshotPersonCredits");

        builder.HasKey(c => c.Id);

        builder
            .Property(c => c.DisplayName)
            .IsRequired()
            .HasMaxLength(500);

        builder
            .Property(c => c.Role)
            .IsRequired()
            .HasMaxLength(50);

        builder.HasIndex(c => new
        {
            c.SnapshotId,
            c.Position,
        });
    }
}
