namespace Cleanarr.Integrations.Tests;

public sealed class TautulliClientTests
{
    private const string ApiKey = "key +/?&= value";

    [Fact]
    public async Task GetMovieHistoryAsync_DeserializesHistoryAndSendsDateFilters()
    {
        const string json = """
                            {
                              "response": {
                                "result": "success",
                                "message": null,
                                "data": {
                                  "recordsTotal": 2,
                                  "data": [
                                    {
                                      "date": 1720000000,
                                      "title": "The Angry Birds Movie 2",
                                      "year": 2019,
                                      "media_type": "movie",
                                      "rating_key": 42,
                                      "play_duration": 5800,
                                      "user_id": 8008135,
                                      "guid": "plex://movie/5d776b59ad5437001f79c6f8"
                                    },
                                    {
                                      "date": 1720000100,
                                      "title": "Movie without a year",
                                      "year": "",
                                      "media_type": "movie",
                                      "rating_key": 43,
                                      "play_duration": 100,
                                      "user_id": "",
                                      "guid": null
                                    }
                                  ]
                                }
                              }
                            }
                            """;

        var handler = SnapshotHttpMessageHandler.Returning(json);
        await using var provider = CreateProvider(handler);

        var records = await provider
            .GetRequiredService<ITautulliClient>()
            .GetMovieHistoryAsync(new(2025, 7, 29), new(2026, 7, 29));

        Assert.Equal(2, records.Count);
        var record = records[0];
        Assert.Equal("The Angry Birds Movie 2", record.Title);
        Assert.Equal(2019, record.Year);
        Assert.Equal(1720000000, record.Date);
        Assert.Equal(8008135, record.UserId);
        Assert.Equal("plex://movie/5d776b59ad5437001f79c6f8", record.Guid);
        Assert.Null(records[1].Year);
        Assert.Null(records[1].UserId);
        Assert.Null(records[1].Guid);
        var request = Assert.Single(handler.Requests);
        var query = request.Query();
        Assert.Equal("get_history", query["cmd"]);
        Assert.Equal("movie", query["media_type"]);
        Assert.Equal("2025-07-29", query["after"]);
        Assert.Equal("2026-07-29", query["before"]);
        Assert.Equal("1000", query["length"]);
        Assert.DoesNotContain(ApiKey, request.Uri.OriginalString, StringComparison.Ordinal);
        Assert.Contains($"apikey={Uri.EscapeDataString(ApiKey)}", request.Uri.OriginalString, StringComparison.Ordinal);
    }

    [Fact]
    public async Task GetTautulliInfoAsync_DeserializesSuccessEnvelopeAndSendsExpectedRequest()
    {
        const string json = """
                            {
                              "response": {
                                "result": "success",
                                "message": null,
                                "data": {
                                  "tautulli_version": "2.15.3",
                                  "tautulli_install_type": "git",
                                  "tautulli_branch": "master",
                                  "tautulli_commit": "def456",
                                  "tautulli_platform": "Windows",
                                  "tautulli_platform_release": "11",
                                  "tautulli_python_version": "3.13"
                                }
                              }
                            }
                            """;

        var handler = SnapshotHttpMessageHandler.Returning(json);
        await using var provider = CreateProvider(handler);

        var info = await provider
            .GetRequiredService<ITautulliClient>()
            .GetTautulliInfoAsync();

        Assert.Equal("2.15.3", info.TautulliVersion);
        Assert.Equal("git", info.TautulliInstallType);
        Assert.Equal("master", info.TautulliBranch);
        Assert.Equal("def456", info.TautulliCommit);
        Assert.Equal("Windows", info.TautulliPlatform);
        Assert.Equal("11", info.TautulliPlatformRelease);
        Assert.Equal("3.13", info.TautulliPythonVersion);

        var request = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Get, request.Method);
        Assert.Equal("https://tautulli.example/proxy/tautulli/api/v2", request.Uri.GetLeftPart(UriPartial.Path));

        Assert.Contains(request.Headers["Accept"],
            static value => value.Equals("application/json", StringComparison.OrdinalIgnoreCase));

        var query = request.Query();
        Assert.Equal(3, query.Count);
        Assert.Equal("get_tautulli_info", query["cmd"]);
        Assert.Equal("json", query["out_type"]);
        Assert.Equal(ApiKey, query["apikey"]);
        Assert.Contains($"apikey={Uri.EscapeDataString(ApiKey)}", request.Uri.OriginalString, StringComparison.Ordinal);
    }

    [Fact]
    public async Task GetTautulliInfoAsync_RejectsFailureEnvelopeWithoutExposingServerMessage()
    {
        const string secretMessage = "server-secret-message";

        const string json = """
                            {
                              "response": {
                                "result": "error",
                                "message": "server-secret-message",
                                "data": null
                              }
                            }
                            """;

        var handler = SnapshotHttpMessageHandler.Returning(json);
        await using var provider = CreateProvider(handler);

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => provider
            .GetRequiredService<ITautulliClient>()
            .GetTautulliInfoAsync());

        Assert.DoesNotContain(secretMessage, exception.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task GetTautulliInfoAsync_ThrowsForNonSuccessWithoutApiKey()
    {
        var handler = SnapshotHttpMessageHandler.Returning(HttpStatusCode.BadGateway);
        await using var provider = CreateProvider(handler);

        var exception = await Assert.ThrowsAsync<HttpRequestException>(() => provider
            .GetRequiredService<ITautulliClient>()
            .GetTautulliInfoAsync());

        Assert.Equal(HttpStatusCode.BadGateway, exception.StatusCode);
        Assert.DoesNotContain(ApiKey, exception.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain(Uri.EscapeDataString(ApiKey), exception.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task GetTautulliInfoAsync_SanitizesTransportException()
    {
        var transportException = new HttpRequestException($"Transport failed for apikey={ApiKey}");
        var handler = SnapshotHttpMessageHandler.Throwing(transportException);
        await using var provider = CreateProvider(handler);

        var exception = await Assert.ThrowsAsync<HttpRequestException>(() => provider
            .GetRequiredService<ITautulliClient>()
            .GetTautulliInfoAsync());

        Assert.Null(exception.InnerException);
        Assert.DoesNotContain(ApiKey, exception.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain(Uri.EscapeDataString(ApiKey), exception.ToString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("""{"response":""", typeof(JsonException))]
    [InlineData("""{}""", typeof(InvalidOperationException))]
    [InlineData("""{"response":{"result":"success","message":null,"data":null}}""", typeof(InvalidOperationException))]
    [InlineData("""{"response":{"result":"success","message":null,"data":{"tautulli_version":" "}}}""",
        typeof(InvalidOperationException))]
    public async Task GetTautulliInfoAsync_RejectsMalformedOrIncompleteJson(string json, Type exceptionType)
    {
        var handler = SnapshotHttpMessageHandler.Returning(json);
        await using var provider = CreateProvider(handler);

        _ = await Assert.ThrowsAsync(exceptionType,
            () => provider
                .GetRequiredService<ITautulliClient>()
                .GetTautulliInfoAsync());
    }

    [Fact]
    public async Task GetTautulliInfoAsync_PropagatesCancellation()
    {
        var handler = SnapshotHttpMessageHandler.WaitingForCancellation();
        await using var provider = CreateProvider(handler);
        using var cancellation = new CancellationTokenSource();

        var request = provider
            .GetRequiredService<ITautulliClient>()
            .GetTautulliInfoAsync(cancellation.Token);

        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => request);

        Assert.True(Assert.Single(handler.Requests)
            .CancellationToken.IsCancellationRequested);
    }

    [Fact]
    public async Task GetMovieMetadataAsync_DeserializesMetadataAndSendsRatingKey()
    {
        const string json = """
                            {
                              "response": {
                                "result": "success",
                                "message": null,
                                "data": {
                                  "rating_key": "42",
                                  "media_type": "movie",
                                  "title": "The Angry Birds Movie 2",
                                  "year": "2019",
                                  "guid": "plex://movie/5d776b59ad5437001f79c6f8",
                                  "guids": ["imdb://tt5822536", "tmdb://454626"]
                                }
                              }
                            }
                            """;

        var handler = SnapshotHttpMessageHandler.Returning(json);
        await using var provider = CreateProvider(handler);

        var metadata = await provider
            .GetRequiredService<ITautulliClient>()
            .GetMovieMetadataAsync(42);

        Assert.Equal(42, metadata.RatingKey);
        Assert.Equal("movie", metadata.MediaType);
        Assert.Equal("The Angry Birds Movie 2", metadata.Title);
        Assert.Equal(2019, metadata.Year);
        Assert.Equal("plex://movie/5d776b59ad5437001f79c6f8", metadata.Guid);
        Assert.Equal(["imdb://tt5822536", "tmdb://454626"], metadata.Guids);

        var request = Assert.Single(handler.Requests);
        var query = request.Query();
        Assert.Equal("get_metadata", query["cmd"]);
        Assert.Equal("42", query["rating_key"]);
        Assert.DoesNotContain(ApiKey, request.Uri.OriginalString, StringComparison.Ordinal);
        Assert.Contains($"apikey={Uri.EscapeDataString(ApiKey)}", request.Uri.OriginalString, StringComparison.Ordinal);
    }

    [Fact]
    public async Task GetMovieMetadataAsync_DeserializesItemWithoutExternalGuids()
    {
        const string json = """
                            {
                              "response": {
                                "result": "success",
                                "message": null,
                                "data": {
                                  "rating_key": "42",
                                  "media_type": "movie",
                                  "title": "Unmatched Movie",
                                  "year": "",
                                  "guid": "",
                                  "guids": []
                                }
                              }
                            }
                            """;

        var handler = SnapshotHttpMessageHandler.Returning(json);
        await using var provider = CreateProvider(handler);

        var metadata = await provider
            .GetRequiredService<ITautulliClient>()
            .GetMovieMetadataAsync(42);

        Assert.Null(metadata.Year);
        Assert.Empty(metadata.Guid ?? string.Empty);
        Assert.Empty(metadata.Guids);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public async Task GetMovieMetadataAsync_RejectsNonPositiveRatingKeyWithoutSendingRequest(int ratingKey)
    {
        var handler = SnapshotHttpMessageHandler.Returning(HttpStatusCode.OK);
        await using var provider = CreateProvider(handler);

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => provider
            .GetRequiredService<ITautulliClient>()
            .GetMovieMetadataAsync(ratingKey));

        Assert.Empty(handler.Requests);
    }

    [Theory]
    [InlineData("""{"response":{"result":"success","message":null,"data":null}}""")]
    [InlineData("""{"response":{"result":"success","message":null,"data":{"rating_key":"99","media_type":"movie"}}}""")]
    [InlineData(
        """{"response":{"result":"success","message":null,"data":{"rating_key":"42","media_type":"episode"}}}""")]
    [InlineData("""{"response":{"result":"success","message":null,"data":{"rating_key":null,"media_type":"movie"}}}""")]
    public async Task GetMovieMetadataAsync_RejectsMissingOrMismatchedMetadata(string json)
    {
        var handler = SnapshotHttpMessageHandler.Returning(json);
        await using var provider = CreateProvider(handler);

        await Assert.ThrowsAsync<InvalidOperationException>(() => provider
            .GetRequiredService<ITautulliClient>()
            .GetMovieMetadataAsync(42));
    }

    [Fact]
    public async Task GetMovieMetadataAsync_RejectsMalformedJson()
    {
        const string json = """{"response":""";
        var handler = SnapshotHttpMessageHandler.Returning(json);
        await using var provider = CreateProvider(handler);

        await Assert.ThrowsAsync<JsonException>(() => provider
            .GetRequiredService<ITautulliClient>()
            .GetMovieMetadataAsync(42));
    }

    [Fact]
    public async Task GetMovieMetadataAsync_ThrowsForNonSuccessWithoutApiKey()
    {
        var handler = SnapshotHttpMessageHandler.Returning(HttpStatusCode.BadGateway);
        await using var provider = CreateProvider(handler);

        var exception = await Assert.ThrowsAsync<HttpRequestException>(() => provider
            .GetRequiredService<ITautulliClient>()
            .GetMovieMetadataAsync(42));

        Assert.Equal(HttpStatusCode.BadGateway, exception.StatusCode);
        Assert.DoesNotContain(ApiKey, exception.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain(Uri.EscapeDataString(ApiKey), exception.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task GetMovieMetadataAsync_SanitizesTransportException()
    {
        var transportException = new HttpRequestException($"Transport failed for apikey={ApiKey}");
        var handler = SnapshotHttpMessageHandler.Throwing(transportException);
        await using var provider = CreateProvider(handler);

        var exception = await Assert.ThrowsAsync<HttpRequestException>(() => provider
            .GetRequiredService<ITautulliClient>()
            .GetMovieMetadataAsync(42));

        Assert.Null(exception.InnerException);
        Assert.DoesNotContain(ApiKey, exception.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain(Uri.EscapeDataString(ApiKey), exception.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task GetMovieMetadataAsync_PropagatesCancellation()
    {
        var handler = SnapshotHttpMessageHandler.WaitingForCancellation();
        await using var provider = CreateProvider(handler);
        using var cancellation = new CancellationTokenSource();

        var request = provider
            .GetRequiredService<ITautulliClient>()
            .GetMovieMetadataAsync(42, cancellation.Token);

        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => request);

        Assert.True(Assert.Single(handler.Requests)
            .CancellationToken.IsCancellationRequested);
    }

    private static ServiceProvider CreateProvider(SnapshotHttpMessageHandler handler) =>
        IntegrationTestServices.Build<ITautulliClient>(handler,
            services => services.AddTautulliClient(options =>
            {
                options.BaseUrl = "https://tautulli.example/proxy/tautulli";
                options.ApiKey = ApiKey;
            }));
}
