namespace Cleanarr.Persistence.Configurations;

internal sealed class ProtectionRuleEntityConfiguration : IEntityTypeConfiguration<ProtectionRuleEntity>
{
    public void Configure(EntityTypeBuilder<ProtectionRuleEntity> builder)
    {
        builder.ToTable("ProtectionRules");

        builder.HasKey(r => r.Id);

        builder
            .Property(r => r.Reason)
            .IsRequired()
            .HasMaxLength(50);

        builder
            .Property(r => r.ExternalId)
            .IsRequired()
            .HasMaxLength(200);

        builder
            .Property(r => r.DisplayLabel)
            .IsRequired()
            .HasMaxLength(500);

        builder
            .Property(r => r.Role)
            .HasMaxLength(50);

        builder
            .HasIndex(r => new
            {
                r.Reason,
                r.ExternalId,
                r.Role,
            })
            .IsUnique();

        builder.HasIndex(r => r.IsActive);
    }
}
