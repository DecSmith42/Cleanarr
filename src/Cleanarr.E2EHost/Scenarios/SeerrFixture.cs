namespace Cleanarr.E2EHost.Scenarios;

/// <summary>
///     Synthetic Seerr requests for the E2E scenarios. Every ID, name and date is synthetic. Shared scenarios keep both
///     request rules off, so these requests change no rankable, protected or recommended row there; isolated tests turn
///     the rules on. Each call builds a new list, so a test that adds a request to one host's fake never changes
///     another host's data. Every request names its own Seerr media record (<see cref="SeerrMediaRequest.MediaId" />)
///     with no 4K data, so clearing a deleted item's record (design 09) can resolve it; the IDs differ from every TMDb
///     and Sonarr ID in the scenarios.
/// </summary>
internal static class SeerrFixture
{
    public const string RequesterAName = "Synthetic Requester A";
    public const string RequesterBName = "Synthetic Requester B";

    public const int RequesterAId = 7_001;
    public const int RequesterBId = 7_002;
    public const int EmailShapedRequesterId = 7_003;

    /// <summary>
    ///     Requested 10 days before the scenario instant. Harbor Signal is already protected by its Radarr import list,
    ///     so turning the movie rule on adds a protection without changing which movie is recommended.
    /// </summary>
    public const int RecentlyRequestedMovieId = 100_001;

    /// <summary>Requested 400 days before the scenario instant: outside any default window, so it stays rankable.</summary>
    public const int LongAgoRequestedMovieId = 100_002;

    /// <summary>Has one consistent request inside the default 90-day window.</summary>
    public const int RequestedSeriesId = SeriesFixture.BaselineId;

    /// <summary>The series whose TMDb TV ID the conflicting request carries. Otherwise deletable.</summary>
    public const int ConflictTmdbSeriesId = SeriesFixture.UnwatchedId;

    /// <summary>The series whose TVDb ID the conflicting request carries.</summary>
    public const int ConflictTvdbSeriesId = SeriesFixture.ManualId;

    /// <summary>The Seerr media record of the Harbor Signal request.</summary>
    public const int RecentlyRequestedMovieMediaId = 60_001;

    /// <summary>The Seerr media record of the Silent Foundry request, which a Seerr clear after its deletion removes.</summary>
    public const int LongAgoRequestedMovieMediaId = 60_002;

    /// <summary>The Seerr media record of the Cobalt Observatory request, which a Seerr clear after its deletion removes.</summary>
    public const int RequestedSeriesMediaId = 60_003;

    /// <summary>The Seerr media record of the conflicting TV request.</summary>
    public const int ConflictRequestMediaId = 60_004;

    public static readonly TimeSpan RecentlyRequestedMovieAge = TimeSpan.FromDays(10);
    public static readonly TimeSpan LongAgoRequestedMovieAge = TimeSpan.FromDays(400);
    public static readonly TimeSpan RequestedSeriesAge = TimeSpan.FromDays(20);
    public static readonly TimeSpan ConflictRequestAge = TimeSpan.FromDays(5);

    /// <summary>
    ///     An email-shaped display name, built at runtime under the reserved <c>.example</c> top-level domain. Seerr
    ///     falls back to the email address when a user has no display name.
    /// </summary>
    public static string EmailShapedRequesterName { get; } =
        string.Concat("synthetic.requester", "@", "requests", ".example");

    /// <summary>Every requester display text in this fixture, for privacy assertions.</summary>
    public static IReadOnlyList<string> RequesterTexts { get; } =
        [RequesterAName, RequesterBName, EmailShapedRequesterName];

    /// <summary>The Populated scenario's requests.</summary>
    public static IReadOnlyList<SeerrMediaRequest> Populated(DateTimeOffset utcNow) =>
    [
        OnRecord(MovieRequest(1,
                RecentlyRequestedMovieId,
                utcNow - RecentlyRequestedMovieAge,
                RequesterAId,
                RequesterAName),
            RecentlyRequestedMovieMediaId),
        OnRecord(MovieRequest(2,
                LongAgoRequestedMovieId,
                utcNow - LongAgoRequestedMovieAge,
                EmailShapedRequesterId,
                EmailShapedRequesterName),
            LongAgoRequestedMovieMediaId),
        OnRecord(TvRequest(3,
                RequestedSeriesId,
                SeriesTvdbId(RequestedSeriesId),
                utcNow - RequestedSeriesAge,
                RequesterBId,
                RequesterBName),
            RequestedSeriesMediaId),

        // One request whose TMDb TV ID names one series and whose TVDb ID names another.
        OnRecord(TvRequest(4,
                ConflictTmdbSeriesId,
                SeriesTvdbId(ConflictTvdbSeriesId),
                utcNow - ConflictRequestAge,
                RequesterAId,
                RequesterAName),
            ConflictRequestMediaId),
    ];

    /// <summary>
    ///     Places <paramref name="request" /> on the Seerr media record <paramref name="mediaId" />, whose 4K status is
    ///     unknown (no 4K data), as Seerr reports a record that only ever had a regular request.
    /// </summary>
    public static SeerrMediaRequest OnRecord(SeerrMediaRequest request, int mediaId) =>
        request with
        {
            MediaId = mediaId,
            MediaStatus4k = SeerrMediaStatus.Unknown,
        };

    /// <summary>A movie request, with the display name mapped the way the real client maps it.</summary>
    public static SeerrMediaRequest MovieRequest(
        int requestId,
        int tmdbMovieId,
        DateTimeOffset requestedUtc,
        int requesterId,
        string? displayName) =>
        new(requestId,
            SeerrMediaKind.Movie,
            tmdbMovieId,
            null,
            SeerrRequestState.Approved,
            false,
            false,
            requestedUtc,
            requesterId,
            DisplayName(displayName));

    /// <summary>A TV request, with the display name mapped the way the real client maps it.</summary>
    public static SeerrMediaRequest TvRequest(
        int requestId,
        int tmdbTvId,
        int? tvdbId,
        DateTimeOffset requestedUtc,
        int requesterId,
        string? displayName) =>
        new(requestId,
            SeerrMediaKind.Tv,
            tmdbTvId,
            tvdbId,
            SeerrRequestState.Completed,
            false,
            false,
            requestedUtc,
            requesterId,
            DisplayName(displayName));

    /// <summary>The TVDb ID <see cref="SeriesFixture" /> gives a series.</summary>
    public static int SeriesTvdbId(int sonarrId) =>
        sonarrId + 1_000_000;

    /// <summary>
    ///     The real client drops a blank display name and one that looks like an email address (contains <c>@</c>),
    ///     so the fake never holds one either.
    /// </summary>
    private static string? DisplayName(string? raw) =>
        string.IsNullOrWhiteSpace(raw) || raw.Contains('@', StringComparison.Ordinal)
            ? null
            : raw;
}
