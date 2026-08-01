namespace Cleanarr.Domain.Movies;

/// <summary>
///     Application-owned release-date inputs for a movie. Which date is authoritative for eligibility
///     (digital, falling back to physical, falling back to the best available date) is a scoring-rule
///     concern and is intentionally not decided here.
/// </summary>
public sealed record MovieReleaseInfo
{
    public DateTimeOffset? InCinemasUtc { get; init; }

    public DateTimeOffset? PhysicalReleaseUtc { get; init; }

    public DateTimeOffset? DigitalReleaseUtc { get; init; }

    /// <summary>
    ///     The best available release date reported by the source system when no specific
    ///     theatrical/physical/digital date is known.
    /// </summary>
    public DateTimeOffset? GenericReleaseDateUtc { get; init; }

    public bool HasAnyReleaseDate =>
        InCinemasUtc is not null ||
        PhysicalReleaseUtc is not null ||
        DigitalReleaseUtc is not null ||
        GenericReleaseDateUtc is not null;

    /// <summary>
    ///     The release date used to decide when a movie is authoritatively "released": digital release,
    ///     falling back to physical release, falling back to the best available generic release date.
    ///     Theatrical (<see cref="InCinemasUtc" />) is intentionally excluded from this fallback chain, since
    ///     it does not represent availability of a file worth keeping in the library.
    /// </summary>
    public DateTimeOffset? EffectiveReleaseUtc => DigitalReleaseUtc ?? PhysicalReleaseUtc ?? GenericReleaseDateUtc;
}
