using System.Globalization;
using System.Reflection;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Cleanarr.Seerr.Models;

namespace Cleanarr.Integrations.Tests;

public sealed partial class SeerrClientTests
{
    private const string ApiKey = "seerr-synthetic-key";
    private const string BaseUrl = "https://seerr.example/proxy/seerr";
    private const long Admin = 2;
    private const long ManageUsers = 8;
    private const long ManageRequests = 16;
    private const long RequestView = 16384;

    private static readonly DateTimeOffset Now = new(2026, 11, 30, 12, 0, 0, TimeSpan.Zero);

    // Base URL, headers and query

    [Fact]
    public async Task GetRequestHistoryAsync_KeepsThePathPrefixAndSendsTheKeyOnlyAsAHeader()
    {
        var handler = Route(Me(Admin), Page(1, Row(1, Now.AddDays(-1))));
        await using var provider = CreateProvider(handler);

        await Client(provider)
            .GetRequestHistoryAsync(null);

        Assert.Equal(2, handler.Requests.Count);

        IntegrationTestServices.AssertJsonGet(handler.Requests[0], $"{BaseUrl}/api/v1/auth/me");
        Assert.Equal($"{BaseUrl}/api/v1/request", handler.Requests[1].Uri.GetLeftPart(UriPartial.Path));

        foreach (var request in handler.Requests)
        {
            Assert.Equal(ApiKey, request.Header("X-Api-Key"));
            Assert.False(request.Headers.ContainsKey("X-API-User"));
            Assert.DoesNotContain(ApiKey, request.Uri.AbsoluteUri, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task GetRequestHistoryAsync_SendsTheQueryAndJoinsThreePages()
    {
        var handler = Route(Me(Admin),
            Page(5, Row(5, Now.AddDays(-1)), Row(4, Now.AddDays(-2))),
            Page(5, Row(3, Now.AddDays(-3)), Row(2, Now.AddDays(-4))),
            Page(5, Row(1, Now.AddDays(-5))));

        await using var provider = CreateProvider(handler, options => options.PageSize = 2);

        var history = await Client(provider)
            .GetRequestHistoryAsync(null);

        Assert.Equal([5, 4, 3, 2, 1], history.Requests.Select(static request => request.RequestId));
        Assert.Null(history.CoversSinceUtc);
        Assert.Equal(Now, history.RetrievedUtc);

        var pages = handler
            .Requests
            .Skip(1)
            .ToArray();

        Assert.Equal(3, pages.Length);

        for (var index = 0; index < pages.Length; index++)
        {
            var query = pages[index]
                .Query();

            Assert.Equal("2", query["take"]);
            Assert.Equal((index * 2).ToString(CultureInfo.InvariantCulture), query["skip"]);
            Assert.Equal("all", query["filter"]);
            Assert.Equal("added", query["sort"]);
            Assert.Equal("desc", query["sortDirection"]);
            Assert.Equal("all", query["mediaType"]);
        }
    }

    [Fact]
    public async Task GetRequestHistoryAsync_MapsTheRequestFields()
    {
        var movie = Row(7, Now.AddDays(-1), status: 5, is4k: true, isAutoRequest: true, requester: User(42, "Synthetic A"));
        var tv = Row(6, Now.AddDays(-2), "tv", 300, 400, status: 9);
        var handler = Route(Me(Admin), Page(2, movie, tv));
        await using var provider = CreateProvider(handler);

        var history = await Client(provider)
            .GetRequestHistoryAsync(null);

        Assert.Equal(new SeerrMediaRequest(7,
                SeerrMediaKind.Movie,
                1007,
                null,
                SeerrRequestState.Completed,
                true,
                true,
                Now.AddDays(-1),
                42,
                "Synthetic A")
            {
                MediaId = 10_007,
            },
            history.Requests[0]);

        Assert.Equal(new SeerrMediaRequest(6,
                SeerrMediaKind.Tv,
                300,
                400,
                SeerrRequestState.Unknown,
                false,
                false,
                Now.AddDays(-2),
                10,
                "Synthetic B")
            {
                MediaId = 10_006,
            },
            history.Requests[1]);
    }

    [Fact]
    public async Task GetRequestHistoryAsync_ConvertsAnOffsetTimestampToUtc()
    {
        var row = Row(1, Now);
        row["createdAt"] = "2026-11-30T14:00:00+02:00";
        var handler = Route(Me(Admin), Page(1, row));
        await using var provider = CreateProvider(handler);

        var request = Assert.Single((await Client(provider)
                .GetRequestHistoryAsync(null))
            .Requests);

        Assert.Equal(Now, request.RequestedUtc);
        Assert.Equal(TimeSpan.Zero, request.RequestedUtc.Offset);
    }

    [Fact]
    public async Task GetRequestHistoryAsync_ReturnsAnEmptyHistory()
    {
        var handler = Route(Me(Admin), Page(0));
        await using var provider = CreateProvider(handler);

        var history = await Client(provider)
            .GetRequestHistoryAsync(null);

        Assert.Empty(history.Requests);
    }

    // Pagination and validation failures

    [Theory]
    [InlineData(6)]
    [InlineData(4)]
    public async Task GetRequestHistoryAsync_FailsWhenTheTotalChangesBetweenPages(int secondTotal)
    {
        var handler = Route(Me(Admin),
            Page(5, Row(5, Now.AddDays(-1)), Row(4, Now.AddDays(-2))),
            Page(secondTotal, Row(3, Now.AddDays(-3)), Row(2, Now.AddDays(-4))));

        await using var provider = CreateProvider(handler, options => options.PageSize = 2);

        await AssertInvalidAsync(provider);
    }

    [Fact]
    public async Task GetRequestHistoryAsync_FailsOnAShortPageBeforeTheTotal()
    {
        var handler = Route(Me(Admin),
            Page(5, Row(5, Now.AddDays(-1)), Row(4, Now.AddDays(-2))),
            Page(5, Row(3, Now.AddDays(-3))));

        await using var provider = CreateProvider(handler, options => options.PageSize = 2);

        await AssertInvalidAsync(provider);
    }

    [Fact]
    public async Task GetRequestHistoryAsync_FailsOnAnEmptyPageBeforeTheTotal()
    {
        var handler = Route(Me(Admin), Page(3, Row(3, Now.AddDays(-1)), Row(2, Now.AddDays(-2))), Page(3));
        await using var provider = CreateProvider(handler, options => options.PageSize = 2);

        await AssertInvalidAsync(provider);
    }

    [Fact]
    public async Task GetRequestHistoryAsync_FailsOnADuplicateWithDifferentContent()
    {
        var handler = Route(Me(Admin),
            Page(4, Row(4, Now.AddDays(-1)), Row(3, Now.AddDays(-2))),
            Page(4, Row(3, Now.AddDays(-2), status: 3), Row(1, Now.AddDays(-4))));

        await using var provider = CreateProvider(handler, options => options.PageSize = 2);

        await AssertInvalidAsync(provider);
    }

    [Fact]
    public async Task GetRequestHistoryAsync_FailsOnUnstableOrdering()
    {
        var handler = Route(Me(Admin), Page(2, Row(2, Now.AddDays(-2)), Row(1, Now.AddDays(-1))));
        await using var provider = CreateProvider(handler);

        await AssertInvalidAsync(provider);
    }

    [Fact]
    public async Task GetRequestHistoryAsync_AllowsEqualTimestamps()
    {
        var handler = Route(Me(Admin), Page(2, Row(2, Now.AddDays(-1)), Row(1, Now.AddDays(-1))));
        await using var provider = CreateProvider(handler);

        Assert.Equal(2,
            (await Client(provider)
                .GetRequestHistoryAsync(null))
            .Requests.Count);
    }

    [Fact]
    public async Task GetRequestHistoryAsync_FailsWhenMaxRequestsIsExceeded()
    {
        var handler = Route(Me(Admin),
            Page(3, Row(3, Now.AddDays(-1)), Row(2, Now.AddDays(-2))),
            Page(3, Row(1, Now.AddDays(-3))));

        await using var provider = CreateProvider(handler,
            options =>
            {
                options.PageSize = 2;
                options.MaxRequests = 2;
            });

        await AssertInvalidAsync(provider);
    }

    [Fact]
    public async Task GetRequestHistoryAsync_FailsWhenSincePagingReadsPastMaxRequests()
    {
        var handler = Route(Me(Admin),
            Page(10, Row(10, Now.AddDays(-1)), Row(9, Now.AddDays(-2))),
            Page(10, Row(8, Now.AddDays(-3)), Row(7, Now.AddDays(-4))));

        await using var provider = CreateProvider(handler,
            options =>
            {
                options.PageSize = 2;
                options.MaxRequests = 3;
            });

        await Assert.ThrowsAsync<InvalidDataException>(() => Client(provider)
            .GetRequestHistoryAsync(Now.AddDays(-30)));
    }

    [Fact]
    public async Task GetRequestHistoryAsync_FailsOnMorePageRowsThanThePageSize()
    {
        var handler = Route(Me(Admin), Page(3, Row(3, Now.AddDays(-1)), Row(2, Now.AddDays(-2)), Row(1, Now.AddDays(-3))));
        await using var provider = CreateProvider(handler, options => options.PageSize = 2);

        await AssertInvalidAsync(provider);
    }

    [Theory]
    [InlineData("2026-11-29T12:00:00")]
    [InlineData("2026-11-29T12:00:00.000")]
    [InlineData("2026-11-29")]
    [InlineData("1999-12-31T23:59:59Z")]
    [InlineData("not a date")]
    public async Task GetRequestHistoryAsync_FailsOnACreationTimeWithoutAnOffsetOrOutOfRange(string createdAt)
    {
        var row = Row(1, Now);
        row["createdAt"] = createdAt;
        var handler = Route(Me(Admin), Page(1, row));
        await using var provider = CreateProvider(handler);

        await AssertInvalidAsync(provider);
    }

    [Fact]
    public async Task GetRequestHistoryAsync_FailsWhenTheTypeDiffersFromTheMediaType()
    {
        var row = Row(1, Now.AddDays(-1));
        row["media"]!["mediaType"] = "tv";
        var handler = Route(Me(Admin), Page(1, row));
        await using var provider = CreateProvider(handler);

        await AssertInvalidAsync(provider);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(0)]
    [InlineData(-5)]
    public async Task GetRequestHistoryAsync_FailsOnAMissingOrNonPositiveTmdbId(int? tmdbId)
    {
        var row = Row(1, Now.AddDays(-1));
        var media = row["media"]!.AsObject();

        if (tmdbId is null)
            media.Remove("tmdbId");
        else
            media["tmdbId"] = tmdbId;

        var handler = Route(Me(Admin), Page(1, row));
        await using var provider = CreateProvider(handler);

        await AssertInvalidAsync(provider);
    }

    [Theory]
    [InlineData("id")]
    [InlineData("media")]
    [InlineData("type")]
    [InlineData("createdAt")]
    public async Task GetRequestHistoryAsync_FailsOnAMissingRequiredRowField(string field)
    {
        var row = Row(1, Now.AddDays(-1));
        row.Remove(field);
        var handler = Route(Me(Admin), Page(1, row));
        await using var provider = CreateProvider(handler);

        await AssertInvalidAsync(provider);
    }

    [Fact]
    public async Task GetRequestHistoryAsync_FailsOnANullRow()
    {
        var page = Page(1);
        page["results"]!.AsArray().Add(null);
        var handler = Route(Me(Admin), page);
        await using var provider = CreateProvider(handler);

        await AssertInvalidAsync(provider);
    }

    [Theory]
    [InlineData("pageInfo")]
    [InlineData("results")]
    public async Task GetRequestHistoryAsync_FailsWhenThePageIsIncomplete(string field)
    {
        var page = Page(1, Row(1, Now.AddDays(-1)));
        page.Remove(field);
        var handler = Route(Me(Admin), page);
        await using var provider = CreateProvider(handler);

        await AssertInvalidAsync(provider);
    }

    [Fact]
    public async Task GetRequestHistoryAsync_FailsOnANegativeTotal()
    {
        var page = Page(1, Row(1, Now.AddDays(-1)));
        page["pageInfo"]!["results"] = -1;
        var handler = Route(Me(Admin), page);
        await using var provider = CreateProvider(handler);

        await AssertInvalidAsync(provider);
    }

    // Lenient fields

    [Fact]
    public async Task GetRequestHistoryAsync_IgnoresAnIdenticalDuplicate()
    {
        var handler = Route(Me(Admin),
            Page(4, Row(4, Now.AddDays(-1)), Row(3, Now.AddDays(-2))),
            Page(4, Row(3, Now.AddDays(-2)), Row(1, Now.AddDays(-4))));

        await using var provider = CreateProvider(handler, options => options.PageSize = 2);

        var history = await Client(provider)
            .GetRequestHistoryAsync(null);

        Assert.Equal([4, 3, 1], history.Requests.Select(static request => request.RequestId));
    }

    [Fact]
    public async Task GetRequestHistoryAsync_DropsATvdbIdOnAMovieRow()
    {
        var handler = Route(Me(Admin), Page(1, Row(1, Now.AddDays(-1), tvdbId: 555)));
        await using var provider = CreateProvider(handler);

        var request = Assert.Single((await Client(provider)
                .GetRequestHistoryAsync(null))
            .Requests);

        Assert.Null(request.TvdbId);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(null)]
    public async Task GetRequestHistoryAsync_TreatsANonPositiveTvdbIdAsAbsent(int? tvdbId)
    {
        var row = Row(1, Now.AddDays(-1), "tv", 300);
        row["media"]!["tvdbId"] = tvdbId;
        var handler = Route(Me(Admin), Page(1, row));
        await using var provider = CreateProvider(handler);

        var request = Assert.Single((await Client(provider)
                .GetRequestHistoryAsync(null))
            .Requests);

        Assert.Null(request.TvdbId);
        Assert.Equal(300, request.TmdbId);
    }

    [Fact]
    public async Task GetRequestHistoryAsync_GivesANullRequesterWhenRequestedByIsMissingOrInvalid()
    {
        var missing = Row(3, Now.AddDays(-1));
        missing.Remove("requestedBy");
        var nullRequester = Row(2, Now.AddDays(-2));
        nullRequester["requestedBy"] = null;
        var zeroId = Row(1, Now.AddDays(-3), requester: User(0, "Synthetic B"));
        var handler = Route(Me(Admin), Page(3, missing, nullRequester, zeroId));
        await using var provider = CreateProvider(handler);

        var history = await Client(provider)
            .GetRequestHistoryAsync(null);

        Assert.All(history.Requests,
            static request =>
            {
                Assert.Null(request.RequesterId);
                Assert.Null(request.RequesterDisplayName);
            });
    }

    [Fact]
    public async Task GetRequestHistoryAsync_DoesNotValidateSeasons()
    {
        var row = Row(1, Now.AddDays(-1), "tv", 300, 400);
        row["seasons"] = new JsonArray(new JsonObject { ["seasonNumber"] = 1 }, new JsonObject(), null);
        var handler = Route(Me(Admin), Page(1, row));
        await using var provider = CreateProvider(handler);

        Assert.Single((await Client(provider)
                .GetRequestHistoryAsync(null))
            .Requests);
    }

    // Since

    [Fact]
    public async Task GetRequestHistoryAsync_WithSinceStopsAfterThePageThatCrossesIt()
    {
        var since = Now.AddDays(-10);

        var handler = Route(Me(Admin),
            Page(8, Row(8, Now.AddDays(-1)), Row(7, Now.AddDays(-5))),
            Page(8, Row(6, since), Row(5, Now.AddDays(-11))),
            Page(8, Row(4, Now.AddDays(-12)), Row(3, Now.AddDays(-13))));

        await using var provider = CreateProvider(handler, options => options.PageSize = 2);

        var history = await Client(provider)
            .GetRequestHistoryAsync(since);

        Assert.Equal([8, 7, 6], history.Requests.Select(static request => request.RequestId));
        Assert.Equal(since, history.CoversSinceUtc);
        Assert.Equal(3, handler.Requests.Count);
    }

    [Fact]
    public async Task GetRequestHistoryAsync_WithSinceReadsEveryPageWhenNoneCrossesIt()
    {
        var since = Now.AddDays(-30);
        var handler = Route(Me(Admin), Page(3, Row(3, Now.AddDays(-1)), Row(2, Now.AddDays(-2))), Page(3, Row(1, Now.AddDays(-3))));
        await using var provider = CreateProvider(handler, options => options.PageSize = 2);

        var history = await Client(provider)
            .GetRequestHistoryAsync(since);

        Assert.Equal([3, 2, 1], history.Requests.Select(static request => request.RequestId));
        Assert.Equal(since, history.CoversSinceUtc);
    }

    // Permissions

    [Theory]
    [InlineData(0L)]
    [InlineData(4L)]
    [InlineData(32L)]
    public async Task GetRequestHistoryAsync_FailsBeforeAnyRequestCallWithoutViewPermission(long permissions)
    {
        var handler = Route(Me(permissions), Page(0));
        await using var provider = CreateProvider(handler);

        var exception = await Assert.ThrowsAsync<InvalidDataException>(() => Client(provider)
            .GetRequestHistoryAsync(null));

        Assert.Equal("The Seerr API key cannot view every request, so request history would be incomplete.",
            exception.Message);

        Assert.EndsWith("api/v1/auth/me", Assert.Single(handler.Requests).Uri.AbsolutePath, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(Admin)]
    [InlineData(ManageRequests)]
    [InlineData(RequestView)]
    public async Task GetRequestHistoryAsync_AcceptsEachViewPermissionAlone(long permissions)
    {
        var handler = Route(Me(permissions), Page(0));
        await using var provider = CreateProvider(handler);

        await Client(provider)
            .GetRequestHistoryAsync(null);

        Assert.Equal(2, handler.Requests.Count);
    }

    // Privacy

    [Fact]
    public async Task GetRequestHistoryAsync_IgnoresRequesterFieldsItDoesNotBind()
    {
        var requester = User(42, "Synthetic A");
        requester["email"] = "synthetic.requester@seerr.example";
        requester["plexToken"] = "synthetic-plex-token";
        requester["plexUsername"] = "synthetic-plex-user";
        requester["permissions"] = 2;
        var handler = Route(Me(Admin), Page(1, Row(1, Now.AddDays(-1), requester: requester)));
        await using var provider = CreateProvider(handler);

        var request = Assert.Single((await Client(provider)
                .GetRequestHistoryAsync(null))
            .Requests);

        Assert.Equal(42, request.RequesterId);
        Assert.Equal("Synthetic A", request.RequesterDisplayName);
    }

    [Fact]
    public void PublicModels_HaveNoEmailTokenOrPlexUserMembers()
    {
        var banned = new[] { "email", "token", "plex", "avatar", "permission", "username" };

        // The deliberate exceptions: matching a requester to a Plex account needs the account ID (design 09), so
        // SeerrUser.PlexAccountId and its accessors are allowed, and /status reports whether the key can read those
        // accounts, a yes or no, through SeerrServerStatus.CanReadUserPlexAccounts.
        var allowed = new Dictionary<Type, string[]>
        {
            [typeof(SeerrUser)] = Accessors(nameof(SeerrUser.PlexAccountId)),
            [typeof(SeerrServerStatus)] = Accessors(nameof(SeerrServerStatus.CanReadUserPlexAccounts)),
        };

        var members = typeof(ISeerrClient)
            .Assembly
            .GetExportedTypes()
            .SelectMany(type => type
                .GetMembers(BindingFlags.Public | BindingFlags.Instance)
                .Where(member => !allowed.TryGetValue(type, out var names) ||
                                 !names.Contains(member.Name, StringComparer.Ordinal)))
            .Select(static member => member.Name);

        static string[] Accessors(string name) => [name, $"get_{name}", $"set_{name}"];

        Assert.DoesNotContain(members,
            name => banned.Any(word => name.Contains(word, StringComparison.OrdinalIgnoreCase)));
    }

    [Theory]
    [InlineData("synthetic.requester@seerr.example")]
    [InlineData("@")]
    [InlineData("   ")]
    [InlineData("")]
    public async Task GetRequestHistoryAsync_DropsAnEmailShapedOrBlankDisplayName(string displayName)
    {
        var handler = Route(Me(Admin), Page(1, Row(1, Now.AddDays(-1), requester: User(42, displayName))));
        await using var provider = CreateProvider(handler);

        var request = Assert.Single((await Client(provider)
                .GetRequestHistoryAsync(null))
            .Requests);

        Assert.Equal(42, request.RequesterId);
        Assert.Null(request.RequesterDisplayName);
    }

    // Errors and retries

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.NotFound)]
    [InlineData(HttpStatusCode.InternalServerError)]
    public async Task GetRequestHistoryAsync_TranslatesAFailureStatus(HttpStatusCode statusCode)
    {
        var handler = SnapshotHttpMessageHandler.Returning(statusCode);
        await using var provider = CreateProvider(handler);

        var exception = await Assert.ThrowsAsync<HttpRequestException>(() => Client(provider)
            .GetRequestHistoryAsync(null));

        Assert.Equal(statusCode, exception.StatusCode);
        Assert.Equal($"Seerr returned HTTP status {(int)statusCode}.", exception.Message);
        AssertNoSecrets(exception.Message);
    }

    [Fact]
    public async Task GetRequestHistoryAsync_TranslatesATransportFailure()
    {
        var handler = SnapshotHttpMessageHandler.Throwing(new($"Connection to {BaseUrl}?key={ApiKey} refused."));
        await using var provider = CreateProvider(handler);

        var exception = await Assert.ThrowsAsync<HttpRequestException>(() => Client(provider)
            .GetRequestHistoryAsync(null));

        Assert.Equal("The Seerr request failed.", exception.Message);
        Assert.Null(exception.InnerException);
    }

    [Fact]
    public async Task GetRequestHistoryAsync_RetriesA429AndHonoursRetryAfter()
    {
        var attempts = 0;
        var me = Me(Admin);
        var page = Page(1, Row(1, Now.AddDays(-1)));

        var handler = new SnapshotHttpMessageHandler((request, _) =>
        {
            if (request.Uri.AbsolutePath.EndsWith("auth/me", StringComparison.Ordinal))
                return Task.FromResult(Json(me));

            if (Interlocked.Increment(ref attempts) == 1)
            {
                var limited = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
                limited.Headers.RetryAfter = new(TimeSpan.FromSeconds(1));

                return Task.FromResult(limited);
            }

            return Task.FromResult(Json(page));
        });

        var time = new ImmediateTimeProvider(Now);
        await using var provider = CreateProvider(handler, timeProvider: time);

        var history = await Client(provider)
            .GetRequestHistoryAsync(null);

        Assert.Single(history.Requests);
        Assert.Equal([TimeSpan.FromSeconds(1)], time.Delays);

        var pages = handler
            .Requests
            .Skip(1)
            .ToArray();

        Assert.Equal(2, pages.Length);
        Assert.Equal(pages[0].Uri, pages[1].Uri);
    }

    [Fact]
    public async Task GetRequestHistoryAsync_ThrowsRateLimitExceededWhenTheBudgetIsSpent()
    {
        var handler = new SnapshotHttpMessageHandler((_, _) =>
        {
            var limited = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
            limited.Headers.RetryAfter = new(Now.AddSeconds(90));

            return Task.FromResult(limited);
        });

        var time = new ImmediateTimeProvider(Now);
        await using var provider = CreateProvider(handler, options => options.MaxRateLimitRetries = 2, time);

        var exception = await Assert.ThrowsAsync<SeerrRateLimitExceededException>(() => Client(provider)
            .GetRequestHistoryAsync(null));

        Assert.Equal(HttpStatusCode.TooManyRequests, exception.StatusCode);
        Assert.Equal(3, handler.Requests.Count);
        Assert.Equal([TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(30)], time.Delays);
        AssertNoSecrets(exception.Message);
    }

    [Fact]
    public async Task GetRequestHistoryAsync_BacksOffWithoutRetryAfter()
    {
        var handler = SnapshotHttpMessageHandler.Returning(HttpStatusCode.TooManyRequests);
        var time = new ImmediateTimeProvider(Now);
        await using var provider = CreateProvider(handler, options => options.MaxRateLimitRetries = 2, time);

        var exception = await Assert.ThrowsAsync<SeerrRateLimitExceededException>(() => Client(provider)
            .GetRequestHistoryAsync(null));

        Assert.Null(exception.RetryAfter);
        Assert.Equal([TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2)], time.Delays);
    }

    [Fact]
    public async Task GetRequestHistoryAsync_TranslatesAnHttpClientTimeout()
    {
        var handler = new SnapshotHttpMessageHandler((_, _) =>
            Task.FromException<HttpResponseMessage>(new TaskCanceledException("The operation timed out.")));

        await using var provider = CreateProvider(handler);

        var exception = await Assert.ThrowsAsync<HttpRequestException>(() => Client(provider)
            .GetRequestHistoryAsync(null));

        Assert.Equal("The Seerr request timed out.", exception.Message);
    }

    [Fact]
    public async Task GetRequestHistoryAsync_TimesOutABodyThatStallsAfterTheHeaders()
    {
        var handler = new SnapshotHttpMessageHandler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StallingContent(),
        }));

        await using var provider = CreateProvider(handler, options => options.Timeout = TimeSpan.FromSeconds(1));

        var exception = await Assert.ThrowsAsync<HttpRequestException>(() => Client(provider)
            .GetRequestHistoryAsync(null));

        Assert.Equal("The Seerr request timed out.", exception.Message);
    }

    [Fact]
    public async Task GetRequestHistoryAsync_PropagatesCallerCancellation()
    {
        var handler = SnapshotHttpMessageHandler.WaitingForCancellation();
        await using var provider = CreateProvider(handler);
        using var cancellation = new CancellationTokenSource();

        var task = Client(provider)
            .GetRequestHistoryAsync(null, cancellation.Token);

        await cancellation.CancelAsync();

        var exception = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => task);

        Assert.Equal("The Seerr request was canceled.", exception.Message);
        Assert.Equal(cancellation.Token, exception.CancellationToken);
    }

    [Fact]
    public async Task GetRequestHistoryAsync_TranslatesMalformedJson()
    {
        var handler = SnapshotHttpMessageHandler.Returning("{ this is not json");
        await using var provider = CreateProvider(handler);

        var exception = await Assert.ThrowsAsync<InvalidDataException>(() => Client(provider)
            .GetRequestHistoryAsync(null));

        Assert.Equal("Seerr returned an invalid response.", exception.Message);
    }

    [Fact]
    public async Task GetRequestHistoryAsync_TranslatesATruncatedStream()
    {
        var handler = new SnapshotHttpMessageHandler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new TruncatedContent("{\"id\":1,\"perm"),
        }));

        await using var provider = CreateProvider(handler);

        var exception = await Assert.ThrowsAsync<InvalidDataException>(() => Client(provider)
            .GetRequestHistoryAsync(null));

        Assert.Equal("Seerr returned an incomplete response.", exception.Message);
    }

    [Fact]
    public async Task GetRequestHistoryAsync_FailureMessagesNameNoRequest()
    {
        var row = Row(123_456, Now.AddDays(-1), requester: User(98_765, "Synthetic A"));
        row["media"]!["mediaType"] = "tv";
        var handler = Route(Me(Admin), Page(1, row));
        await using var provider = CreateProvider(handler);

        var exception = await Assert.ThrowsAsync<InvalidDataException>(() => Client(provider)
            .GetRequestHistoryAsync(null));

        Assert.DoesNotContain("123456", exception.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("98765", exception.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("Synthetic", exception.Message, StringComparison.Ordinal);
    }

    // Status

    [Fact]
    public async Task GetStatusAsync_ReturnsTheVersionAndViewPermission()
    {
        var handler = RouteWithStatus(Me(Admin), Status("2.7.3"));
        await using var provider = CreateProvider(handler);

        var status = await Client(provider)
            .GetStatusAsync();

        Assert.Equal(new SeerrServerStatus("2.7.3", true, true, true), status);
        IntegrationTestServices.AssertJsonGet(handler.Requests[0], $"{BaseUrl}/api/v1/status");
        IntegrationTestServices.AssertJsonGet(handler.Requests[1], $"{BaseUrl}/api/v1/auth/me");
    }

    [Fact]
    public async Task GetStatusAsync_ReportsAKeyThatCannotViewEveryRequest()
    {
        var handler = RouteWithStatus(Me(4), Status("2.7.3"));
        await using var provider = CreateProvider(handler);

        var status = await Client(provider)
            .GetStatusAsync();

        Assert.False(status.CanViewAllRequests);
    }

    [Theory]
    [InlineData(2L, true)] // ADMIN
    [InlineData(8L, true)] // MANAGE_USERS
    [InlineData(16L, false)] // MANAGE_REQUESTS
    [InlineData(16384L, false)] // REQUEST_VIEW
    [InlineData(8L | 16L, true)]
    public async Task GetStatusAsync_ReportsWhetherTheKeyCanReadUsersPlexAccounts(long permissions, bool expected)
    {
        var handler = RouteWithStatus(Me(permissions), Status("2.7.3"));
        await using var provider = CreateProvider(handler);

        var status = await Client(provider)
            .GetStatusAsync();

        Assert.Equal(expected, status.CanReadUserPlexAccounts);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("""{ "version": "  " }""")]
    [InlineData("""{ "version": null }""")]
    public async Task GetStatusAsync_RequiresAVersion(string json)
    {
        var handler = RouteWithStatus(Me(Admin), JsonNode.Parse(json)!.AsObject());
        await using var provider = CreateProvider(handler);

        await Assert.ThrowsAsync<InvalidDataException>(() => Client(provider)
            .GetStatusAsync());

        Assert.Single(handler.Requests);
    }

    [Fact]
    public async Task GetStatusAsync_FailsWhenAuthMeIsForbidden()
    {
        var handler = new SnapshotHttpMessageHandler((request, _) =>
            Task.FromResult(request.Uri.AbsolutePath.EndsWith("auth/me", StringComparison.Ordinal)
                ? new HttpResponseMessage(HttpStatusCode.Forbidden)
                : Json(Status("2.7.3"))));

        await using var provider = CreateProvider(handler);

        var exception = await Assert.ThrowsAsync<HttpRequestException>(() => Client(provider)
            .GetStatusAsync());

        Assert.Equal(HttpStatusCode.Forbidden, exception.StatusCode);
        AssertNoSecrets(exception.Message);
    }

    [Fact]
    public async Task UnconfiguredSeerrClient_FailsClosed()
    {
        var client = new UnconfiguredSeerrClient();

        Assert.False(client.IsConfigured);
        await Assert.ThrowsAsync<SeerrNotConfiguredException>(() => client.GetStatusAsync());
        await Assert.ThrowsAsync<SeerrNotConfiguredException>(() => client.GetRequestHistoryAsync(null));
        await Assert.ThrowsAsync<SeerrNotConfiguredException>(() => client.GetRequestHistoryAsync(Now));
        await Assert.ThrowsAsync<SeerrNotConfiguredException>(() => client.GetUsersAsync());
        Assert.IsAssignableFrom<InvalidOperationException>(new SeerrNotConfiguredException());
    }

    // Users

    [Fact]
    public async Task GetUsersAsync_KeepsThePathPrefixSendsTheQueryAndJoinsPages()
    {
        var handler = RouteUsers(Me(Admin),
            UserPage(5, UserRow(1, 9001), UserRow(2, null)),
            UserPage(5, UserRow(3, 9003), UserRow(7, 9007)),
            UserPage(5, UserRow(8, null)));

        await using var provider = CreateProvider(handler, options => options.PageSize = 2);

        var list = await Client(provider)
            .GetUsersAsync();

        Assert.Equal([1, 2, 3, 7, 8], list.Users.Select(static user => user.Id));
        Assert.Equal(Now, list.RetrievedUtc);
        Assert.Equal(4, handler.Requests.Count);
        IntegrationTestServices.AssertJsonGet(handler.Requests[0], $"{BaseUrl}/api/v1/auth/me");

        var pages = handler
            .Requests
            .Skip(1)
            .ToArray();

        for (var index = 0; index < pages.Length; index++)
        {
            Assert.Equal($"{BaseUrl}/api/v1/user", pages[index].Uri.GetLeftPart(UriPartial.Path));

            var query = pages[index]
                .Query();

            Assert.Equal(3, query.Count);
            Assert.Equal("2", query["take"]);
            Assert.Equal((index * 2).ToString(CultureInfo.InvariantCulture), query["skip"]);
            Assert.Equal("asc", query["sortDirection"]);
        }

        foreach (var request in handler.Requests)
        {
            Assert.Equal(ApiKey, request.Header("X-Api-Key"));
            Assert.False(request.Headers.ContainsKey("X-API-User"));
            Assert.DoesNotContain(ApiKey, request.Uri.AbsoluteUri, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task GetUsersAsync_MapsTheUserFieldsAndIgnoresEveryOtherField()
    {
        var handler = RouteUsers(Me(Admin),
            UserPage(6,
                UserRow(1, 9001),
                UserRow(2, null, 2),
                UserRow(3, 9003, 2),
                UserRow(4, null, 3),
                UserRow(5, null, 4),
                UserRow(6, 9006, 99)));

        await using var provider = CreateProvider(handler);

        var list = await Client(provider)
            .GetUsersAsync();

        Assert.Equal([
                new SeerrUser(1, SeerrUserKind.Plex, 9001),
                new SeerrUser(2, SeerrUserKind.Local, null),
                new SeerrUser(3, SeerrUserKind.Local, 9003),
                new SeerrUser(4, SeerrUserKind.Jellyfin, null),
                new SeerrUser(5, SeerrUserKind.Emby, null),
                new SeerrUser(6, SeerrUserKind.Unknown, 9006),
            ],
            list.Users);
    }

    [Fact]
    public async Task GetUsersAsync_ReadsAPlexAccountIdBeyondTheIntRange()
    {
        var handler = RouteUsers(Me(Admin), UserPage(1, UserRow(1, 5_000_000_000)));
        await using var provider = CreateProvider(handler);

        var user = Assert.Single((await Client(provider)
                .GetUsersAsync())
            .Users);

        Assert.Equal(5_000_000_000, user.PlexAccountId);
    }

    [Fact]
    public async Task GetUsersAsync_ReadsANullPlexIdAsNoPlexLink()
    {
        var handler = RouteUsers(Me(Admin), UserPage(1, UserRow(1, null)));
        await using var provider = CreateProvider(handler);

        var user = Assert.Single((await Client(provider)
                .GetUsersAsync())
            .Users);

        Assert.Null(user.PlexAccountId);
    }

    [Theory]
    [InlineData("plexId")]
    [InlineData("id")]
    [InlineData("userType")]
    public async Task GetUsersAsync_FailsWhenARequiredPropertyIsMissing(string field)
    {
        var row = UserRow(1, 9001);
        row.Remove(field);
        var handler = RouteUsers(Me(Admin), UserPage(1, row));
        await using var provider = CreateProvider(handler);

        await AssertUsersInvalidAsync(provider);
    }

    [Theory]
    [InlineData("""{ "id": null, "userType": 1, "plexId": 9001 }""")]
    [InlineData("""{ "id": 1, "userType": null, "plexId": 9001 }""")]
    [InlineData("""{ "id": true, "userType": 1, "plexId": 9001 }""")]
    [InlineData("""{ "id": 1, "userType": 1, "plexId": "synthetic" }""")]
    [InlineData("""{ "id": 1, "userType": 1, "plexId": 1.5 }""")]
    [InlineData("""{ "id": 0, "userType": 1, "plexId": 9001 }""")]
    [InlineData("""{ "id": -1, "userType": 1, "plexId": 9001 }""")]
    [InlineData("""{ "id": 1, "userType": 1, "plexId": 0 }""")]
    [InlineData("""{ "id": 1, "userType": 1, "plexId": -5 }""")]
    public async Task GetUsersAsync_FailsOnAnInvalidUser(string json)
    {
        var handler = RouteUsers(Me(Admin), UserPage(1, JsonNode.Parse(json)!.AsObject()));
        await using var provider = CreateProvider(handler);

        await AssertUsersInvalidAsync(provider);
    }

    [Fact]
    public async Task GetUsersAsync_FailsOnANullUser()
    {
        var page = UserPage(1);
        page["results"]!.AsArray().Add(null);
        var handler = RouteUsers(Me(Admin), page);
        await using var provider = CreateProvider(handler);

        await AssertUsersInvalidAsync(provider);
    }

    [Theory]
    [InlineData("pageInfo")]
    [InlineData("results")]
    public async Task GetUsersAsync_FailsWhenThePageIsIncomplete(string field)
    {
        var page = UserPage(1, UserRow(1, 9001));
        page.Remove(field);
        var handler = RouteUsers(Me(Admin), page);
        await using var provider = CreateProvider(handler);

        await AssertUsersInvalidAsync(provider);
    }

    [Fact]
    public async Task GetUsersAsync_FailsOnAnEmptyList()
    {
        var handler = RouteUsers(Me(Admin), UserPage(0));
        await using var provider = CreateProvider(handler);

        await Assert.ThrowsAsync<InvalidDataException>(() => Client(provider)
            .GetUsersAsync());
    }

    [Fact]
    public async Task GetUsersAsync_FailsWhenTheKeysOwnUserIsMissing()
    {
        // Me(...) is user 1, so a complete-looking list without user 1 is still incomplete.
        var handler = RouteUsers(Me(Admin), UserPage(2, UserRow(2, 7001), UserRow(3, null)));
        await using var provider = CreateProvider(handler);

        var exception = await Assert.ThrowsAsync<InvalidDataException>(() => Client(provider)
            .GetUsersAsync());

        Assert.Equal("Seerr user list does not include the API key's own user.", exception.Message);
    }

    [Theory]
    [InlineData(6)]
    [InlineData(4)]
    public async Task GetUsersAsync_FailsWhenTheTotalChangesBetweenPages(int secondTotal)
    {
        var handler = RouteUsers(Me(Admin),
            UserPage(5, UserRow(1, 9001), UserRow(2, 9002)),
            UserPage(secondTotal, UserRow(3, 9003), UserRow(4, 9004)));

        await using var provider = CreateProvider(handler, options => options.PageSize = 2);

        await AssertUsersInvalidAsync(provider);
    }

    [Fact]
    public async Task GetUsersAsync_FailsOnAShortPageBeforeTheTotal()
    {
        var handler = RouteUsers(Me(Admin),
            UserPage(5, UserRow(1, 9001), UserRow(2, 9002)),
            UserPage(5, UserRow(3, 9003)));

        await using var provider = CreateProvider(handler, options => options.PageSize = 2);

        await AssertUsersInvalidAsync(provider);
    }

    [Fact]
    public async Task GetUsersAsync_FailsOnAnEmptyPageBeforeTheTotal()
    {
        var handler = RouteUsers(Me(Admin), UserPage(3, UserRow(1, 9001), UserRow(2, 9002)), UserPage(3));
        await using var provider = CreateProvider(handler, options => options.PageSize = 2);

        await AssertUsersInvalidAsync(provider);
    }

    [Fact]
    public async Task GetUsersAsync_FailsOnMorePageRowsThanThePageSize()
    {
        var handler = RouteUsers(Me(Admin), UserPage(3, UserRow(1, 9001), UserRow(2, 9002), UserRow(3, 9003)));
        await using var provider = CreateProvider(handler, options => options.PageSize = 2);

        await AssertUsersInvalidAsync(provider);
    }

    [Fact]
    public async Task GetUsersAsync_FailsOnMoreRowsThanTheTotal()
    {
        var handler = RouteUsers(Me(Admin), UserPage(1, UserRow(1, 9001), UserRow(2, 9002)));
        await using var provider = CreateProvider(handler);

        await AssertUsersInvalidAsync(provider);
    }

    [Fact]
    public async Task GetUsersAsync_FailsOnIdsOutOfOrderWithinAPage()
    {
        var handler = RouteUsers(Me(Admin), UserPage(2, UserRow(2, 9002), UserRow(1, 9001)));
        await using var provider = CreateProvider(handler);

        await AssertUsersInvalidAsync(provider);
    }

    [Fact]
    public async Task GetUsersAsync_FailsOnIdsOutOfOrderAcrossPages()
    {
        var handler = RouteUsers(Me(Admin),
            UserPage(4, UserRow(3, 9003), UserRow(5, 9005)),
            UserPage(4, UserRow(4, 9004), UserRow(6, 9006)));

        await using var provider = CreateProvider(handler, options => options.PageSize = 2);

        await AssertUsersInvalidAsync(provider);
    }

    [Fact]
    public async Task GetUsersAsync_FailsOnAnIdenticalDuplicateAcrossPages()
    {
        var handler = RouteUsers(Me(Admin),
            UserPage(4, UserRow(1, 9001), UserRow(2, 9002)),
            UserPage(4, UserRow(2, 9002), UserRow(3, 9003)));

        await using var provider = CreateProvider(handler, options => options.PageSize = 2);

        await AssertUsersInvalidAsync(provider);
    }

    [Fact]
    public async Task GetUsersAsync_FailsOnADuplicateWithinAPage()
    {
        var handler = RouteUsers(Me(Admin), UserPage(2, UserRow(1, 9001), UserRow(1, 9001)));
        await using var provider = CreateProvider(handler);

        await AssertUsersInvalidAsync(provider);
    }

    [Fact]
    public async Task GetUsersAsync_FailsOnTheFirstPageWhenTheTotalExceedsMaxUsers()
    {
        var handler = RouteUsers(Me(Admin),
            UserPage(3, UserRow(1, 9001), UserRow(2, 9002)),
            UserPage(3, UserRow(3, 9003)));

        await using var provider = CreateProvider(handler,
            options =>
            {
                options.PageSize = 2;
                options.MaxUsers = 2;
            });

        await AssertUsersInvalidAsync(provider);
        Assert.Equal(2, handler.Requests.Count);
    }

    [Fact]
    public async Task GetUsersAsync_AcceptsExactlyMaxUsers()
    {
        var handler = RouteUsers(Me(Admin),
            UserPage(3, UserRow(1, 9001), UserRow(2, 9002)),
            UserPage(3, UserRow(3, 9003)));

        await using var provider = CreateProvider(handler,
            options =>
            {
                options.PageSize = 2;
                options.MaxUsers = 3;
            });

        Assert.Equal(3,
            (await Client(provider)
                .GetUsersAsync())
            .Users.Count);
    }

    [Theory]
    [InlineData(Admin)]
    [InlineData(ManageUsers)]
    [InlineData(ManageUsers | ManageRequests)]
    public async Task GetUsersAsync_AcceptsAdminOrManageUsers(long permissions)
    {
        var handler = RouteUsers(Me(permissions), UserPage(1, UserRow(1, 9001)));
        await using var provider = CreateProvider(handler);

        await Client(provider)
            .GetUsersAsync();

        Assert.Equal(2, handler.Requests.Count);
    }

    [Theory]
    [InlineData(0L)]
    [InlineData(4L)]
    [InlineData(ManageRequests)]
    [InlineData(RequestView)]
    [InlineData(ManageRequests | RequestView)]
    public async Task GetUsersAsync_FailsBeforeListingUsersWithoutAdminOrManageUsers(long permissions)
    {
        var handler = RouteUsers(Me(permissions), UserPage(1, UserRow(1, 9001)));
        await using var provider = CreateProvider(handler);

        var exception = await Assert.ThrowsAsync<InvalidDataException>(() => Client(provider)
            .GetUsersAsync());

        Assert.Equal("The Seerr API key cannot read users' Plex accounts; it needs the Admin or Manage Users permission.",
            exception.Message);

        AssertNoSecrets(exception.Message);
        Assert.EndsWith("api/v1/auth/me", Assert.Single(handler.Requests).Uri.AbsolutePath, StringComparison.Ordinal);
    }

    [Fact]
    public async Task GetUsersAsync_TranslatesAFailureStatusOnAUserPage()
    {
        var handler = RouteUsers(Me(Admin));
        await using var provider = CreateProvider(handler);

        var exception = await Assert.ThrowsAsync<HttpRequestException>(() => Client(provider)
            .GetUsersAsync());

        Assert.Equal(HttpStatusCode.InternalServerError, exception.StatusCode);
        AssertNoSecrets(exception.Message);
    }

    [Fact]
    public async Task GetUsersAsync_PropagatesCallerCancellation()
    {
        var handler = SnapshotHttpMessageHandler.WaitingForCancellation();
        await using var provider = CreateProvider(handler);
        using var cancellation = new CancellationTokenSource();

        var read = Client(provider)
            .GetUsersAsync(cancellation.Token);

        await cancellation.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => read);
    }

    [Fact]
    public async Task GetUsersAsync_FailureMessagesNameNoUser()
    {
        var handler = RouteUsers(Me(Admin), UserPage(2, UserRow(123_456, 987_654), UserRow(123_455, 987_653)));
        await using var provider = CreateProvider(handler);

        var exception = await Assert.ThrowsAsync<InvalidDataException>(() => Client(provider)
            .GetUsersAsync());

        Assert.DoesNotContain("12345", exception.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("98765", exception.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("Synthetic", exception.Message, StringComparison.Ordinal);
        AssertNoSecrets(exception.Message);
    }

    [Fact]
    public void SeerrUserDto_BindsOnlyTheIdTheUserTypeAndThePlexId()
    {
        var dto = typeof(ISeerrClient).Assembly.GetType("Cleanarr.Seerr.Dtos.SeerrUserDto", true)!;

        var bound = dto
            .GetProperties(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)
            .Select(static property => property.GetCustomAttribute<JsonPropertyNameAttribute>()?.Name ?? property.Name)
            .Order(StringComparer.Ordinal)
            .ToArray();

        Assert.Equal(["id", "plexId", "userType"], bound);

        var banned = new[] { "email", "name", "avatar", "thumb", "token" };

        Assert.DoesNotContain(dto.GetProperties(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance),
            property => banned.Any(word => property.Name.Contains(word, StringComparison.OrdinalIgnoreCase)));
    }

    [Fact]
    public void SeerrUserModels_PrintNoIdentifier()
    {
        var user = new SeerrUser(123_456, SeerrUserKind.Plex, 987_654);
        var list = new SeerrUserList([user, new(123_457, SeerrUserKind.Local, null)], Now);

        Assert.DoesNotContain("123456", user.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("987654", user.ToString(), StringComparison.Ordinal);
        Assert.Equal("SeerrUserList { Count = 2 }", list.ToString());
    }

    // Helpers

    private static ISeerrClient Client(IServiceProvider provider) =>
        provider.GetRequiredService<ISeerrClient>();

    private static async Task AssertInvalidAsync(IServiceProvider provider)
    {
        var exception = await Assert.ThrowsAsync<InvalidDataException>(() => Client(provider)
            .GetRequestHistoryAsync(null));

        AssertNoSecrets(exception.Message);
    }

    private static async Task AssertUsersInvalidAsync(IServiceProvider provider)
    {
        var exception = await Assert.ThrowsAsync<InvalidDataException>(() => Client(provider)
            .GetUsersAsync());

        AssertNoSecrets(exception.Message);
    }

    private static void AssertNoSecrets(string message)
    {
        Assert.DoesNotContain(ApiKey, message, StringComparison.Ordinal);
        Assert.DoesNotContain("seerr.example", message, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("api/v1", message, StringComparison.OrdinalIgnoreCase);
    }

    private static ServiceProvider CreateProvider(
        SnapshotHttpMessageHandler handler,
        Action<SeerrOptions>? configure = null,
        TimeProvider? timeProvider = null) =>
        IntegrationTestServices.Build<ISeerrClient>(handler,
            services =>
            {
                services.AddSingleton(timeProvider ?? new ImmediateTimeProvider(Now));

                services.AddSeerrClient(options =>
                {
                    options.BaseUrl = BaseUrl;
                    options.ApiKey = ApiKey;
                    configure?.Invoke(options);
                });
            });

    // Serves auth/me, status, and request pages in order, by skip.
    private static SnapshotHttpMessageHandler Route(JsonObject me, params JsonObject[] pages) =>
        RouteWithStatus(me, null, pages);

    private static SnapshotHttpMessageHandler RouteWithStatus(JsonObject me, JsonObject? status, params JsonObject[] pages)
    {
        var pageIndex = 0;

        return new((request, _) =>
        {
            var path = request.Uri.AbsolutePath;

            if (path.EndsWith("api/v1/auth/me", StringComparison.Ordinal))
                return Task.FromResult(Json(me));

            if (path.EndsWith("api/v1/status", StringComparison.Ordinal))
                return Task.FromResult(Json(status ?? Status("2.7.3")));

            if (path.EndsWith("api/v1/request", StringComparison.Ordinal))
            {
                var index = Interlocked.Increment(ref pageIndex) - 1;

                return Task.FromResult(index < pages.Length
                    ? Json(pages[index])
                    : new HttpResponseMessage(HttpStatusCode.InternalServerError));
            }

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        });
    }

    // Serves auth/me and user pages in order. A request past the last page gets a 500.
    private static SnapshotHttpMessageHandler RouteUsers(JsonObject me, params JsonObject[] pages)
    {
        var pageIndex = 0;

        return new((request, _) =>
        {
            var path = request.Uri.AbsolutePath;

            if (path.EndsWith("api/v1/auth/me", StringComparison.Ordinal))
                return Task.FromResult(Json(me));

            if (path.EndsWith("api/v1/user", StringComparison.Ordinal))
            {
                var index = Interlocked.Increment(ref pageIndex) - 1;

                return Task.FromResult(index < pages.Length
                    ? Json(pages[index])
                    : new HttpResponseMessage(HttpStatusCode.InternalServerError));
            }

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        });
    }

    private static JsonObject UserPage(int total, params JsonObject[] users) =>
        new()
        {
            ["pageInfo"] = new JsonObject
            {
                ["pages"] = 1,
                ["pageSize"] = users.Length,
                ["results"] = total,
                ["page"] = 1,
            },
            ["results"] = new JsonArray(users
                .Select(static user => (JsonNode?)user.DeepClone())
                .ToArray()),
        };

    // A Seerr user as an admin sees it, with the fields the client must not bind.
    private static JsonObject UserRow(int id, long? plexId, int userType = 1) =>
        new()
        {
            ["id"] = id,
            ["email"] = $"synthetic.user{id}@seerr.example",
            ["plexUsername"] = $"synthetic-plex-user-{id}",
            ["jellyfinUsername"] = null,
            ["username"] = $"synthetic-user-{id}",
            ["displayName"] = $"Synthetic User {id}",
            ["userType"] = userType,
            ["plexId"] = plexId,
            ["avatar"] = "/avatar/synthetic.png",
            ["permissions"] = 32,
            ["requestCount"] = 3,
            ["createdAt"] = "2026-01-01T00:00:00.000Z",
        };

    private static HttpResponseMessage Json(JsonNode node) =>
        new(HttpStatusCode.OK)
        {
            Content = new StringContent(node.ToJsonString(), Encoding.UTF8, "application/json"),
        };

    private static JsonObject Me(long permissions) =>
        new()
        {
            ["id"] = 1,
            ["permissions"] = permissions,
            ["displayName"] = "Synthetic Admin",
            ["email"] = "synthetic.admin@seerr.example",
        };

    private static JsonObject Status(string version) =>
        new()
        {
            ["version"] = version,
            ["commitTag"] = "local",
            ["updateAvailable"] = false,
            ["commitsBehind"] = 0,
            ["restartRequired"] = false,
        };

    private static JsonObject Page(int total, params JsonObject[] rows) =>
        new()
        {
            ["pageInfo"] = new JsonObject
            {
                ["pages"] = 1,
                ["pageSize"] = rows.Length,
                ["results"] = total,
                ["page"] = 1,
            },
            ["results"] = new JsonArray(rows
                .Select(static row => (JsonNode?)row.DeepClone())
                .ToArray()),
            ["serviceErrors"] = new JsonObject(),
        };

    private static JsonObject User(int id, string displayName) =>
        new()
        {
            ["id"] = id,
            ["displayName"] = displayName,
        };

    private static JsonObject Row(
        int id,
        DateTimeOffset createdUtc,
        string type = "movie",
        int? tmdbId = null,
        int? tvdbId = null,
        int status = 2,
        bool is4k = false,
        bool? isAutoRequest = null,
        JsonObject? requester = null)
    {
        var row = new JsonObject
        {
            ["id"] = id,
            ["status"] = status,
            ["type"] = type,
            ["is4k"] = is4k,
            ["createdAt"] = createdUtc
                .UtcDateTime
                .ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture),
            ["updatedAt"] = createdUtc
                .UtcDateTime
                .ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture),
            ["media"] = new JsonObject
            {
                ["id"] = id + 10_000,
                ["mediaType"] = type,
                ["tmdbId"] = tmdbId ?? id + 1000,
                ["tvdbId"] = tvdbId,
                ["status"] = 5,
            },
            ["requestedBy"] = requester ?? User(10, "Synthetic B"),
            ["rootFolder"] = "/synthetic",
        };

        if (isAutoRequest is not null)
            row["isAutoRequest"] = isAutoRequest;

        return row;
    }

    private sealed class StallingContent : HttpContent
    {
        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) =>
            Task.Delay(Timeout.InfiniteTimeSpan);

        protected override bool TryComputeLength(out long length)
        {
            length = 0;

            return false;
        }

        protected override Task<Stream> CreateContentReadStreamAsync() =>
            Task.FromResult<Stream>(new StallingStream());
    }

    private sealed class StallingStream : Stream
    {
        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);

            return 0;
        }

        public override void Flush() { }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    private sealed class TruncatedContent(string prefix) : HttpContent
    {
        protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context)
        {
            await stream.WriteAsync(Encoding.UTF8.GetBytes(prefix));

            throw new IOException("The response ended prematurely.");
        }

        protected override bool TryComputeLength(out long length)
        {
            length = 0;

            return false;
        }

        protected override Task<Stream> CreateContentReadStreamAsync() =>
            Task.FromResult<Stream>(new TruncatedStream(Encoding.UTF8.GetBytes(prefix)));
    }

    private sealed class TruncatedStream(byte[] prefix) : Stream
    {
        private int _position;

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            if (_position >= prefix.Length)
                throw new IOException("The response ended prematurely.");

            var read = Math.Min(count, prefix.Length - _position);
            Array.Copy(prefix, _position, buffer, offset, read);
            _position += read;

            return read;
        }

        public override void Flush() { }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}

/// <summary>
///     A <see cref="TimeProvider" /> with a fixed clock whose timers fire at once, recording each requested delay, so
///     retry tests do not wait.
/// </summary>
internal sealed class ImmediateTimeProvider(DateTimeOffset utcNow) : TimeProvider
{
    private readonly List<TimeSpan> _delays = [];

    public IReadOnlyList<TimeSpan> Delays
    {
        get
        {
            lock (_delays)
            {
                return _delays.ToArray();
            }
        }
    }

    public override DateTimeOffset GetUtcNow() => utcNow;

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        lock (_delays)
        {
            _delays.Add(dueTime);
        }

        if (dueTime != Timeout.InfiniteTimeSpan)
            ThreadPool.QueueUserWorkItem(_ => callback(state));

        return new NoOpTimer();
    }

    private sealed class NoOpTimer : ITimer
    {
        public bool Change(TimeSpan dueTime, TimeSpan period) => true;

        public void Dispose() { }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
