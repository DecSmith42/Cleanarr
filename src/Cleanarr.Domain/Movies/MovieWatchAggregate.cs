namespace Cleanarr.Domain.Movies;

/// <summary>
///     Application-owned watch-activity inputs for a movie over a configured lookback window.
///     A missing (null) aggregate means watch data is unavailable, distinct from an aggregate reporting
///     zero plays. <see cref="LastWatchedUtc" /> being null means no plays in the lookback window (not
///     necessarily never watched), a distinct state that must not be treated as equivalent to an
///     arbitrarily old watch.
/// </summary>
public sealed class MovieWatchAggregate : IEquatable<MovieWatchAggregate>
{
    public MovieWatchAggregate(
        int totalPlaysInLookback,
        int distinctViewersInLookback,
        DateTimeOffset? lastWatchedUtc,
        DateTimeOffset lookbackWindowStartUtc,
        DateTimeOffset lookbackWindowEndUtc,
        DateTimeOffset? dataAsOfUtc)
    {
        if (totalPlaysInLookback < 0)
            throw new ArgumentOutOfRangeException(nameof(totalPlaysInLookback),
                totalPlaysInLookback,
                "Total plays cannot be negative.");

        if (distinctViewersInLookback < 0)
            throw new ArgumentOutOfRangeException(nameof(distinctViewersInLookback),
                distinctViewersInLookback,
                "Distinct viewers cannot be negative.");

        if (distinctViewersInLookback > totalPlaysInLookback)
            throw new ArgumentException("Distinct viewers cannot exceed total plays in the same lookback window.",
                nameof(distinctViewersInLookback));

        if (lookbackWindowEndUtc < lookbackWindowStartUtc)
            throw new ArgumentException("Lookback window end must not precede its start.",
                nameof(lookbackWindowEndUtc));

        TotalPlaysInLookback = totalPlaysInLookback;
        DistinctViewersInLookback = distinctViewersInLookback;
        LastWatchedUtc = lastWatchedUtc;
        LookbackWindowStartUtc = lookbackWindowStartUtc;
        LookbackWindowEndUtc = lookbackWindowEndUtc;
        DataAsOfUtc = dataAsOfUtc;
    }

    public int TotalPlaysInLookback { get; }

    public int DistinctViewersInLookback { get; }

    public DateTimeOffset? LastWatchedUtc { get; }

    public DateTimeOffset LookbackWindowStartUtc { get; }

    public DateTimeOffset LookbackWindowEndUtc { get; }

    /// <summary>
    ///     When this watch data was retrieved from its source, used to detect staleness. Null means the
    ///     freshness of this data is unknown and must be treated conservatively.
    /// </summary>
    public DateTimeOffset? DataAsOfUtc { get; }

    public bool HasEverWatched => LastWatchedUtc is not null;

    public bool Equals(MovieWatchAggregate? other) =>
        other is not null &&
        (ReferenceEquals(this, other) ||
         (TotalPlaysInLookback == other.TotalPlaysInLookback &&
          DistinctViewersInLookback == other.DistinctViewersInLookback &&
          LastWatchedUtc == other.LastWatchedUtc &&
          LookbackWindowStartUtc == other.LookbackWindowStartUtc &&
          LookbackWindowEndUtc == other.LookbackWindowEndUtc &&
          DataAsOfUtc == other.DataAsOfUtc));

    public override bool Equals(object? obj) =>
        Equals(obj as MovieWatchAggregate);

    public override int GetHashCode() =>
        HashCode.Combine(TotalPlaysInLookback,
            DistinctViewersInLookback,
            LastWatchedUtc,
            LookbackWindowStartUtc,
            LookbackWindowEndUtc);
}
