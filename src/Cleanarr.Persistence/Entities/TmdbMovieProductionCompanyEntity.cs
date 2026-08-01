namespace Cleanarr.Persistence.Entities;

public sealed class TmdbMovieProductionCompanyEntity
{
    public Guid Id { get; set; }

    public int TmdbMovieId { get; set; }

    public int TmdbProductionCompanyId { get; set; }

    public int Position { get; set; }
}
