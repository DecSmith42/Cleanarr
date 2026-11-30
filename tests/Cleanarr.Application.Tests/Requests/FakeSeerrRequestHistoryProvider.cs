using Cleanarr.Application.Requests;
using Cleanarr.Seerr;
using Cleanarr.Seerr.Models;

namespace Cleanarr.Application.Tests.Requests;

/// <summary>
///     A configurable <see cref="ISeerrRequestHistoryProvider" />. Unconfigured by default, as a host with no
///     <c>Seerr</c> section is. A configured fake returns <see cref="Requests" /> filtered to <c>since</c>, as the client
///     does, or throws <see cref="Failure" />. Every read is recorded with its <c>since</c>.
/// </summary>
public sealed class FakeSeerrRequestHistoryProvider : ISeerrRequestHistoryProvider
{
    public List<SeerrMediaRequest> Requests { get; } = [];

    public Exception? Failure { get; set; }

    public DateTimeOffset RetrievedUtc { get; set; } = DateTimeOffset.UnixEpoch;

    /// <summary>The <c>since</c> of every read, in order, including reads that then failed.</summary>
    public List<DateTimeOffset?> Calls { get; } = [];

    /// <summary>Runs at the start of every read, so a test can record the order of source calls.</summary>
    public Action? OnRead { get; set; }

    public bool IsConfigured { get; set; }

    public Task<SeerrRequestHistory> GetHistoryAsync(
        DateTimeOffset? since,
        CancellationToken cancellationToken = default)
    {
        Calls.Add(since);
        OnRead?.Invoke();
        cancellationToken.ThrowIfCancellationRequested();

        if (!IsConfigured)
            throw new SeerrNotConfiguredException();

        if (Failure is not null)
            throw Failure;

        return Task.FromResult(new SeerrRequestHistory(Requests
                .Where(request => since is null || request.RequestedUtc >= since)
                .OrderByDescending(request => request.RequestedUtc)
                .ThenByDescending(request => request.RequestId)
                .ToList(),
            RetrievedUtc,
            since));
    }

    /// <summary>A configured, healthy fake holding <paramref name="requests" />.</summary>
    public static FakeSeerrRequestHistoryProvider Healthy(params SeerrMediaRequest[] requests)
    {
        var provider = new FakeSeerrRequestHistoryProvider
        {
            IsConfigured = true,
        };

        provider.Requests.AddRange(requests);

        return provider;
    }

    /// <summary>A movie request with a synthetic requester.</summary>
    public static SeerrMediaRequest Movie(
        int requestId,
        int tmdbId,
        DateTimeOffset requestedUtc,
        SeerrRequestState state = SeerrRequestState.Approved,
        string? requester = "Synthetic Requester A",
        int? requesterId = 7) =>
        new(requestId, SeerrMediaKind.Movie, tmdbId, null, state, false, false, requestedUtc, requesterId, requester);

    /// <summary>A TV request with a synthetic requester.</summary>
    public static SeerrMediaRequest Tv(
        int requestId,
        int tmdbTvId,
        int? tvdbId,
        DateTimeOffset requestedUtc,
        SeerrRequestState state = SeerrRequestState.Approved,
        string? requester = "Synthetic Requester A",
        int? requesterId = 7) =>
        new(requestId, SeerrMediaKind.Tv, tmdbTvId, tvdbId, state, false, false, requestedUtc, requesterId, requester);
}
