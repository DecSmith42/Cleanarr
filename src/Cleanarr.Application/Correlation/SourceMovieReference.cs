namespace Cleanarr.Application.Correlation;

/// <summary>The integration that reported a movie reference needing cross-service identity correlation.</summary>
public enum MovieSource
{
    Radarr,
    Sonarr,
    Plex,
    Tautulli,
    Seerr,
}

/// <summary>A source-specific reference to a movie that has not yet been correlated to a stable identity.</summary>
public sealed record SourceMovieReference
{
    public required MovieSource Source { get; init; }

    public required string SourceId
    {
        get;

        init =>
            field = !string.IsNullOrWhiteSpace(value)
                ? value
                : throw new ArgumentException("Source ID must not be empty or whitespace.", nameof(SourceId));
    } = string.Empty;
}
