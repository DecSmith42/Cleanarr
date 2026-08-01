namespace Cleanarr.Persistence.Entities;

/// <summary>Persisted application-owned TMDb metadata for one movie.</summary>
public sealed class TmdbMovieMetadataEntity
{
    public int TmdbMovieId { get; set; }

    public DateTimeOffset CachedUtc { get; set; }

    public List<TmdbMovieCreditEntity> Credits { get; set; } = [];

    public List<TmdbMovieProductionCompanyEntity> ProductionCompanies { get; set; } = [];
}
