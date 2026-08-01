namespace Cleanarr.Persistence.Entities;

public sealed class TmdbMovieCreditEntity
{
    public Guid Id { get; set; }

    public int TmdbMovieId { get; set; }

    public int TmdbPersonId { get; set; }

    public string DisplayName { get; set; } = string.Empty;

    public string Role { get; set; } = string.Empty;

    public int Position { get; set; }
}
