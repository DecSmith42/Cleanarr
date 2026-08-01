namespace Cleanarr.Domain.Movies;

/// <summary>
///     The scale a <see cref="RatingValue" /> is expressed on, needed to normalize scores from different
///     rating providers before they can be compared or weighted.
/// </summary>
public enum RatingScale
{
    ZeroToTen,
    ZeroToHundred,
}

/// <summary>
///     A single rating input (e.g. a critic or audience score) with enough context to normalize and
///     judge its confidence: the scale it is expressed on, its vote count, and its data recency.
/// </summary>
public sealed class RatingValue : IEquatable<RatingValue>
{
    public RatingValue(decimal score, RatingScale scale, int? voteCount = null, DateTimeOffset? asOfUtc = null)
    {
        var maximum = scale switch
        {
            RatingScale.ZeroToTen => 10m,
            RatingScale.ZeroToHundred => 100m,
            _ => throw new ArgumentOutOfRangeException(nameof(scale), scale, "Unknown rating scale."),
        };

        if (score < 0m || score > maximum)
            throw new ArgumentOutOfRangeException(nameof(score),
                score,
                $"Score must be between 0 and {maximum} for scale {scale}.");

        if (voteCount is < 0)
            throw new ArgumentOutOfRangeException(nameof(voteCount), voteCount, "Vote count cannot be negative.");

        Score = score;
        Scale = scale;
        VoteCount = voteCount;
        AsOfUtc = asOfUtc;
    }

    public decimal Score { get; }

    public RatingScale Scale { get; }

    public int? VoteCount { get; }

    /// <summary>
    ///     When this rating was retrieved from its source, used to detect staleness. Null means the
    ///     freshness of this data is unknown and must be treated conservatively.
    /// </summary>
    public DateTimeOffset? AsOfUtc { get; }

    /// <summary>Score normalized to a 0..1 range so ratings on different scales can be compared.</summary>
    public double NormalizedScore =>
        Scale switch
        {
            RatingScale.ZeroToTen => (double)Score / 10d,
            RatingScale.ZeroToHundred => (double)Score / 100d,
            _ => throw new InvalidOperationException("Unknown rating scale."),
        };

    public bool Equals(RatingValue? other) =>
        other is not null &&
        (ReferenceEquals(this, other) ||
         (Score == other.Score && Scale == other.Scale && VoteCount == other.VoteCount && AsOfUtc == other.AsOfUtc));

    public override bool Equals(object? obj) =>
        Equals(obj as RatingValue);

    public override int GetHashCode() =>
        HashCode.Combine(Score, Scale, VoteCount, AsOfUtc);
}
