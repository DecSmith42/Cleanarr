namespace Cleanarr.Persistence.Configurations;

internal sealed class MovieIdentityMappingEntityConfiguration : IEntityTypeConfiguration<MovieIdentityMappingEntity>
{
    public void Configure(EntityTypeBuilder<MovieIdentityMappingEntity> builder)
    {
        builder.ToTable("MovieIdentityMappings");

        builder.HasKey(m => m.Id);

        builder
            .Property(m => m.Source)
            .IsRequired()
            .HasMaxLength(50);

        builder
            .Property(m => m.SourceId)
            .IsRequired()
            .HasMaxLength(200);

        builder
            .Property(m => m.ImdbId)
            .HasMaxLength(20);

        builder
            .Property(m => m.PlexRatingKey)
            .HasMaxLength(200);

        builder
            .Property(m => m.Confidence)
            .IsRequired()
            .HasMaxLength(50);

        builder
            .HasIndex(m => new
            {
                m.Source,
                m.SourceId,
            })
            .IsUnique();
    }
}
