namespace Cleanarr.Persistence.Configurations;

internal sealed class ScoringPolicyEntityConfiguration : IEntityTypeConfiguration<ScoringPolicyEntity>
{
    public void Configure(EntityTypeBuilder<ScoringPolicyEntity> builder)
    {
        builder.ToTable("ScoringPolicies");

        builder.HasKey(p => p.Version);

        builder
            .Property(p => p.Version)
            .ValueGeneratedOnAdd();

        builder
            .Property(p => p.CreatedUtc)
            .IsRequired();

        builder
            .HasMany(p => p.RuleWeights)
            .WithOne(w => w.Policy)
            .HasForeignKey(w => w.PolicyVersion)
            .OnDelete(DeleteBehavior.Cascade);
    }
}
