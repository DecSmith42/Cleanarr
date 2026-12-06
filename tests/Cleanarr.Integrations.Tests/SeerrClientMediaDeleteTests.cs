using System.Text.Json.Nodes;
using Cleanarr.Seerr.Models;

namespace Cleanarr.Integrations.Tests;

/// <summary>
///     Design 09 section 12.1: the one Seerr write, <see cref="ISeerrClient.DeleteMediaRecordAsync" />, its answer
///     mapping (section 9.4), and the request fields clearing reads (the media ID and 4K status).
/// </summary>
public sealed partial class SeerrClientTests
{
    [Fact]
    public async Task DeleteMediaRecordAsync_SendsExactlyOneDeleteToTheRecordRouteWithNoSuffix()
    {
        var handler = SnapshotHttpMessageHandler.Returning(HttpStatusCode.NoContent);
        await using var provider = CreateProvider(handler);

        var result = await Client(provider)
            .DeleteMediaRecordAsync(42);

        Assert.Equal(SeerrMediaRecordDeleteResult.Deleted, result);

        var request = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Delete, request.Method);
        Assert.Equal($"{BaseUrl}/api/v1/media/42", request.Uri.AbsoluteUri);
        Assert.Empty(request.Uri.Query);
        Assert.Equal(ApiKey, request.Header("X-Api-Key"));
        Assert.False(request.Headers.ContainsKey("X-API-User"));
        Assert.Null(request.Body);
    }

    [Theory]
    [InlineData(HttpStatusCode.OK)]
    [InlineData(HttpStatusCode.Accepted)]
    [InlineData(HttpStatusCode.ResetContent)]
    public async Task DeleteMediaRecordAsync_ReportsAnotherSuccessStatusAsUnexpected(HttpStatusCode statusCode)
    {
        var handler = SnapshotHttpMessageHandler.Returning(statusCode);
        await using var provider = CreateProvider(handler);

        var result = await Client(provider)
            .DeleteMediaRecordAsync(42);

        Assert.Equal(SeerrMediaRecordDeleteResult.UnexpectedSuccess, result);
        Assert.Single(handler.Requests);
    }

    [Theory]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.NotFound)]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.InternalServerError)]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    public async Task DeleteMediaRecordAsync_KeepsAnErrorStatus(HttpStatusCode statusCode)
    {
        var handler = SnapshotHttpMessageHandler.Returning(statusCode);
        await using var provider = CreateProvider(handler);

        var exception = await Assert.ThrowsAsync<HttpRequestException>(() => Client(provider)
            .DeleteMediaRecordAsync(42));

        Assert.Equal(statusCode, exception.StatusCode);
        Assert.Null(exception.InnerException);
        AssertNoSecrets(exception.Message);
        Assert.Single(handler.Requests);
    }

    [Fact]
    public async Task DeleteMediaRecordAsync_NeverRetriesEvenAfterA429()
    {
        var handler = new SnapshotHttpMessageHandler((_, _) =>
        {
            var limited = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
            limited.Headers.RetryAfter = new(TimeSpan.FromSeconds(1));

            return Task.FromResult(limited);
        });

        var time = new ImmediateTimeProvider(Now);
        await using var provider = CreateProvider(handler, options => options.MaxRateLimitRetries = 5, time);

        var exception = await Assert.ThrowsAsync<HttpRequestException>(() => Client(provider)
            .DeleteMediaRecordAsync(42));

        Assert.Equal(HttpStatusCode.TooManyRequests, exception.StatusCode);
        Assert.IsNotType<SeerrRateLimitExceededException>(exception);
        Assert.Single(handler.Requests);
        Assert.Empty(time.Delays);
    }

    [Theory]
    [InlineData(HttpStatusCode.MovedPermanently)]
    [InlineData(HttpStatusCode.Found)]
    [InlineData(HttpStatusCode.SeeOther)]
    [InlineData(HttpStatusCode.TemporaryRedirect)]
    [InlineData(HttpStatusCode.PermanentRedirect)]
    [InlineData(HttpStatusCode.NotModified)]
    public async Task DeleteMediaRecordAsync_TreatsARedirectAsAnUnknownOutcome(HttpStatusCode statusCode)
    {
        var handler = new SnapshotHttpMessageHandler((_, _) =>
        {
            var response = new HttpResponseMessage(statusCode);
            response.Headers.Location = new("https://elsewhere.example/api/v1/media/42");

            return Task.FromResult(response);
        });

        await using var provider = CreateProvider(handler);

        var exception = await Assert.ThrowsAsync<InvalidDataException>(() => Client(provider)
            .DeleteMediaRecordAsync(42));

        Assert.DoesNotContain("elsewhere", exception.Message, StringComparison.Ordinal);
        AssertNoSecrets(exception.Message);
        Assert.Single(handler.Requests);
    }

    [Fact]
    public async Task DeleteMediaRecordAsync_TreatsAnAnswerToAnotherRequestAsAnUnknownOutcome()
    {
        // A handler that followed a 303 would answer the GET it turned the DELETE into.
        var handler = new SnapshotHttpMessageHandler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.NoContent)
        {
            RequestMessage = new(HttpMethod.Get, $"{BaseUrl}/login"),
        }));

        await using var provider = CreateProvider(handler);

        await Assert.ThrowsAsync<InvalidDataException>(() => Client(provider)
            .DeleteMediaRecordAsync(42));
    }

    [Fact]
    public async Task DeleteMediaRecordAsync_ATimeoutHasNoStatusAndAnInnerTimeout()
    {
        var handler = new SnapshotHttpMessageHandler((_, _) =>
            Task.FromException<HttpResponseMessage>(new TaskCanceledException("The operation timed out.")));

        await using var provider = CreateProvider(handler);

        var exception = await Assert.ThrowsAsync<HttpRequestException>(() => Client(provider)
            .DeleteMediaRecordAsync(42));

        Assert.Null(exception.StatusCode);
        Assert.IsType<TimeoutException>(exception.InnerException);
        Assert.Equal("The Seerr request timed out.", exception.Message);
        Assert.Single(handler.Requests);
    }

    [Fact]
    public async Task DeleteMediaRecordAsync_ATransportFailureHasNoStatusAndNoTimeout()
    {
        var handler = SnapshotHttpMessageHandler.Throwing(new($"Connection to {BaseUrl}?key={ApiKey} refused."));
        await using var provider = CreateProvider(handler);

        var exception = await Assert.ThrowsAsync<HttpRequestException>(() => Client(provider)
            .DeleteMediaRecordAsync(42));

        Assert.Null(exception.StatusCode);
        Assert.Null(exception.InnerException);
        AssertNoSecrets(exception.Message);
        Assert.Single(handler.Requests);
    }

    [Fact]
    public async Task DeleteMediaRecordAsync_PropagatesCallerCancellation()
    {
        var handler = SnapshotHttpMessageHandler.WaitingForCancellation();
        await using var provider = CreateProvider(handler);
        using var cancellation = new CancellationTokenSource();

        var task = Client(provider)
            .DeleteMediaRecordAsync(42, cancellation.Token);

        await cancellation.CancelAsync();

        var exception = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => task);

        Assert.Equal(cancellation.Token, exception.CancellationToken);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public async Task DeleteMediaRecordAsync_RefusesANonPositiveIdWithoutSending(int mediaId)
    {
        var handler = SnapshotHttpMessageHandler.Returning(HttpStatusCode.NoContent);
        await using var provider = CreateProvider(handler);

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => Client(provider)
            .DeleteMediaRecordAsync(mediaId));

        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task DeleteMediaRecordAsync_OnTheUnconfiguredClientThrowsNotConfigured()
    {
        await Assert.ThrowsAsync<SeerrNotConfiguredException>(() => new UnconfiguredSeerrClient()
            .DeleteMediaRecordAsync(42));
    }

    [Fact]
    public void TheMediaRecordDeleteIsTheClientsOnlyWrite()
    {
        var writes = typeof(ISeerrClient)
            .GetMethods()
            .Where(method => !method.Name.StartsWith("Get", StringComparison.Ordinal) &&
                             !method.Name.StartsWith("get_", StringComparison.Ordinal))
            .Select(method => method.Name);

        Assert.Equal([nameof(ISeerrClient.DeleteMediaRecordAsync)], writes);
    }

    [Theory]
    [InlineData(2L, true)] // ADMIN
    [InlineData(16L, true)] // MANAGE_REQUESTS
    [InlineData(8L, false)] // MANAGE_USERS
    [InlineData(16384L, false)] // REQUEST_VIEW
    [InlineData(0L, false)]
    public async Task GetStatusAsync_ReportsWhetherTheKeyCanManageRequests(long permissions, bool expected)
    {
        var handler = RouteWithStatus(Me(permissions), Status("2.7.3"));
        await using var provider = CreateProvider(handler);

        var status = await Client(provider)
            .GetStatusAsync();

        Assert.Equal(expected, status.CanManageRequests);
    }

    [Theory]
    [InlineData(1, SeerrMediaStatus.Unknown)]
    [InlineData(5, SeerrMediaStatus.Available)]
    [InlineData(6, SeerrMediaStatus.Blocklisted)]
    [InlineData(7, SeerrMediaStatus.Deleted)]
    [InlineData(0, null)]
    [InlineData(8, null)]
    public async Task GetRequestHistoryAsync_MapsTheMediaIdAndItsFourKStatus(int status4k, SeerrMediaStatus? expected)
    {
        var row = Row(3, Now.AddDays(-1));
        ((JsonObject)row["media"]!)["status4k"] = status4k;
        var handler = Route(Me(Admin), Page(1, row));
        await using var provider = CreateProvider(handler);

        var request = Assert.Single((await Client(provider)
                .GetRequestHistoryAsync(null))
            .Requests);

        Assert.Equal(10_003, request.MediaId);
        Assert.Equal(expected, request.MediaStatus4k);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(0)]
    [InlineData(-4)]
    public async Task GetRequestHistoryAsync_LeavesAMissingMediaIdAndFourKStatusNull(int? mediaId)
    {
        var row = Row(3, Now.AddDays(-1));
        ((JsonObject)row["media"]!)["id"] = mediaId;
        var handler = Route(Me(Admin), Page(1, row));
        await using var provider = CreateProvider(handler);

        var request = Assert.Single((await Client(provider)
                .GetRequestHistoryAsync(null))
            .Requests);

        Assert.Null(request.MediaId);
        Assert.Null(request.MediaStatus4k);
    }

    [Fact]
    public async Task GetRequestHistoryAsync_ATimeoutCarriesAnInnerTimeout()
    {
        var handler = new SnapshotHttpMessageHandler((_, _) =>
            Task.FromException<HttpResponseMessage>(new TaskCanceledException("The operation timed out.")));

        await using var provider = CreateProvider(handler);

        var exception = await Assert.ThrowsAsync<HttpRequestException>(() => Client(provider)
            .GetRequestHistoryAsync(null));

        Assert.Null(exception.StatusCode);
        Assert.IsType<TimeoutException>(exception.InnerException);
    }
}
