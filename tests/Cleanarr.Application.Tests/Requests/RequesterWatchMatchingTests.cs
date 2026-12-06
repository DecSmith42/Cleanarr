using Cleanarr.Application.Ranking;
using Cleanarr.Application.Requests;
using Cleanarr.Domain.Requests;
using Cleanarr.Domain.Television;
using Cleanarr.Seerr;
using Cleanarr.Seerr.Models;
using Cleanarr.Tautulli;
using static Cleanarr.Application.Tests.Requests.FakeSeerrRequestHistoryProvider;

namespace Cleanarr.Application.Tests.Requests;

/// <summary>Design 09 §4.1, §4.2, §4.6 and §6.3: requesters, matching, buckets and fixed failure texts.</summary>
public sealed class RequesterWatchMatchingTests
{
    private static readonly DateTimeOffset Now = new(2026, 9, 19, 12, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan Lookback = TimeSpan.FromDays(365);
    private static readonly TimeSpan MinimumAge = TimeSpan.FromDays(30);

    // §4.2: matching one requester

    [Fact]
    public void Matcher_MatchesByPlexAccountOnly()
    {
        var matcher = Matcher([Seerr(1, 5001)], [Tautulli(5001)]);

        Assert.Equal((5001L, (RequesterMatchFailure?)null), matcher.Match(1));
    }

    [Fact]
    public void Matcher_EveryUnmatchedCase()
    {
        var matcher = Matcher([
                Seerr(1, null, SeerrUserKind.Local),
                Seerr(2, 6001),
                Seerr(3, 6001),
                Seerr(4, 7001),
                Seerr(5, 8001),
                Seerr(6, null, SeerrUserKind.Jellyfin),
            ],
            [Tautulli(6001), Tautulli(8001, false)]);

        Assert.Equal(RequesterMatchFailure.NoRequesterId, matcher.Match(null).Failure);
        Assert.Equal(RequesterMatchFailure.SeerrUserMissing, matcher.Match(99).Failure);
        Assert.Equal(RequesterMatchFailure.NoPlexAccount, matcher.Match(1).Failure);
        Assert.Equal(RequesterMatchFailure.NoPlexAccount, matcher.Match(6).Failure);

        // Two Seerr users sharing a Plex account are both unmatched, even though Tautulli knows the account.
        Assert.Equal(RequesterMatchFailure.AmbiguousPlexAccount, matcher.Match(2).Failure);
        Assert.Equal(RequesterMatchFailure.AmbiguousPlexAccount, matcher.Match(3).Failure);
        Assert.Equal(RequesterMatchFailure.NotInTautulli, matcher.Match(4).Failure);
        Assert.Equal(RequesterMatchFailure.HistoryNotKept, matcher.Match(5).Failure);

        Assert.All(new int?[] { null, 99, 1, 2, 3, 4, 5, 6 }, id => Assert.Null(matcher.Match(id).PlexAccountId));
    }

    [Fact]
    public void Matcher_MatchesALocalUserLinkedToAPlexAccount()
    {
        // userType is bound but never decides: a linked local user is matched, as Seerr's own watch-data route would.
        var matcher = Matcher([Seerr(1, 9001, SeerrUserKind.Local)], [Tautulli(9001)]);

        Assert.Equal(9001L, matcher.Match(1).PlexAccountId);
    }

    [Fact]
    public void Matcher_ToStringPrintsNoId()
    {
        var matcher = Matcher([Seerr(12_345, 67_890)], [Tautulli(67_890)]);

        Assert.DoesNotContain("12345", matcher.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("67890", matcher.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("12345", new RequesterRequests(12_345, Now, Now).ToString(), StringComparison.Ordinal);
    }

    // §4.6: buckets and their precedence

    [Fact]
    public void Builder_PutsEachRequesterInTheFirstBucketThatApplies()
    {
        var matcher = Matcher([
                Seerr(1, 101),
                Seerr(2, 102),
                Seerr(3, 103),
                Seerr(4, 104),
                Seerr(5, 105),
                Seerr(6, 106),
                Seerr(7, null),
            ],
            [Tautulli(101), Tautulli(102), Tautulli(103), Tautulli(104), Tautulli(105), Tautulli(106)]);

        RequesterRequests[] requesters =
        [
            // Watched beats too recent and before the window.
            new(1, Now.AddDays(-500), Now.AddDays(-1)),
            // Too recent beats before the window.
            new(2, Now.AddDays(-500), Now.AddDays(-10)),
            // Before the window.
            new(3, Now.AddDays(-400), Now.AddDays(-100)),
            // Not watched: inside the window and old enough.
            new(4, Now.AddDays(-200), Now.AddDays(-60)),
            // A future-dated request is too recent.
            new(5, Now.AddDays(1), Now.AddDays(1)),
            // Exactly the minimum age is old enough.
            new(6, Now.AddDays(-30), Now.AddDays(-30)),
            // Unmatched beats everything, even a play by nobody we can name.
            new(7, Now.AddDays(-60), Now.AddDays(-60)),
        ];

        var tally = new RequesterWatchTally();
        var summary = Build(requesters, matcher, [101, 999], tally);

        Assert.Equal(new()
            {
                Requesters = 7,
                NotWatched = 2,
                Watched = 1,
                TooRecent = 2,
                RequestBeforeLookback = 1,
                Unmatched = 1,
            },
            summary);

        Assert.True(summary.IsConsistent);
        Assert.Equal(7, tally.Requesters);
        Assert.Equal(6, tally.Matched);
        Assert.Equal(1, tally.Unmatched(RequesterMatchFailure.NoPlexAccount));
    }

    [Fact]
    public void Builder_UnmatchedBeatsWatched()
    {
        // Two Seerr users share account 101, which played the item: neither can be told apart, so both are unmatched.
        var matcher = Matcher([Seerr(1, 101), Seerr(2, 101)], [Tautulli(101)]);

        var summary = Build([new(1, Now.AddDays(-60), Now.AddDays(-60)), new(2, Now.AddDays(-60), Now.AddDays(-60))],
            matcher,
            [101]);

        Assert.Equal(2, summary.Unmatched);
        Assert.Equal(0, summary.Watched);
    }

    [Fact]
    public void Builder_ZeroMinimumAge_CountsARequestMadeNow()
    {
        var matcher = Matcher([Seerr(1, 101)], [Tautulli(101)]);

        var summary = RequesterWatchSummaryBuilder.Build([new(1, Now, Now)],
            matcher,
            new HashSet<long>(),
            Now - Lookback,
            Now,
            TimeSpan.Zero);

        Assert.Equal(1, summary.NotWatched);
    }

    [Fact]
    public void Builder_IsDeterministic()
    {
        var matcher = Matcher([Seerr(1, 101), Seerr(2, 102)], [Tautulli(101), Tautulli(102)]);
        RequesterRequests[] requesters = [new(1, Now.AddDays(-60), Now.AddDays(-60)), new(2, Now.AddDays(-90), Now.AddDays(-40))];

        Assert.Equal(Build(requesters, matcher, [102]), Build(requesters, matcher, [102]));
    }

    // §4.1: requesters of an item

    [Fact]
    public void Index_GroupsCountedRequestsByRequester_WithEarliestAndLatest()
    {
        var history = new SeerrRequestHistory([
                Movie(1, 50, Now.AddDays(-100), requesterId: 2),
                Movie(2, 50, Now.AddDays(-40), requesterId: 2),
                Movie(3, 50, Now.AddDays(-70), requesterId: 1),
                Movie(4, 50, Now.AddDays(-5), SeerrRequestState.Declined, requesterId: 3),
                Movie(5, 50, Now.AddDays(-20), requesterId: null),
                Movie(6, 50, Now.AddDays(-25), requesterId: null),
            ],
            Now,
            null);

        var index = MediaRequestIndex.Build(history, RequestCountingOptions.Default, Now.AddDays(-90), Now);

        // Declined requests do not count; each request with no requester ID is its own requester.
        Assert.Equal([
                new RequesterRequests(1, Now.AddDays(-70), Now.AddDays(-70)),
                new RequesterRequests(2, Now.AddDays(-100), Now.AddDays(-40)),
                new RequesterRequests(null, Now.AddDays(-20), Now.AddDays(-20)),
                new RequesterRequests(null, Now.AddDays(-25), Now.AddDays(-25)),
            ],
            index.MovieRequesters(50));

        Assert.Empty(index.MovieRequesters(51));

        // Requests older than the request window still count (design 09 §4.1).
        Assert.Equal(5, index.ForMovie(50).RequestCount);
    }

    [Fact]
    public void Index_SeriesRequestersFollowTheSeriesMatch()
    {
        var history = new SeerrRequestHistory([
                Tv(1, 201, 101, Now.AddDays(-60), requesterId: 4),
                Tv(2, 201, null, Now.AddDays(-50), requesterId: 4),
            ],
            Now,
            null);

        var index = MediaRequestIndex.Build(history, RequestCountingOptions.Default, Now.AddDays(-90), Now);

        var matched = index.MatchSeries([new SeriesIdentity(1, 101, 201, null)]);
        Assert.Equal([new RequesterRequests(4, Now.AddDays(-60), Now.AddDays(-50))], matched[1].Requesters);

        // A series with no TMDb TV ID is unverifiable while an in-window request has no TVDb ID: no requesters.
        var unverifiable = index.MatchSeries([new SeriesIdentity(1, 101, null, null)]);
        Assert.True(unverifiable[1].Unverifiable);
        Assert.Empty(unverifiable[1].Requesters);
    }

    [Fact]
    public void Index_FlagsRequestersUnverifiable_FromRequestsOfAnyAge_WhileProtectionKeepsTheWindow()
    {
        // Both requests are 200 days old, outside the 90-day window: one conflicts (TMDb 201 is series 1, TVDb 102 is
        // series 2), one has no TVDb ID and names no series, which series 3 (no TMDb TV ID) cannot rule out.
        var history = new SeerrRequestHistory([
                Tv(1, 201, 102, Now.AddDays(-200), requesterId: 4),
                Tv(2, 999, null, Now.AddDays(-200), requesterId: 5),
            ],
            Now,
            null);

        var matches = MediaRequestIndex
            .Build(history, RequestCountingOptions.Default, Now.AddDays(-90), Now)
            .MatchSeries([
                new SeriesIdentity(1, 101, 201, null),
                new SeriesIdentity(2, 102, 202, null),
                new SeriesIdentity(3, 103, null, null),
                new SeriesIdentity(4, 104, 204, null),
            ]);

        Assert.All(matches.Values, match => Assert.False(match.Conflict));
        Assert.All(matches.Values, match => Assert.False(match.Unverifiable));
        Assert.True(matches[1].RequestersUnverifiable);
        Assert.True(matches[2].RequestersUnverifiable);
        Assert.True(matches[3].RequestersUnverifiable);
        Assert.False(matches[4].RequestersUnverifiable);
        Assert.NotNull(matches[3].Summary);
    }

    [Fact]
    public void Matcher_TreatsAnIdRepeatedAnyNumberOfTimesAsMissing()
    {
        var matcher = new RequesterAccountMatcher(new([
                    Seerr(1, 5001),
                    Seerr(1, 5001),
                    Seerr(1, 5001),
                    Seerr(2, 5002),
                ],
                Now),
            [Tautulli(5001), Tautulli(5002)]);

        Assert.Equal(RequesterMatchFailure.SeerrUserMissing, matcher.Match(1).Failure);
        Assert.Equal(5002L, matcher.Match(2).PlexAccountId);
    }

    // §6.3: fixed failure texts

    [Fact]
    public void Failures_UseFixedTextsAndAreBlocking()
    {
        var permission = RequesterWatchFailures.SeerrUsersFailed(
            new InvalidDataException(SeerrMessages.CannotReadUserPlexAccounts),
            Now);

        Assert.Equal(RequesterWatchFailures.SeerrUsersSource, permission.Source);
        Assert.Equal(
            "Seerr API key cannot read users' Plex accounts; it needs the Admin or Manage Users permission.",
            permission.ErrorMessage);

        var other = RequesterWatchFailures.SeerrUsersFailed(
            new InvalidDataException("Synthetic Requester A leaked https://seerr.example/api?key=secret"),
            Now);

        Assert.Equal("Seerr user list unavailable.", other.ErrorMessage);
        Assert.Equal("Tautulli user list unavailable.", RequesterWatchFailures.TautulliUsersFailed(Now).ErrorMessage);
        Assert.Equal("SeerrUsers", RequesterWatchFailures.SeerrUsersSource);
        Assert.Equal("TautulliUsers", RequesterWatchFailures.TautulliUsersSource);

        Assert.All([permission, other, RequesterWatchFailures.TautulliUsersFailed(Now), RequesterWatchFailures.SeerrNotConfigured(Now)],
            failure => Assert.Equal(SourceFailureSeverity.Blocking, failure.Severity));
    }

    private static RequesterWatchSummary Build(
        IReadOnlyList<RequesterRequests> requesters,
        RequesterAccountMatcher matcher,
        long[] viewers,
        RequesterWatchTally? tally = null) =>
        RequesterWatchSummaryBuilder.Build(requesters,
            matcher,
            viewers.ToHashSet(),
            Now - Lookback,
            Now,
            MinimumAge,
            tally);

    private static RequesterAccountMatcher Matcher(SeerrUser[] seerr, TautulliUser[] tautulli) =>
        new(new(seerr, Now), tautulli);

    private static SeerrUser Seerr(int id, long? plexAccountId, SeerrUserKind kind = SeerrUserKind.Plex) =>
        new(id, kind, plexAccountId);

    private static TautulliUser Tautulli(long plexAccountId, bool keepsHistory = true) =>
        new(plexAccountId, keepsHistory);
}
