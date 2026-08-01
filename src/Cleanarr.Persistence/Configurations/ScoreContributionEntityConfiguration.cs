namespace Cleanarr.Persistence.Configurations;

internal sealed class ScoreContributionEntityConfiguration : IEntityTypeConfiguration<ScoreContributionEntity>
{
    public void Configure(EntityTypeBuilder<ScoreContributionEntity> builder)
    {
        builder.ToTable("RankingSnapshotScoreContributions");

        builder.HasKey(c => c.Id);

        builder
            .Property(c => c.RuleId)
            .IsRequired()
            .HasMaxLength(200);

        builder
            .Property(c => c.DisplayName)
            .IsRequired()
            .HasMaxLength(200);

        builder
            .Property(c => c.Explanation)
            .IsRequired()
            .HasMaxLength(2000);
    }
}
