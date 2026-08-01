namespace Cleanarr.Persistence.Configurations;

internal sealed class TmdbMovieMetadataEntityConfiguration : IEntityTypeConfiguration<TmdbMovieMetadataEntity>
{
    public void Configure(EntityTypeBuilder<TmdbMovieMetadataEntity> builder)
    {
        builder.ToTable("TmdbMovieMetadata");
        builder.HasKey(metadata => metadata.TmdbMovieId);

        builder
            .Property(metadata => metadata.TmdbMovieId)
            .ValueGeneratedNever();

        builder
            .HasMany(metadata => metadata.Credits)
            .WithOne()
            .HasForeignKey(credit => credit.TmdbMovieId)
            .OnDelete(DeleteBehavior.Cascade);

        builder
            .HasMany(metadata => metadata.ProductionCompanies)
            .WithOne()
            .HasForeignKey(company => company.TmdbMovieId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}
