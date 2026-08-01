namespace Cleanarr.Domain.Movies;

/// <summary>The role a person played in a movie's production, used to scope person allowlist protection.</summary>
public enum CreditRole
{
    Cast,
    Director,
    Writer,
    OtherCrew,
}

/// <summary>A single stable TMDb person credit on a movie, scoped to the role they held.</summary>
public sealed record MoviePersonCredit
{
    public required int TmdbPersonId
    {
        get;

        init =>
            field = value > 0
                ? value
                : throw new ArgumentOutOfRangeException(nameof(TmdbPersonId),
                    value,
                    "TMDb person ID must be a positive integer.");
    }

    public required string DisplayName
    {
        get;

        init =>
            field = !string.IsNullOrWhiteSpace(value)
                ? value
                : throw new ArgumentException("Person display name must not be empty or whitespace.",
                    nameof(DisplayName));
    } = string.Empty;

    public required CreditRole Role { get; init; }
}

/// <summary>
///     Application-owned cast/crew/production-company inputs for a movie, used only to evaluate person and
///     company allowlist protection. A missing (null) <see cref="MovieCredits" /> on
///     <see cref="MovieScoringInput" /> means this data is entirely unavailable, distinct from a movie that
///     simply has no credited people or companies.
/// </summary>
public sealed record MovieCredits
{
    public required IReadOnlyList<MoviePersonCredit> People { get; init; }

    public required IReadOnlyList<int> ProductionCompanyTmdbIds { get; init; }
}
