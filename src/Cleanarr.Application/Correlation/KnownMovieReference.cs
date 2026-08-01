namespace Cleanarr.Application.Correlation;

/// <summary>
///     A movie whose stable cross-service identity is already known, typically because Radarr reported it
///     directly. Used as the anchor set for IMDb-only and title/year fallback correlation, since Radarr's
///     TMDb ID is the primary source of truth for identity.
/// </summary>
public sealed record KnownMovieReference
{
    public required MovieIdentity Identity { get; init; }

    public required string Title
    {
        get;

        init =>
            field = !string.IsNullOrWhiteSpace(value)
                ? value
                : throw new ArgumentException("Title must not be empty or whitespace.", nameof(Title));
    } = string.Empty;

    public required int Year { get; init; }
}
