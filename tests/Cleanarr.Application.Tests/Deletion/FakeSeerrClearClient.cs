using System.Net;
using Cleanarr.Seerr;
using Cleanarr.Seerr.Models;

namespace Cleanarr.Application.Tests.Deletion;

/// <summary>
///     A configurable <see cref="ISeerrClient" /> for the management services' Seerr clear (design 09 section 9). It is
///     configured with a key that can manage requests and holds no requests by default. Every call is recorded by name,
///     and every media record DELETE by ID; <see cref="DeleteFailure" /> makes the DELETE throw instead. It never reads
///     users.
/// </summary>
public sealed class FakeSeerrClearClient : ISeerrClient
{
    public bool IsConfigured { get; set; } = true;

    public bool CanManageRequests { get; set; } = true;

    public List<SeerrMediaRequest> Requests { get; } = [];

    public DateTimeOffset RetrievedUtc { get; set; } = DateTimeOffset.UnixEpoch;

    /// <summary>Thrown by every DELETE once set; the DELETE is still recorded as sent.</summary>
    public Exception? DeleteFailure { get; set; }

    /// <summary>Every call, in order: <c>status</c>, <c>history</c> or <c>delete</c>.</summary>
    public List<string> Calls { get; } = [];

    /// <summary>The media ID of every DELETE, in order.</summary>
    public List<int> Deleted { get; } = [];

    /// <summary>The token each DELETE was given.</summary>
    public List<CancellationToken> DeleteTokens { get; } = [];

    public Task<SeerrServerStatus> GetStatusAsync(CancellationToken cancellationToken = default)
    {
        Calls.Add("status");
        ThrowIfNotConfigured();

        return Task.FromResult(new SeerrServerStatus("3.5.2", true, false, CanManageRequests));
    }

    public Task<SeerrRequestHistory> GetRequestHistoryAsync(
        DateTimeOffset? since,
        CancellationToken cancellationToken = default)
    {
        Calls.Add("history");
        ThrowIfNotConfigured();

        return Task.FromResult(new SeerrRequestHistory(Requests
                .Where(request => since is null || request.RequestedUtc >= since)
                .OrderByDescending(request => request.RequestedUtc)
                .ThenByDescending(request => request.RequestId)
                .ToList(),
            RetrievedUtc,
            since));
    }

    public Task<SeerrUserList> GetUsersAsync(CancellationToken cancellationToken = default) =>
        throw new NotSupportedException("The Seerr clear never reads users.");

    public Task<SeerrMediaRecordDeleteResult> DeleteMediaRecordAsync(
        int mediaId,
        CancellationToken cancellationToken = default)
    {
        Calls.Add("delete");
        ThrowIfNotConfigured();
        Deleted.Add(mediaId);
        DeleteTokens.Add(cancellationToken);

        return DeleteFailure is null
            ? Task.FromResult(SeerrMediaRecordDeleteResult.Deleted)
            : Task.FromException<SeerrMediaRecordDeleteResult>(DeleteFailure);
    }

    /// <summary>A 403, as Seerr answers a key without <c>MANAGE_REQUESTS</c>.</summary>
    public static HttpRequestException Forbidden() =>
        new("Seerr returned HTTP status 403.", null, HttpStatusCode.Forbidden);

    /// <summary>No answer: the outcome is unknown.</summary>
    public static HttpRequestException TimedOut() =>
        new("The Seerr request timed out.", new TimeoutException());

    /// <summary>A movie request on media record <paramref name="mediaId" />, with no 4K data.</summary>
    public static SeerrMediaRequest Movie(int requestId, int tmdbId, DateTimeOffset requestedUtc, int mediaId) =>
        new(requestId,
            SeerrMediaKind.Movie,
            tmdbId,
            null,
            SeerrRequestState.Approved,
            false,
            false,
            requestedUtc,
            7,
            null)
        {
            MediaId = mediaId,
            MediaStatus4k = SeerrMediaStatus.Unknown,
        };

    /// <summary>A TV request on media record <paramref name="mediaId" />, with no 4K data.</summary>
    public static SeerrMediaRequest Tv(
        int requestId,
        int tmdbTvId,
        int? tvdbId,
        DateTimeOffset requestedUtc,
        int mediaId) =>
        new(requestId,
            SeerrMediaKind.Tv,
            tmdbTvId,
            tvdbId,
            SeerrRequestState.Completed,
            false,
            false,
            requestedUtc,
            7,
            null)
        {
            MediaId = mediaId,
            MediaStatus4k = SeerrMediaStatus.Unknown,
        };

    private void ThrowIfNotConfigured()
    {
        if (!IsConfigured)
            throw new SeerrNotConfiguredException();
    }
}
