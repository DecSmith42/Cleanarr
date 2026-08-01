namespace Cleanarr.Persistence.Configurations;

internal sealed class
    TmdbMovieProductionCompanyEntityConfiguration : IEntityTypeConfiguration<TmdbMovieProductionCompanyEntity>
{
    public void Configure(EntityTypeBuilder<TmdbMovieProductionCompanyEntity> builder)
    {
        builder.ToTable("TmdbMovieProductionCompanies");
        builder.HasKey(company => company.Id);

        builder.HasIndex(company => new
        {
            company.TmdbMovieId,
            company.Position,
        });
    }
}
