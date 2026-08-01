namespace Cleanarr.Domain.Movies;

/// <summary>
///     Application-owned critic/audience rating inputs for a movie. Either rating may be absent when a
///     source does not provide one; absence must be handled explicitly by scoring rules rather than
///     treated as a favorable (or unfavorable) score.
/// </summary>
public sealed record MovieRatings
{
    public RatingValue? Critic { get; init; }

    public RatingValue? Audience { get; init; }
}
