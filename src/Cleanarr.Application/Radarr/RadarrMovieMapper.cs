namespace Cleanarr.Application.Radarr;

/// <summary>
///     Maps Radarr's integration DTOs (<see cref="RadarrMovie" />) into application-owned
///     <see cref="MovieIdentity" />, <see cref="MovieReleaseInfo" />, <see cref="MovieFileState" />, and
///     <see cref="MovieRatings" /> models. This keeps Radarr DTOs from leaking past the application
///     boundary into the domain or scoring layers. Radarr is the primary source of stable movie identity,
///     so its TMDb ID is trusted directly.
/// </summary>
public static partial class RadarrMovieMapper
{
    /// <summary>
    ///     Builds a stable identity from a Radarr movie. Returns null when Radarr reports no positive TMDb
    ///     ID, since a movie without a stable primary identity cannot be correlated or safely ranked.
    /// </summary>
    public static MovieIdentity? TryMapIdentity(RadarrMovie movie)
    {
        ArgumentNullException.ThrowIfNull(movie);

        if (movie.TmdbId <= 0)
            return null;

        return new()
        {
            TmdbId = movie.TmdbId,
            ImdbId = NormalizeImdbId(movie.ImdbId),
            RadarrId = movie.Id > 0
                ? movie.Id
                : null,
        };
    }

    public static MovieReleaseInfo MapRelease(RadarrMovie movie)
    {
        ArgumentNullException.ThrowIfNull(movie);

        return new()
        {
            InCinemasUtc = movie.InCinemas,
            PhysicalReleaseUtc = movie.PhysicalRelease,
            DigitalReleaseUtc = movie.DigitalRelease,
            GenericReleaseDateUtc = movie.ReleaseDate,
        };
    }

    public static MovieFileState MapFileState(RadarrMovie movie)
    {
        ArgumentNullException.ThrowIfNull(movie);

        var sizeBytes = movie.MovieFile?.Size ?? movie.SizeOnDisk;

        return new()
        {
            HasFile = movie.HasFile,
            FileSizeBytes = sizeBytes is >= 0
                ? sizeBytes
                : null,
            AddedUtc = EffectiveAddedUtc(movie),
        };
    }

    /// <summary>
    ///     The movie folder and the embedded movie file's path, as Radarr reports them, for storage allocation. The
    ///     folder decides the volume. A movie with no file reports no file path, and a null file path is kept as null,
    ///     which the allocator ignores.
    /// </summary>
    public static ArrStorageLocation MapStorageLocation(RadarrMovie movie)
    {
        ArgumentNullException.ThrowIfNull(movie);

        return new(movie.Path,
            movie.MovieFile is { } file
                ? [file.Path]
                : []);
    }

    /// <summary>
    ///     The later of when the Radarr record was created and when its current file was imported, so a movie
    ///     monitored for years but downloaded yesterday still gets the recently-added grace period. Either date
    ///     being unknown, including a reported file without file details, makes the result unknown rather than
    ///     falling back to the other date.
    /// </summary>
    private static DateTimeOffset? EffectiveAddedUtc(RadarrMovie movie)
    {
        if (movie.Added is not { } added)
            return null;

        if (movie.MovieFile is not { } file)
            return movie.HasFile
                ? null
                : added;

        return file.DateAdded is { } imported
            ? imported > added
                ? imported
                : added
            : null;
    }

    /// <summary>
    ///     Maps Radarr's Metacritic rating to the application critic score and its TMDb rating to the
    ///     audience score. Radarr reports a zero value with zero votes for a rating it does not have; that
    ///     is mapped to an absent rating rather than a favorable (zero) score. <paramref name="asOfUtc" />
    ///     stamps the retrieval instant so freshness can be judged downstream.
    /// </summary>
    public static MovieRatings MapRatings(RadarrMovie movie, DateTimeOffset asOfUtc)
    {
        ArgumentNullException.ThrowIfNull(movie);

        return new()
        {
            Critic = MapRating(movie.Ratings?.Metacritic, RatingScale.ZeroToHundred, asOfUtc),
            Audience = MapRating(movie.Ratings?.Tmdb, RatingScale.ZeroToTen, asOfUtc),
        };
    }

    private static RatingValue? MapRating(RadarrRating? rating, RatingScale scale, DateTimeOffset asOfUtc)
    {
        if (rating is null || rating.Value <= 0m)
            return null;

        var maximum = scale == RatingScale.ZeroToHundred
            ? 100m
            : 10m;

        if (rating.Value > maximum)
            return null;

        return new(rating.Value,
            scale,
            rating.Votes > 0
                ? rating.Votes
                : null,
            asOfUtc);
    }

    private static string? NormalizeImdbId(string? imdbId) =>
        !string.IsNullOrWhiteSpace(imdbId) &&
        ImdbIdPattern()
            .IsMatch(imdbId)
            ? imdbId
            : null;

    [GeneratedRegex("^tt[0-9]+$")]
    private static partial Regex ImdbIdPattern();
}
