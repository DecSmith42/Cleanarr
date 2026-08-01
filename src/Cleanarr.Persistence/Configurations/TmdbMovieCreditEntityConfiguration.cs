namespace Cleanarr.Persistence.Configurations;

internal sealed class TmdbMovieCreditEntityConfiguration : IEntityTypeConfiguration<TmdbMovieCreditEntity>
{
    public void Configure(EntityTypeBuilder<TmdbMovieCreditEntity> builder)
    {
        builder.ToTable("TmdbMovieCredits");
        builder.HasKey(credit => credit.Id);

        builder
            .Property(credit => credit.DisplayName)
            .IsRequired()
            .HasMaxLength(500);

        builder
            .Property(credit => credit.Role)
            .IsRequired()
            .HasMaxLength(50);

        builder.HasIndex(credit => new
        {
            credit.TmdbMovieId,
            credit.Position,
        });
    }
}
