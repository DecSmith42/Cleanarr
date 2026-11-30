namespace Cleanarr.Domain.Requests;

/// <summary>
///     The aggregate Seerr request history of one movie or one whole series: how many counted requests exist and
///     when the latest one was made. It never carries a requester, so nothing built from it can name one. A null
///     summary on an input means the history was unavailable, incomplete, or not gathered, which is never the same
///     as zero requests.
/// </summary>
public sealed record RequestHistorySummary
{
    /// <summary>Creates a summary. A latest request date must be present exactly when the count is positive.</summary>
    /// <param name="requestCount">The number of counted requests. Zero or more.</param>
    /// <param name="latestRequestedUtc">The latest counted request's time; null exactly when the count is 0.</param>
    /// <param name="asOfUtc">When Seerr was read.</param>
    public RequestHistorySummary(int requestCount, DateTimeOffset? latestRequestedUtc, DateTimeOffset asOfUtc)
    {
        if (requestCount < 0)
            throw new ArgumentOutOfRangeException(nameof(requestCount),
                requestCount,
                "Request count cannot be negative.");

        if (requestCount == 0 != latestRequestedUtc is null)
            throw new ArgumentException("A latest request date is required exactly when the request count is positive.",
                nameof(latestRequestedUtc));

        RequestCount = requestCount;
        LatestRequestedUtc = latestRequestedUtc;
        AsOfUtc = asOfUtc;
    }

    /// <summary>The number of counted requests. Get-only, so <c>with</c> cannot break the invariant.</summary>
    public int RequestCount { get; }

    /// <summary>The latest counted request's creation time; null exactly when the count is zero.</summary>
    public DateTimeOffset? LatestRequestedUtc { get; }

    /// <summary>When Seerr was read. Freshness is judged against this instant.</summary>
    public DateTimeOffset AsOfUtc { get; init; }
}
