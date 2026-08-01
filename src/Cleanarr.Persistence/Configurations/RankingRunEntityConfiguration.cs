namespace Cleanarr.Persistence.Configurations;

internal sealed class RankingRunEntityConfiguration : IEntityTypeConfiguration<RankingRunEntity>
{
    public void Configure(EntityTypeBuilder<RankingRunEntity> builder)
    {
        builder.ToTable("RankingRuns");

        builder.HasKey(r => r.Id);

        builder
            .Property(r => r.Status)
            .IsRequired()
            .HasMaxLength(50);

        builder
            .Property(r => r.StartedUtc)
            .IsRequired();

        builder.HasIndex(r => r.StartedUtc);

        builder
            .HasMany(r => r.Failures)
            .WithOne(f => f.Run)
            .HasForeignKey(f => f.RunId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}
