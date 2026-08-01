namespace Cleanarr.Persistence.Configurations;

internal sealed class ScoringRuleWeightEntityConfiguration : IEntityTypeConfiguration<ScoringRuleWeightEntity>
{
    public void Configure(EntityTypeBuilder<ScoringRuleWeightEntity> builder)
    {
        builder.ToTable("ScoringRuleWeights");

        builder.HasKey(w => new
        {
            w.PolicyVersion,
            w.RuleId,
        });

        builder
            .Property(w => w.RuleId)
            .IsRequired()
            .HasMaxLength(200);
    }
}
