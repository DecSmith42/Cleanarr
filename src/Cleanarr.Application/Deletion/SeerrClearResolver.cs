using System.Net;
using System.Text.Json;
using Cleanarr.Domain.Television;

namespace Cleanarr.Application.Deletion;

/// <summary>
///     What the Seerr clear needs to know about one deleted item, taken from the attempt's audit context after its
///     <c>Deleted</c> outcome was recorded (design 09 section 9.2). It holds stable IDs and instants only.
/// </summary>
/// <param name="MediaKind">
///     The attempt's media kind: <see cref="DeletionMediaKind.Movie" /> or <see cref="DeletionMediaKind.Series" />.
/// </param>
/// <param name="ManagerId">The Radarr movie ID or Sonarr series ID that was deleted.</param>
/// <param name="TmdbId">The TMDb movie ID of a movie.</param>
/// <param name="SeriesCatalog">
///     For a series, every series identity revalidation saw, the deleted one under its metadata-resolved identity, so
///     the TV request rules judge conflicts exactly as request protection does. Null for a movie.
/// </param>
/// <param name="RankingStartedUtc">When the ranking run the admin acted on started, as revalidation read it.</param>
/// <param name="AttemptedUtc">When the deletion attempt began.</param>
public sealed record SeerrClearRequest(
    DeletionMediaKind MediaKind,
    int ManagerId,
    int? TmdbId,
    IReadOnlyList<SeriesIdentity>? SeriesCatalog,
    DateTimeOffset? RankingStartedUtc,
    DateTimeOffset AttemptedUtc
);

/// <summary>
///     What resolution decided: send one DELETE for <see cref="MediaId" />, or send nothing and record
///     <see cref="Result" /> (Skipped or Failed).
/// </summary>
public sealed record SeerrClearResolution
{
    private SeerrClearResolution(int? mediaId, SeerrClearResult? result)
    {
        MediaId = mediaId;
        Result = result;
    }

    /// <summary>The one media record to clear, or null when nothing is sent.</summary>
    public int? MediaId { get; }

    /// <summary>The Skipped or Failed result when nothing is sent; null for a plan.</summary>
    public SeerrClearResult? Result { get; }

    public static SeerrClearResolution Plan(int mediaId) =>
        new(mediaId > 0
                ? mediaId
                : throw new ArgumentOutOfRangeException(nameof(mediaId), mediaId, "A media ID must be positive."),
            null);

    public static SeerrClearResolution Skip(SeerrClearSkipReason reason) =>
        new(null, SeerrClearResult.Skipped(reason));

    public static SeerrClearResolution Fail(SeerrClearFailureCategory category) =>
        new(null, SeerrClearResult.Failed(category));
}

/// <summary>
///     Finds the Seerr media record to clear after a confirmed deletion (design 09 section 9.2): reads the API key's
///     permissions and the full request history, both read only, and decides. It never reads Radarr or Sonarr and never
///     re-checks the deletion, which is already recorded. <see cref="Resolve" /> is the pure decision.
/// </summary>
public sealed class SeerrClearResolver(ISeerrClient client)
{
    /// <summary>
    ///     Subtracted from the cut-off, because a request's time is Seerr's clock and the cut-off is Cleanarr's: the margin
    ///     errs towards keeping a request. A code constant, not configuration.
    /// </summary>
    public static readonly TimeSpan ClockSkewMargin = TimeSpan.FromMinutes(10);

    /// <summary>
    ///     Reads <c>auth/me</c> (through the status read) and then the full request history, and decides. Throws whatever
    ///     the reads throw; the auditor records that as Failed with its category, and sends nothing.
    /// </summary>
    public async Task<SeerrClearResolution> ResolveAsync(SeerrClearRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        // Facts revalidation should have recorded; without them nothing can be judged, so nothing is read or sent.
        if (!HasTarget(request) || request.RankingStartedUtc is null)
            return SeerrClearResolution.Fail(SeerrClearFailureCategory.Unexpected);

        var status = await client
            .GetStatusAsync(cancellationToken)
            .ConfigureAwait(false);

        if (!status.CanManageRequests)
            return SeerrClearResolution.Fail(SeerrClearFailureCategory.PermissionDenied);

        var history = await client
            .GetRequestHistoryAsync(null, cancellationToken)
            .ConfigureAwait(false);

        // A partial history would hide requests; the client already refuses one, and this refuses anything else.
        if (history.CoversSinceUtc is not null)
            return SeerrClearResolution.Fail(SeerrClearFailureCategory.InvalidResponse);

        return Resolve(history.Requests, request);
    }

    /// <summary>
    ///     The earlier of the ranking run's start and the attempt's start, minus <see cref="ClockSkewMargin" />. A request
    ///     at or after it is one the admin could not have seen.
    /// </summary>
    public static DateTimeOffset CutOff(DateTimeOffset rankingStartedUtc, DateTimeOffset attemptedUtc) =>
        (rankingStartedUtc < attemptedUtc
            ? rankingStartedUtc
            : attemptedUtc) -
        ClockSkewMargin;

    /// <summary>
    ///     The decision, in order: no matching request is NothingToClear; requests on more than one media record, a
    ///     request without a media ID, or a TV identity conflict or gap is Ambiguous; a request at or after the cut-off is
    ///     RequestedSinceRanking; a 4K request, or a 4K status other than unknown or deleted (a missing one included), is
    ///     Shared4k; otherwise the plan is that one record. Every request on the record takes part, declined ones too,
    ///     because Seerr's delete removes them all.
    /// </summary>
    public static SeerrClearResolution Resolve(IReadOnlyList<SeerrMediaRequest> requests, SeerrClearRequest request)
    {
        ArgumentNullException.ThrowIfNull(requests);
        ArgumentNullException.ThrowIfNull(request);

        if (!HasTarget(request) || request.RankingStartedUtc is not { } rankingStartedUtc)
            return SeerrClearResolution.Fail(SeerrClearFailureCategory.Unexpected);

        var (matched, ambiguous) = request.MediaKind == DeletionMediaKind.Movie
            ? (MediaRequestIndex.RequestsForMovie(requests, request.TmdbId!.Value), false)
            : MediaRequestIndex.RequestsForSeries(requests,
                request.SeriesCatalog!.Single(series => series.SonarrId == request.ManagerId),
                request.SeriesCatalog!);

        if (matched.Count == 0 && !ambiguous)
            return SeerrClearResolution.Skip(SeerrClearSkipReason.NothingToClear);

        var mediaIds = matched
            .Select(match => match.MediaId)
            .Distinct()
            .ToList();

        if (ambiguous || mediaIds is not [{ } mediaId])
            return SeerrClearResolution.Skip(SeerrClearSkipReason.Ambiguous);

        var cutOff = CutOff(rankingStartedUtc, request.AttemptedUtc);

        if (matched.Any(match => match.RequestedUtc >= cutOff))
            return SeerrClearResolution.Skip(SeerrClearSkipReason.RequestedSinceRanking);

        if (matched.Any(match => match.Is4k ||
                                 match.MediaStatus4k is not (SeerrMediaStatus.Unknown or SeerrMediaStatus.Deleted)))
            return SeerrClearResolution.Skip(SeerrClearSkipReason.Shared4k);

        return SeerrClearResolution.Plan(mediaId);
    }

    /// <summary>
    ///     The category of an exception thrown while resolving, before anything was sent. 401 and 403 are a missing
    ///     permission, any other status or a transport failure is an unavailable service.
    /// </summary>
    public static SeerrClearFailureCategory CategorizeRead(Exception exception, CancellationToken cancellationToken) =>
        exception switch
        {
            SeerrNotConfiguredException => SeerrClearFailureCategory.NotConfigured,
            OperationCanceledException when cancellationToken.IsCancellationRequested =>
                SeerrClearFailureCategory.Cancelled,
            OperationCanceledException or TimeoutException => SeerrClearFailureCategory.Timeout,
            HttpRequestException { StatusCode: null, InnerException: TimeoutException } =>
                SeerrClearFailureCategory.Timeout,
            HttpRequestException { StatusCode: HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden } =>
                SeerrClearFailureCategory.PermissionDenied,
            JsonException or InvalidDataException => SeerrClearFailureCategory.InvalidResponse,
            HttpRequestException or IOException => SeerrClearFailureCategory.ServiceUnavailable,
            _ => SeerrClearFailureCategory.Unexpected,
        };

    /// <summary>
    ///     The result of a DELETE that was sent and threw (design 09 section 9.4). An error status Seerr answered is
    ///     Failed: 403 a missing permission, a 5xx an unavailable service, any other an invalid response. Anything without
    ///     a readable answer is Unknown, because Seerr may have removed the record: a timeout, a transport failure, a
    ///     redirect or an unreadable answer. An unconfigured client throws before sending, so that is Failed.
    /// </summary>
    public static SeerrClearResult CategorizeSendFailure(Exception exception) =>
        exception switch
        {
            SeerrNotConfiguredException => SeerrClearResult.Failed(SeerrClearFailureCategory.NotConfigured),
            HttpRequestException { StatusCode: HttpStatusCode.Forbidden } =>
                SeerrClearResult.Failed(SeerrClearFailureCategory.PermissionDenied),
            HttpRequestException { StatusCode: { } status } when (int)status is >= 500 and <= 599 =>
                SeerrClearResult.Failed(SeerrClearFailureCategory.ServiceUnavailable),
            HttpRequestException { StatusCode: { } status } when (int)status is >= 400 and <= 499 =>
                SeerrClearResult.Failed(SeerrClearFailureCategory.InvalidResponse),
            HttpRequestException { StatusCode: not null } =>
                SeerrClearResult.Unknown(SeerrClearFailureCategory.InvalidResponse),
            HttpRequestException { InnerException: TimeoutException } or OperationCanceledException
                or TimeoutException => SeerrClearResult.Unknown(SeerrClearFailureCategory.Timeout),
            HttpRequestException or IOException =>
                SeerrClearResult.Unknown(SeerrClearFailureCategory.ServiceUnavailable),
            JsonException or InvalidDataException => SeerrClearResult.Unknown(SeerrClearFailureCategory.InvalidResponse),
            _ => SeerrClearResult.Unknown(SeerrClearFailureCategory.Unexpected),
        };

    /// <summary>The result of a DELETE Seerr answered with a success status: only 204 is Cleared.</summary>
    public static SeerrClearResult CategorizeSendResult(SeerrMediaRecordDeleteResult result) =>
        result == SeerrMediaRecordDeleteResult.Deleted
            ? SeerrClearResult.Cleared
            : SeerrClearResult.Failed(SeerrClearFailureCategory.InvalidResponse);

    private static bool HasTarget(SeerrClearRequest request) =>
        request.MediaKind switch
        {
            DeletionMediaKind.Movie => request.TmdbId is > 0,
            DeletionMediaKind.Series => request.SeriesCatalog is { } catalog &&
                                        catalog.Count(series => series.SonarrId == request.ManagerId) == 1,
            _ => false,
        };
}
