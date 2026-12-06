using Cleanarr.Application.Deletion;
using Cleanarr.Domain.Television;
using Cleanarr.Seerr;
using Cleanarr.Seerr.Models;

namespace Cleanarr.Application.Tests.Deletion;

/// <summary>
///     Design 09 section 9.2: resolving the Seerr record to clear. Each skip reason, the cut-off and its margin, matching
///     exactly as request protection does, and the permission and history reads.
/// </summary>
public sealed class SeerrClearResolverTests
{
    private static readonly DateTimeOffset AttemptUtc = new(2026, 10, 1, 9, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset RankingUtc = AttemptUtc.AddHours(-2);
    private static readonly DateTimeOffset CutOff = RankingUtc - TimeSpan.FromMinutes(10);
    private static readonly DateTimeOffset Old = RankingUtc.AddDays(-30);

    // Movies

    [Fact]
    public void AMovieWithOneRecord_IsPlanned()
    {
        var resolution = SeerrClearResolver.Resolve([Movie(1, 603, Old, 77), Movie(2, 603, Old.AddDays(1), 77)],
            MovieRequest(603));

        Assert.Equal(77, resolution.MediaId);
        Assert.Null(resolution.Result);
    }

    [Fact]
    public void AMovieWithNoRequest_IsNothingToClear_EvenWhenAnotherItemShares_ItsNumber()
    {
        // TMDb movie and TV IDs are separate namespaces.
        var resolution = SeerrClearResolver.Resolve([Movie(1, 604, Old, 77), Tv(2, 603, 900, Old, 78)],
            MovieRequest(603));

        AssertSkipped(SeerrClearSkipReason.NothingToClear, resolution);
    }

    [Fact]
    public void AMovieOnTwoRecords_IsAmbiguous()
    {
        var resolution = SeerrClearResolver.Resolve([Movie(1, 603, Old, 77), Movie(2, 603, Old, 78)], MovieRequest(603));

        AssertSkipped(SeerrClearSkipReason.Ambiguous, resolution);
    }

    [Fact]
    public void ARequestWithoutAMediaId_IsAmbiguous()
    {
        var resolution = SeerrClearResolver.Resolve([Movie(1, 603, Old, 77), Movie(2, 603, Old, null)],
            MovieRequest(603));

        AssertSkipped(SeerrClearSkipReason.Ambiguous, resolution);
    }

    [Fact]
    public void ARequestAtExactlyTheCutOff_IsRequestedSinceRanking()
    {
        var resolution = SeerrClearResolver.Resolve([Movie(1, 603, Old, 77), Movie(2, 603, CutOff, 77)],
            MovieRequest(603));

        AssertSkipped(SeerrClearSkipReason.RequestedSinceRanking, resolution);
    }

    [Fact]
    public void ARequestInsideTheMargin_BeforeTheRankingStarted_IsRequestedSinceRanking()
    {
        var resolution = SeerrClearResolver.Resolve([Movie(1, 603, RankingUtc.AddMinutes(-5), 77)], MovieRequest(603));

        AssertSkipped(SeerrClearSkipReason.RequestedSinceRanking, resolution);
    }

    [Fact]
    public void ARequestJustBeforeTheCutOff_IsCleared()
    {
        var resolution = SeerrClearResolver.Resolve([Movie(1, 603, CutOff.AddTicks(-1), 77)], MovieRequest(603));

        Assert.Equal(77, resolution.MediaId);
    }

    [Fact]
    public void TheCutOff_IsTheEarlierOfTheRankingAndTheAttempt_LessTheMargin()
    {
        Assert.Equal(CutOff, SeerrClearResolver.CutOff(RankingUtc, AttemptUtc));

        // A ranking stamped after the attempt (clock skew) never moves the cut-off past the attempt.
        Assert.Equal(AttemptUtc.AddMinutes(-10), SeerrClearResolver.CutOff(AttemptUtc.AddHours(1), AttemptUtc));
        Assert.Equal(TimeSpan.FromMinutes(10), SeerrClearResolver.ClockSkewMargin);
    }

    [Fact]
    public void ARequestMadeAfterTheDelete_IsRequestedSinceRanking()
    {
        var resolution = SeerrClearResolver.Resolve([Movie(1, 603, Old, 77), Movie(2, 603, AttemptUtc.AddMinutes(1), 77)],
            MovieRequest(603));

        AssertSkipped(SeerrClearSkipReason.RequestedSinceRanking, resolution);
    }

    [Fact]
    public void AFourKRequest_IsShared4k()
    {
        var resolution = SeerrClearResolver.Resolve([Movie(1, 603, Old, 77), Movie(2, 603, Old, 77, is4k: true)],
            MovieRequest(603));

        AssertSkipped(SeerrClearSkipReason.Shared4k, resolution);
    }

    [Theory]
    [InlineData(SeerrMediaStatus.Pending)]
    [InlineData(SeerrMediaStatus.Processing)]
    [InlineData(SeerrMediaStatus.PartiallyAvailable)]
    [InlineData(SeerrMediaStatus.Available)]
    [InlineData(SeerrMediaStatus.Blocklisted)]
    [InlineData(null)]
    public void AFourKStatusOtherThanUnknownOrDeleted_IsShared4k(SeerrMediaStatus? status4k)
    {
        var resolution = SeerrClearResolver.Resolve([Movie(1, 603, Old, 77, status4k: status4k)], MovieRequest(603));

        AssertSkipped(SeerrClearSkipReason.Shared4k, resolution);
    }

    [Theory]
    [InlineData(SeerrMediaStatus.Unknown)]
    [InlineData(SeerrMediaStatus.Deleted)]
    public void AFourKStatusOfUnknownOrDeleted_IsCleared(SeerrMediaStatus status4k)
    {
        var resolution = SeerrClearResolver.Resolve([Movie(1, 603, Old, 77, status4k: status4k)], MovieRequest(603));

        Assert.Equal(77, resolution.MediaId);
    }

    [Fact]
    public void ADeclinedRequest_TakesPart_BecauseTheDeleteRemovesIt()
    {
        var declined = Movie(2, 603, CutOff.AddMinutes(1), 77) with
        {
            State = SeerrRequestState.Declined,
        };

        var resolution = SeerrClearResolver.Resolve([Movie(1, 603, Old, 77), declined], MovieRequest(603));

        AssertSkipped(SeerrClearSkipReason.RequestedSinceRanking, resolution);
    }

    [Fact]
    public void TheChecks_RunInOrder_AmbiguityBeforeRecencyBeforeFourK()
    {
        Assert.Equal(SeerrClearSkipReason.Ambiguous,
            SeerrClearResolver.Resolve([Movie(1, 603, AttemptUtc, 77, is4k: true), Movie(2, 603, Old, 78)],
                    MovieRequest(603))
                .Result!.Reason);

        Assert.Equal(SeerrClearSkipReason.RequestedSinceRanking,
            SeerrClearResolver.Resolve([Movie(1, 603, AttemptUtc, 77, is4k: true)], MovieRequest(603))
                .Result!.Reason);
    }

    [Fact]
    public void MissingFacts_FailUnexpectedWithoutAPlan()
    {
        var noStart = MovieRequest(603) with
        {
            RankingStartedUtc = null,
        };

        var noTmdb = MovieRequest(603) with
        {
            TmdbId = null,
        };

        var season = MovieRequest(603) with
        {
            MediaKind = DeletionMediaKind.Season,
        };

        foreach (var request in new[] { noStart, noTmdb, season })
        {
            var resolution = SeerrClearResolver.Resolve([Movie(1, 603, Old, 77)], request);

            Assert.Null(resolution.MediaId);
            Assert.Equal(SeerrClearFailureCategory.Unexpected, resolution.Result!.FailureCategory);
        }
    }

    // Series: TVDb or TMDb TV, with stage 1's conflict rules.

    [Theory]
    [InlineData(900, null)]
    [InlineData(null, 100)]
    [InlineData(900, 100)]
    public void ASeries_MatchesOnTvdbOrTmdbTv(int? tvdb, int? tmdb)
    {
        var series = new SeriesIdentity(9, tvdb, tmdb, null);

        var resolution = SeerrClearResolver.Resolve([Tv(1, 100, 900, Old, 88)], SeriesRequest(series, [series]));

        Assert.Equal(88, resolution.MediaId);
    }

    [Fact]
    public void ASeriesRequestWhoseIdsNameDifferentSeries_IsAmbiguous()
    {
        var target = new SeriesIdentity(9, 900, 100, null);
        var other = new SeriesIdentity(10, 901, 101, null);

        // TMDb TV names the target, TVDb names another series.
        var resolution = SeerrClearResolver.Resolve([Tv(1, 100, 901, Old, 88)], SeriesRequest(target, [target, other]));

        AssertSkipped(SeerrClearSkipReason.Ambiguous, resolution);
    }

    [Fact]
    public void ASeriesRequestWithAnotherTvdbId_IsAmbiguous_EvenWithoutTheOtherSeriesInTheCatalog()
    {
        var target = new SeriesIdentity(9, 900, 100, null);

        var resolution = SeerrClearResolver.Resolve([Tv(1, 100, 905, Old, 88)], SeriesRequest(target, [target]));

        AssertSkipped(SeerrClearSkipReason.Ambiguous, resolution);
    }

    [Fact]
    public void AConflictOfAnyAge_IsAmbiguous()
    {
        var target = new SeriesIdentity(9, 900, 100, null);
        var other = new SeriesIdentity(10, 901, 101, null);

        var resolution = SeerrClearResolver.Resolve([Tv(1, 100, 900, Old, 88), Tv(2, 100, 901, Old.AddYears(-5), 88)],
            SeriesRequest(target, [target, other]));

        AssertSkipped(SeerrClearSkipReason.Ambiguous, resolution);
    }

    [Fact]
    public void ASeriesWithoutATmdbId_AndARequestWithoutATvdbId_IsAmbiguous()
    {
        var target = new SeriesIdentity(9, 900, null, null);

        var resolution = SeerrClearResolver.Resolve([Tv(1, 100, 900, Old, 88), Tv(2, 555, null, Old, 89)],
            SeriesRequest(target, [target]));

        AssertSkipped(SeerrClearSkipReason.Ambiguous, resolution);
    }

    [Fact]
    public void ASeriesThatOwnsNoRequest_IsAmbiguousNotNothingToClear_WhenARequestCouldBeItsOwn()
    {
        var target = new SeriesIdentity(9, 900, 100, null);
        var other = new SeriesIdentity(10, 901, 101, null);

        // Only a conflicting request names the target: it owns none, yet the request could be its own.
        AssertSkipped(SeerrClearSkipReason.Ambiguous,
            SeerrClearResolver.Resolve([Tv(1, 100, 901, Old, 88)], SeriesRequest(target, [target, other])));

        // No TMDb TV ID, and a request with no TVDb ID that matches nothing: it might be this series' request.
        var noTmdb = new SeriesIdentity(9, 900, null, null);

        AssertSkipped(SeerrClearSkipReason.Ambiguous,
            SeerrClearResolver.Resolve([Tv(2, 555, null, Old, 89)], SeriesRequest(noTmdb, [noTmdb])));
    }

    [Fact]
    public void AnotherSeriesRequests_AreNotThisSeries()
    {
        var target = new SeriesIdentity(9, 900, 100, null);
        var other = new SeriesIdentity(10, 901, 101, null);

        var resolution = SeerrClearResolver.Resolve([Tv(1, 101, 901, AttemptUtc, 89)], SeriesRequest(target, [target, other]));

        AssertSkipped(SeerrClearSkipReason.NothingToClear, resolution);
    }

    [Fact]
    public void ASeriesTargetMissingFromTheCatalog_FailsUnexpected()
    {
        var target = new SeriesIdentity(9, 900, 100, null);
        var request = SeriesRequest(target, [new SeriesIdentity(10, 901, 101, null)]);

        var resolution = SeerrClearResolver.Resolve([Tv(1, 100, 900, Old, 88)], request);

        Assert.Equal(SeerrClearFailureCategory.Unexpected, resolution.Result!.FailureCategory);
    }

    // The reads

    [Fact]
    public async Task ResolveAsync_ReadsPermissionsThenTheFullHistory()
    {
        var client = new ScriptedSeerrClient
        {
            Requests = [Movie(1, 603, Old, 77)],
        };

        var resolution = await new SeerrClearResolver(client).ResolveAsync(MovieRequest(603), CancellationToken.None);

        Assert.Equal(77, resolution.MediaId);
        Assert.Equal(["status", "history:full"], client.Calls);
    }

    [Fact]
    public async Task ResolveAsync_WithoutManageRequests_IsPermissionDenied_AndReadsNoHistory()
    {
        var client = new ScriptedSeerrClient
        {
            CanManageRequests = false,
            Requests = [Movie(1, 603, Old, 77)],
        };

        var resolution = await new SeerrClearResolver(client).ResolveAsync(MovieRequest(603), CancellationToken.None);

        Assert.Equal(SeerrClearFailureCategory.PermissionDenied, resolution.Result!.FailureCategory);
        Assert.Equal(["status"], client.Calls);
    }

    [Fact]
    public async Task ResolveAsync_WithMissingFacts_ReadsNothing()
    {
        var client = new ScriptedSeerrClient();

        var resolution = await new SeerrClearResolver(client).ResolveAsync(MovieRequest(603) with
            {
                RankingStartedUtc = null,
            },
            CancellationToken.None);

        Assert.Equal(SeerrClearFailureCategory.Unexpected, resolution.Result!.FailureCategory);
        Assert.Empty(client.Calls);
    }

    [Fact]
    public async Task ResolveAsync_PassesTheTokenAndPropagatesAReadFailure()
    {
        using var cancellation = new CancellationTokenSource();
        var failure = new InvalidDataException("Seerr request history was truncated.");

        var client = new ScriptedSeerrClient
        {
            HistoryFailure = failure,
        };

        var thrown = await Assert.ThrowsAsync<InvalidDataException>(() =>
            new SeerrClearResolver(client).ResolveAsync(MovieRequest(603), cancellation.Token));

        Assert.Same(failure, thrown);
        Assert.Equal(cancellation.Token, client.LastToken);
    }

    [Fact]
    public async Task ThePlannedFollowUp_ForAClient_ResolvesThroughItAndSendsWithNoToken()
    {
        var client = new ScriptedSeerrClient
        {
            Requests = [Movie(1, 603, Old, 77)],
        };

        var followUp = SeerrClearFollowUp.For(client);

        Assert.True(followUp.SeerrConfigured);
        Assert.Equal(77, (await followUp.ResolveAsync(MovieRequest(603), CancellationToken.None)).MediaId);
        Assert.Equal(SeerrMediaRecordDeleteResult.Deleted, await followUp.SendAsync(77));
        Assert.Equal([77], client.Deleted);
        Assert.Equal(CancellationToken.None, client.LastToken);
        Assert.False(SeerrClearFollowUp.For(new UnconfiguredSeerrClient()).SeerrConfigured);
    }

    private static void AssertSkipped(SeerrClearSkipReason reason, SeerrClearResolution resolution)
    {
        Assert.Null(resolution.MediaId);
        Assert.Equal(SeerrClearState.Skipped, resolution.Result!.State);
        Assert.Equal(reason, resolution.Result.Reason);
    }

    private static SeerrClearRequest MovieRequest(int tmdbId) =>
        new(DeletionMediaKind.Movie, 42, tmdbId, null, RankingUtc, AttemptUtc);

    private static SeerrClearRequest SeriesRequest(SeriesIdentity series, IReadOnlyList<SeriesIdentity> catalog) =>
        new(DeletionMediaKind.Series, series.SonarrId, null, catalog, RankingUtc, AttemptUtc);

    private static SeerrMediaRequest Movie(
        int requestId,
        int tmdbId,
        DateTimeOffset requestedUtc,
        int? mediaId,
        bool is4k = false,
        SeerrMediaStatus? status4k = SeerrMediaStatus.Unknown) =>
        new(requestId,
            SeerrMediaKind.Movie,
            tmdbId,
            null,
            SeerrRequestState.Approved,
            is4k,
            false,
            requestedUtc,
            7,
            "Synthetic Requester A")
        {
            MediaId = mediaId,
            MediaStatus4k = status4k,
        };

    private static SeerrMediaRequest Tv(int requestId, int tmdbTvId, int? tvdbId, DateTimeOffset requestedUtc, int? mediaId) =>
        new(requestId,
            SeerrMediaKind.Tv,
            tmdbTvId,
            tvdbId,
            SeerrRequestState.Approved,
            false,
            false,
            requestedUtc,
            7,
            "Synthetic Requester A")
        {
            MediaId = mediaId,
            MediaStatus4k = SeerrMediaStatus.Unknown,
        };

    private sealed class ScriptedSeerrClient : ISeerrClient
    {
        public bool CanManageRequests { get; init; } = true;

        public IReadOnlyList<SeerrMediaRequest> Requests { get; init; } = [];

        public Exception? HistoryFailure { get; init; }

        public List<string> Calls { get; } = [];

        public List<int> Deleted { get; } = [];

        public CancellationToken LastToken { get; private set; }

        public bool IsConfigured => true;

        public Task<SeerrServerStatus> GetStatusAsync(CancellationToken cancellationToken = default)
        {
            Calls.Add("status");
            LastToken = cancellationToken;

            return Task.FromResult(new SeerrServerStatus("3.5.2", true, false, CanManageRequests));
        }

        public Task<SeerrRequestHistory> GetRequestHistoryAsync(
            DateTimeOffset? since,
            CancellationToken cancellationToken = default)
        {
            Calls.Add(since is null
                ? "history:full"
                : "history:since");

            LastToken = cancellationToken;

            return HistoryFailure is null
                ? Task.FromResult(new SeerrRequestHistory(Requests, AttemptUtc, since))
                : Task.FromException<SeerrRequestHistory>(HistoryFailure);
        }

        public Task<SeerrUserList> GetUsersAsync(CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<SeerrMediaRecordDeleteResult> DeleteMediaRecordAsync(
            int mediaId,
            CancellationToken cancellationToken = default)
        {
            Deleted.Add(mediaId);
            LastToken = cancellationToken;

            return Task.FromResult(SeerrMediaRecordDeleteResult.Deleted);
        }
    }
}
