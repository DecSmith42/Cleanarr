namespace Cleanarr.Application.Requests;

/// <summary>
///     Which Seerr requests count toward request protection. The default follows the owner decision for roadmap item 3:
///     every request except a declined one counts, including 4K requests and Seerr's automatic (watchlist) requests. A
///     state Seerr adds later reads as <see cref="SeerrRequestState.Unknown" /> and counts, which is the conservative
///     choice.
/// </summary>
public sealed record RequestCountingOptions
{
    /// <summary>The owner-decided default.</summary>
    public static RequestCountingOptions Default { get; } = new();

    /// <summary>Request states that never count. Declined only, by default.</summary>
    public IReadOnlySet<SeerrRequestState> ExcludedStates { get; init; } =
        new HashSet<SeerrRequestState> { SeerrRequestState.Declined };

    /// <summary>Whether 4K requests count. True by default.</summary>
    public bool Count4kRequests { get; init; } = true;

    /// <summary>Whether Seerr's automatic requests count. True by default.</summary>
    public bool CountAutoRequests { get; init; } = true;

    /// <summary>Whether <paramref name="request" /> counts.</summary>
    public bool Counts(SeerrMediaRequest request) =>
        !ExcludedStates.Contains(request.State) &&
        (Count4kRequests || !request.Is4k) &&
        (CountAutoRequests || !request.IsAutoRequest);
}
