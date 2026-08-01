namespace Cleanarr.Domain.Movies;

/// <summary>
///     Stable, application-owned cross-service identity for a movie. TMDb ID is the primary identity;
///     the remaining identifiers are secondary/source-specific and are optional until resolved.
/// </summary>
public sealed partial record MovieIdentity
{
    public required int TmdbId
    {
        get;

        init =>
            field = value > 0
                ? value
                : throw new ArgumentOutOfRangeException(nameof(TmdbId),
                    value,
                    "TMDb movie ID must be a positive integer.");
    }

    public string? ImdbId
    {
        get;

        init =>
            field = value is null ||
                    ImdbIdPattern()
                        .IsMatch(value)
                ? value
                : throw new ArgumentException("IMDb ID must match the pattern 'tt' followed by digits.",
                    nameof(ImdbId));
    }

    public int? RadarrId
    {
        get;

        init =>
            field = value is null || value > 0
                ? value
                : throw new ArgumentOutOfRangeException(nameof(RadarrId),
                    value,
                    "Radarr ID must be a positive integer when provided.");
    }

    public string? PlexRatingKey
    {
        get;

        init =>
            field = value is null || !string.IsNullOrWhiteSpace(value)
                ? value
                : throw new ArgumentException("Plex rating key must not be empty or whitespace when provided.",
                    nameof(PlexRatingKey));
    }

    [GeneratedRegex("^tt[0-9]+$")]
    private static partial Regex ImdbIdPattern();
}
