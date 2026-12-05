namespace Cleanarr.Integrations.Tests;

public sealed class SonarrClientTests
{
    private const string ApiKey = "sonarr-key";

    [Fact]
    public async Task GetSystemStatusAsync_DeserializesAndSendsExpectedRequest()
    {
        const string json = """
                            {
                              "appName": "Sonarr",
                              "instanceName": "Television",
                              "version": "4.0.15",
                              "branch": "main",
                              "urlBase": "/sonarr",
                              "startTime": "2026-07-24T10:15:00+00:00",
                              "isDocker": true
                            }
                            """;

        var handler = SnapshotHttpMessageHandler.Returning(json);
        await using var provider = CreateProvider(handler);

        var status = await provider
            .GetRequiredService<ISonarrClient>()
            .GetSystemStatusAsync();

        Assert.Equal("Sonarr", status.AppName);
        Assert.Equal("Television", status.InstanceName);
        Assert.Equal("4.0.15", status.Version);
        Assert.Equal("main", status.Branch);
        Assert.Equal("/sonarr", status.UrlBase);
        Assert.Equal(DateTimeOffset.Parse("2026-07-24T10:15:00+00:00"), status.StartTime);
        Assert.True(status.IsDocker);
        var request = Assert.Single(handler.Requests);
        IntegrationTestServices.AssertJsonGet(request, "https://sonarr.example/proxy/sonarr/api/v3/system/status");
        Assert.Equal(ApiKey, request.Header("X-Api-Key"));
    }

    [Fact]
    public async Task GetSystemStatusAsync_ThrowsForNonSuccess()
    {
        var handler = SnapshotHttpMessageHandler.Returning(HttpStatusCode.ServiceUnavailable);
        await using var provider = CreateProvider(handler);

        var exception = await Assert.ThrowsAsync<HttpRequestException>(() => provider
            .GetRequiredService<ISonarrClient>()
            .GetSystemStatusAsync());

        Assert.Equal(HttpStatusCode.ServiceUnavailable, exception.StatusCode);
    }

    [Theory]
    [InlineData("""{"appName":""", typeof(JsonException))]
    [InlineData("""{"appName":" ","version":"4.0","startTime":"2026-07-24T10:15:00Z","isDocker":false}""",
        typeof(InvalidDataException))]
    [InlineData("""{"appName":"Sonarr","startTime":"2026-07-24T10:15:00Z","isDocker":false}""", typeof(JsonException))]
    public async Task GetSystemStatusAsync_RejectsInvalidJson(string json, Type exceptionType)
    {
        var handler = SnapshotHttpMessageHandler.Returning(json);
        await using var provider = CreateProvider(handler);

        _ = await Assert.ThrowsAsync(exceptionType,
            () => provider
                .GetRequiredService<ISonarrClient>()
                .GetSystemStatusAsync());
    }

    [Fact]
    public async Task GetSystemStatusAsync_PropagatesCancellation()
    {
        var handler = SnapshotHttpMessageHandler.WaitingForCancellation();
        await using var provider = CreateProvider(handler);
        using var cancellation = new CancellationTokenSource();

        var request = provider
            .GetRequiredService<ISonarrClient>()
            .GetSystemStatusAsync(cancellation.Token);

        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => request);

        Assert.True(Assert.Single(handler.Requests)
            .CancellationToken.IsCancellationRequested);
    }

    [Fact]
    public async Task DeleteSeriesAsync_DeletesFilesWithoutAddingImportListExclusion()
    {
        var handler = SnapshotHttpMessageHandler.Returning(HttpStatusCode.OK);
        await using var provider = CreateProvider(handler);

        await provider
            .GetRequiredService<ISonarrClient>()
            .DeleteSeriesAsync(42);

        var request = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Delete, request.Method);

        Assert.Equal(
            "https://sonarr.example/proxy/sonarr/api/v3/series/42?deleteFiles=true&addImportListExclusion=false",
            request.Uri.ToString());

        Assert.Equal(ApiKey, request.Header("X-Api-Key"));
    }

    [Fact]
    public async Task DeleteEpisodeFileAsync_SendsOneDeleteAndReportsDeleted()
    {
        var handler = SnapshotHttpMessageHandler.Returning(HttpStatusCode.OK);
        await using var provider = CreateProvider(handler);

        var result = await provider
            .GetRequiredService<ISonarrClient>()
            .DeleteEpisodeFileAsync(7001);

        Assert.Equal(SonarrEpisodeFileDeleteResult.Deleted, result);
        var request = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Delete, request.Method);
        Assert.Equal("https://sonarr.example/proxy/sonarr/api/v3/episodefile/7001", request.Uri.ToString());
        Assert.Equal(ApiKey, request.Header("X-Api-Key"));
    }

    [Fact]
    public async Task DeleteEpisodeFileAsync_404_IsNotFound()
    {
        var handler = SnapshotHttpMessageHandler.Returning(HttpStatusCode.NotFound);
        await using var provider = CreateProvider(handler);

        var result = await provider
            .GetRequiredService<ISonarrClient>()
            .DeleteEpisodeFileAsync(7001);

        Assert.Equal(SonarrEpisodeFileDeleteResult.NotFound, result);
        Assert.Single(handler.Requests);
    }

    [Theory]
    [InlineData(HttpStatusCode.Conflict)]
    [InlineData(HttpStatusCode.InternalServerError)]
    [InlineData(HttpStatusCode.BadGateway)]
    [InlineData(HttpStatusCode.Gone)]
    public async Task DeleteEpisodeFileAsync_OtherFailureStatus_ThrowsWithTheStatusAfterExactlyOneRequest(
        HttpStatusCode status)
    {
        var handler = SnapshotHttpMessageHandler.Returning(status);
        await using var provider = CreateProvider(handler);

        var exception = await Assert.ThrowsAsync<HttpRequestException>(() => provider
            .GetRequiredService<ISonarrClient>()
            .DeleteEpisodeFileAsync(7001));

        Assert.Equal(status, exception.StatusCode);
        Assert.DoesNotContain("sonarr.example", exception.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Single(handler.Requests);
    }

    [Fact]
    public async Task DeleteEpisodeFileAsync_TransportFailure_ThrowsWithNoStatusAfterExactlyOneRequest()
    {
        var handler = SnapshotHttpMessageHandler.Throwing(
            new("Connection reset by https://sonarr.example/proxy/sonarr/api/v3/episodefile/7001"));

        await using var provider = CreateProvider(handler);

        var exception = await Assert.ThrowsAsync<HttpRequestException>(() => provider
            .GetRequiredService<ISonarrClient>()
            .DeleteEpisodeFileAsync(7001));

        Assert.Null(exception.StatusCode);
        Assert.DoesNotContain("sonarr.example", exception.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Single(handler.Requests);
    }

    [Fact]
    public async Task DeleteEpisodeFileAsync_Timeout_ThrowsWithNoStatusAfterExactlyOneRequest()
    {
        var handler = new SnapshotHttpMessageHandler((_, _) =>
            Task.FromException<HttpResponseMessage>(new TaskCanceledException("The request timed out.")));

        await using var provider = CreateProvider(handler);

        var exception = await Assert.ThrowsAsync<HttpRequestException>(() => provider
            .GetRequiredService<ISonarrClient>()
            .DeleteEpisodeFileAsync(7001));

        Assert.Null(exception.StatusCode);
        var timeout = Assert.IsType<TimeoutException>(exception.InnerException);
        Assert.DoesNotContain("sonarr.example", timeout.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Single(handler.Requests);
    }

    [Fact]
    public async Task SetEpisodesMonitoredAsync_Timeout_ThrowsWithNoStatusAndATimeoutMarker()
    {
        var handler = new SnapshotHttpMessageHandler((_, _) =>
            Task.FromException<HttpResponseMessage>(new TaskCanceledException("The request timed out.")));

        await using var provider = CreateProvider(handler);

        var exception = await Assert.ThrowsAsync<HttpRequestException>(() => provider
            .GetRequiredService<ISonarrClient>()
            .SetEpisodesMonitoredAsync([11], false));

        Assert.Null(exception.StatusCode);
        Assert.IsType<TimeoutException>(exception.InnerException);
        Assert.Single(handler.Requests);
    }

    public static TheoryData<HttpStatusCode, string, string> Redirects =>
        new()
        {
            // A 303 to a login page turns the write into a GET that answers 200.
            { HttpStatusCode.OK, "GET", "https://sonarr.example/login" },

            // A 307 or 308 sends the same write again, elsewhere, and its answer is about that other address.
            { HttpStatusCode.OK, "DELETE", "https://other.example/api/v3/episodefile/7001" },
            { HttpStatusCode.NotFound, "GET", "https://sonarr.example/login" },
        };

    [Theory]
    [MemberData(nameof(Redirects))]
    public async Task DeleteEpisodeFileAsync_ARedirectedAnswerIsNeverDeletedOrNotFound(
        HttpStatusCode finalStatus,
        string finalMethod,
        string finalUri)
    {
        var handler = Redirecting(finalStatus, finalMethod, finalUri);
        await using var provider = CreateProvider(handler);

        await Assert.ThrowsAsync<InvalidDataException>(() => provider
            .GetRequiredService<ISonarrClient>()
            .DeleteEpisodeFileAsync(7001));

        Assert.Single(handler.Requests);
    }

    [Fact]
    public async Task SetEpisodesMonitoredAsync_ARedirectedAnswerIsNeverAConfirmation()
    {
        var handler = Redirecting(HttpStatusCode.OK,
            "PUT",
            "https://other.example/api/v3/episode/monitor",
            """[{"id":11,"monitored":false}]""");

        await using var provider = CreateProvider(handler);

        await Assert.ThrowsAsync<InvalidDataException>(() => provider
            .GetRequiredService<ISonarrClient>()
            .SetEpisodesMonitoredAsync([11], false));
    }

    [Theory]
    [InlineData(HttpStatusCode.SeeOther)]
    [InlineData(HttpStatusCode.TemporaryRedirect)]
    [InlineData(HttpStatusCode.PermanentRedirect)]
    public async Task SetEpisodesMonitoredAsync_ARedirectStatusIsNeverAConfirmationOrAPlainError(HttpStatusCode status)
    {
        // The registered handler does not follow redirects, so the 3xx itself reaches the client.
        var handler = SnapshotHttpMessageHandler.Returning("""[{"id":11,"monitored":false}]""", status);
        await using var provider = CreateProvider(handler);

        await Assert.ThrowsAsync<InvalidDataException>(() => provider
            .GetRequiredService<ISonarrClient>()
            .SetEpisodesMonitoredAsync([11], false));

        Assert.Single(handler.Requests);
    }

    /// <summary>
    ///     Answers the way HttpClient reports a followed redirect: the response's request message is the final request,
    ///     with the method and address the redirect led to.
    /// </summary>
    private static SnapshotHttpMessageHandler Redirecting(
        HttpStatusCode finalStatus,
        string finalMethod,
        string finalUri,
        string json = "{}") =>
        new((_, _) => Task.FromResult(new HttpResponseMessage(finalStatus)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json"),
            RequestMessage = new(new(finalMethod), finalUri),
        }));

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public async Task DeleteEpisodeFileAsync_RejectsANonPositiveIdWithoutSending(int episodeFileId)
    {
        var handler = SnapshotHttpMessageHandler.Returning(HttpStatusCode.OK);
        await using var provider = CreateProvider(handler);

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => provider
            .GetRequiredService<ISonarrClient>()
            .DeleteEpisodeFileAsync(episodeFileId));

        Assert.Empty(handler.Requests);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SetEpisodesMonitoredAsync_SendsOnePutWithExactlyTheRequestedEpisodes(bool monitored)
    {
        var flag = monitored
            ? "true"
            : "false";

        var handler = SnapshotHttpMessageHandler.Returning(
            $$"""[{"id":11,"monitored":{{flag}},"seasonNumber":2},{"id":12,"monitored":{{flag}}}]""",
            HttpStatusCode.Accepted);

        await using var provider = CreateProvider(handler);

        await provider
            .GetRequiredService<ISonarrClient>()
            .SetEpisodesMonitoredAsync([11, 12], monitored);

        var request = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Put, request.Method);
        Assert.Equal("https://sonarr.example/proxy/sonarr/api/v3/episode/monitor", request.Uri.ToString());
        Assert.Equal(ApiKey, request.Header("X-Api-Key"));

        using var body = JsonDocument.Parse(Assert.IsType<string>(request.Body));
        Assert.Equal([11, 12],
            body.RootElement
                .GetProperty("episodeIds")
                .EnumerateArray()
                .Select(id => id.GetInt32()));

        Assert.Equal(monitored,
            body.RootElement
                .GetProperty("monitored")
                .GetBoolean());
    }

    [Theory]
    [InlineData("""[{"monitored":false},{"id":12,"monitored":false}]""")] // an episode with no ID
    [InlineData("""[{"id":11,"monitored":false}]""")] // a requested episode missing
    [InlineData("""[{"id":11,"monitored":false},{"id":12,"monitored":false},{"id":13,"monitored":false}]""")]
    [InlineData("""[{"id":11,"monitored":false},{"id":11,"monitored":false}]""")] // repeated, one missing
    [InlineData("""[{"id":11,"monitored":false},{"id":12,"monitored":true}]""")] // not changed
    [InlineData("""[{"id":11,"monitored":false},{"id":12}]""")] // flag missing
    [InlineData("""[{"id":11,"monitored":false},null]""")]
    [InlineData("""[]""")]
    [InlineData("""{"id":11}""")]
    [InlineData("""[{"id":11,""")]
    public async Task SetEpisodesMonitoredAsync_RejectsAResponseThatDoesNotConfirmTheChange(string json)
    {
        var handler = SnapshotHttpMessageHandler.Returning(json, HttpStatusCode.Accepted);
        await using var provider = CreateProvider(handler);

        await Assert.ThrowsAsync<InvalidDataException>(() => provider
            .GetRequiredService<ISonarrClient>()
            .SetEpisodesMonitoredAsync([11, 12], false));

        Assert.Single(handler.Requests);
    }

    [Fact]
    public async Task SetEpisodesMonitoredAsync_FailureStatus_ThrowsWithTheStatusAfterExactlyOneRequest()
    {
        var handler = SnapshotHttpMessageHandler.Returning(HttpStatusCode.InternalServerError);
        await using var provider = CreateProvider(handler);

        var exception = await Assert.ThrowsAsync<HttpRequestException>(() => provider
            .GetRequiredService<ISonarrClient>()
            .SetEpisodesMonitoredAsync([11, 12], false));

        Assert.Equal(HttpStatusCode.InternalServerError, exception.StatusCode);
        Assert.Single(handler.Requests);
    }

    [Fact]
    public async Task SetEpisodesMonitoredAsync_TransportFailure_ThrowsWithNoStatusAfterExactlyOneRequest()
    {
        var handler = SnapshotHttpMessageHandler.Throwing(new("Connection reset."));
        await using var provider = CreateProvider(handler);

        var exception = await Assert.ThrowsAsync<HttpRequestException>(() => provider
            .GetRequiredService<ISonarrClient>()
            .SetEpisodesMonitoredAsync([11, 12], false));

        Assert.Null(exception.StatusCode);
        Assert.Single(handler.Requests);
    }

    public static TheoryData<int[]> InvalidEpisodeIdLists =>
        new()
        {
            Array.Empty<int>(),
            new[] { 11, 11 },
            new[] { 11, 0 },
            new[] { -3 },
        };

    [Theory]
    [MemberData(nameof(InvalidEpisodeIdLists))]
    public async Task SetEpisodesMonitoredAsync_RejectsAnInvalidListWithoutSending(int[] episodeIds)
    {
        var handler = SnapshotHttpMessageHandler.Returning("[]", HttpStatusCode.Accepted);
        await using var provider = CreateProvider(handler);

        await Assert.ThrowsAsync<ArgumentException>(() => provider
            .GetRequiredService<ISonarrClient>()
            .SetEpisodesMonitoredAsync(episodeIds, false));

        Assert.Empty(handler.Requests);
    }

    private static ServiceProvider CreateProvider(SnapshotHttpMessageHandler handler) =>
        IntegrationTestServices.Build<ISonarrClient>(handler,
            services => services.AddSonarrClient(options =>
            {
                options.BaseUrl = "https://sonarr.example/proxy/sonarr";
                options.ApiKey = ApiKey;
            }));
}
