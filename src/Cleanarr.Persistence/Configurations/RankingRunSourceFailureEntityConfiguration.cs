namespace Cleanarr.Persistence.Configurations;

internal sealed class
    RankingRunSourceFailureEntityConfiguration : IEntityTypeConfiguration<RankingRunSourceFailureEntity>
{
    public void Configure(EntityTypeBuilder<RankingRunSourceFailureEntity> builder)
    {
        builder.ToTable("RankingRunSourceFailures");

        builder.HasKey(f => f.Id);

        builder
            .Property(f => f.Source)
            .IsRequired()
            .HasMaxLength(50);

        builder
            .Property(f => f.ErrorMessage)
            .IsRequired()
            .HasMaxLength(2000);

        builder
            .Property(f => f.Severity)
            .IsRequired()
            .HasMaxLength(20);

        builder.HasIndex(f => f.RunId);
    }
}
