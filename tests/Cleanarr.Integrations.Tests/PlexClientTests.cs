namespace Cleanarr.Integrations.Tests;

public sealed class PlexClientTests
{
    [Fact]
    public async Task GetIdentityAsync_DeserializesAndSendsExpectedRequest()
    {
        const string json = """
                            {
                              "MediaContainer": {
                                "size": 1,
                                "claimed": true,
                                "machineIdentifier": "plex-machine",
                                "version": "1.41.7"
                              }
                            }
                            """;

        var handler = SnapshotHttpMessageHandler.Returning(json);
        await using var provider = CreateProvider(handler);

        var identity = await provider
            .GetRequiredService<IPlexClient>()
            .GetIdentityAsync();

        Assert.Equal(1, identity.Size);
        Assert.True(identity.Claimed);
        Assert.Equal("plex-machine", identity.MachineIdentifier);
        Assert.Equal("1.41.7", identity.Version);
        var request = Assert.Single(handler.Requests);
        IntegrationTestServices.AssertJsonGet(request, "https://plex.example/proxy/plex/identity");
        Assert.Equal("plex-token", request.Header("X-Plex-Token"));
        Assert.Equal("cleanarr-tests", request.Header("X-Plex-Client-Identifier"));
        Assert.Equal("Cleanarr Tests", request.Header("X-Plex-Product"));
        Assert.Equal("1.0.0", request.Header("X-Plex-Version"));
    }

    [Fact]
    public async Task GetIdentityAsync_ThrowsForNonSuccess()
    {
        var handler = SnapshotHttpMessageHandler.Returning(HttpStatusCode.Unauthorized);
        await using var provider = CreateProvider(handler);

        var exception = await Assert.ThrowsAsync<HttpRequestException>(() => provider
            .GetRequiredService<IPlexClient>()
            .GetIdentityAsync());

        Assert.Equal(HttpStatusCode.Unauthorized, exception.StatusCode);
    }

    [Theory]
    [InlineData("""{"MediaContainer":""")]
    [InlineData("""{}""")]
    [InlineData("""{"MediaContainer":{"version":"1.41.7"}}""")]
    [InlineData("""{"MediaContainer":{"machineIdentifier":"plex-machine"}}""")]
    public async Task GetIdentityAsync_RejectsMalformedOrIncompleteJson(string json)
    {
        var handler = SnapshotHttpMessageHandler.Returning(json);
        await using var provider = CreateProvider(handler);

        await Assert.ThrowsAsync<InvalidOperationException>(() => provider
            .GetRequiredService<IPlexClient>()
            .GetIdentityAsync());
    }

    [Fact]
    public async Task GetIdentityAsync_PropagatesCancellation()
    {
        var handler = SnapshotHttpMessageHandler.WaitingForCancellation();
        await using var provider = CreateProvider(handler);
        using var cancellation = new CancellationTokenSource();

        var request = provider
            .GetRequiredService<IPlexClient>()
            .GetIdentityAsync(cancellation.Token);

        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => request);

        Assert.True(Assert.Single(handler.Requests)
            .CancellationToken.IsCancellationRequested);
    }

    [Fact]
    public async Task GetShowSectionKeysAsync_ReturnsOnlyShowSections()
    {
        const string json = """
                            {
                              "MediaContainer": {
                                "Directory": [
                                  { "key": "1", "type": "movie" },
                                  { "key": "2", "type": "show" },
                                  { "key": "7", "type": "show" },
                                  { "key": "9", "type": "artist" }
                                ]
                              }
                            }
                            """;

        var handler = SnapshotHttpMessageHandler.Returning(json);
        await using var provider = CreateProvider(handler);

        var keys = await provider
            .GetRequiredService<IPlexClient>()
            .GetShowSectionKeysAsync();

        Assert.Equal(["2", "7"], keys);
        var request = Assert.Single(handler.Requests);
        IntegrationTestServices.AssertJsonGet(request, "https://plex.example/proxy/plex/library/sections");
        Assert.Equal("plex-token", request.Header("X-Plex-Token"));
    }

    [Theory]
    [InlineData("""{"MediaContainer":{"Directory":[{"key":"../x","type":"show"}]}}""")]
    [InlineData("""{"MediaContainer":{"Directory":[{"type":"show"}]}}""")]
    [InlineData("""{"MediaContainer":{"Directory":[{"key":"2","type":"show"},{"key":"3"}]}}""")]
    [InlineData("""{"MediaContainer":{"Directory":[{"key":"2","type":"show"},null]}}""")]
    [InlineData("""{"MediaContainer":{"size":2}}""")]
    [InlineData("""{"MediaContainer":{"size":2,"Directory":[{"key":"2","type":"show"}]}}""")]
    [InlineData("""{"MediaContainer":{}}""")]
    [InlineData("""{}""")]
    [InlineData("""{"MediaContainer":""")]
    public async Task GetShowSectionKeysAsync_RejectsInvalidResponses(string json)
    {
        var handler = SnapshotHttpMessageHandler.Returning(json);
        await using var provider = CreateProvider(handler);

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => provider
            .GetRequiredService<IPlexClient>()
            .GetShowSectionKeysAsync());

        Assert.DoesNotContain("plex-token", exception.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("plex.example", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task GetShowSectionKeysAsync_AcceptsAnExplicitlyEmptyServer()
    {
        var handler = SnapshotHttpMessageHandler.Returning("""{"MediaContainer":{"size":0}}""");
        await using var provider = CreateProvider(handler);

        Assert.Empty(await provider
            .GetRequiredService<IPlexClient>()
            .GetShowSectionKeysAsync());
    }

    [Theory]
    [InlineData("""{"MediaContainer":{"size":1}}""")]
    [InlineData("""{"MediaContainer":{"size":2,"Metadata":[{"type":"episode","guid":"plex://episode/a1","grandparentRatingKey":"7"}]}}""")]
    [InlineData("""{"MediaContainer":{}}""")]
    [InlineData("""{}""")]
    [InlineData("""null""")]
    public async Task FindEpisodesByGuidAsync_RejectsAResultWithoutItsItems(string json)
    {
        var handler = SnapshotHttpMessageHandler.Returning(json);
        await using var provider = CreateProvider(handler);

        await Assert.ThrowsAsync<InvalidOperationException>(() => provider
            .GetRequiredService<IPlexClient>()
            .FindEpisodesByGuidAsync("2", "plex://episode/a1"));
    }

    [Fact]
    public async Task LibraryTransportFailuresKeepNoAddress()
    {
        var handler = SnapshotHttpMessageHandler.Throwing(
            new("Connection refused (plex.example:32400)", new IOException("plex.example:32400")));

        await using var provider = CreateProvider(handler);

        var exception = await Assert.ThrowsAsync<HttpRequestException>(() => provider
            .GetRequiredService<IPlexClient>()
            .GetShowSectionKeysAsync());

        Assert.DoesNotContain("plex.example", exception.Message, StringComparison.Ordinal);
        Assert.Null(exception.InnerException);
    }

    [Fact]
    public async Task FindEpisodesByGuidAsync_SendsTheFilterAndReadsTheShowKey()
    {
        const string json = """
                            {
                              "MediaContainer": {
                                "size": 1,
                                "Metadata": [
                                  {
                                    "ratingKey": "9001",
                                    "type": "episode",
                                    "guid": "plex://episode/5d9c0000000000000000aa01",
                                    "grandparentRatingKey": "777",
                                    "grandparentTitle": "Synthetic show"
                                  }
                                ]
                              }
                            }
                            """;

        var handler = SnapshotHttpMessageHandler.Returning(json);
        await using var provider = CreateProvider(handler);

        var matches = await provider
            .GetRequiredService<IPlexClient>()
            .FindEpisodesByGuidAsync("2", "plex://episode/5d9c0000000000000000aa01");

        var match = Assert.Single(matches);
        Assert.Equal("plex://episode/5d9c0000000000000000aa01", match.Guid);
        Assert.Equal("episode", match.Type);
        Assert.Equal(777, match.GrandparentRatingKey);

        var request = Assert.Single(handler.Requests);
        Assert.Equal("/proxy/plex/library/sections/2/all", request.Uri.AbsolutePath);
        var query = request.Query();
        Assert.Equal("4", query["type"]);
        Assert.Equal("plex://episode/5d9c0000000000000000aa01", query["guid"]);
        Assert.Equal("2", query["X-Plex-Container-Size"]);
        Assert.Contains("guid=plex%3A%2F%2Fepisode%2F", request.Uri.Query, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("""{"MediaContainer":{"size":0}}""", null)]
    [InlineData("""{"MediaContainer":{"Metadata":[{"type":"episode","guid":"plex://episode/a1","grandparentRatingKey":"x7"}]}}""", "none")]
    [InlineData("""{"MediaContainer":{"Metadata":[{"type":"episode","guid":"plex://episode/a1","grandparentRatingKey":0}]}}""", "none")]
    [InlineData("""{"MediaContainer":{"Metadata":[{"type":"episode","guid":"plex://episode/a1","grandparentRatingKey":42}]}}""", "42")]
    public async Task FindEpisodesByGuidAsync_ParsesShowKeysStrictly(string json, string? expectedKey)
    {
        var handler = SnapshotHttpMessageHandler.Returning(json);
        await using var provider = CreateProvider(handler);

        var matches = await provider
            .GetRequiredService<IPlexClient>()
            .FindEpisodesByGuidAsync("2", "plex://episode/a1");

        if (expectedKey is null)
            Assert.Empty(matches);
        else
            Assert.Equal(expectedKey == "none" ? null : int.Parse(expectedKey, System.Globalization.CultureInfo.InvariantCulture),
                Assert.Single(matches).GrandparentRatingKey);
    }

    [Theory]
    [InlineData("2", "plex://show/5d9c")]
    [InlineData("2", "plex://episode/5d9c&type=1")]
    [InlineData("2", "tvdb://123")]
    [InlineData("2/../3", "plex://episode/5d9c")]
    [InlineData("", "plex://episode/5d9c")]
    public async Task FindEpisodesByGuidAsync_RefusesMalformedInputBeforeSending(string section, string guid)
    {
        var handler = SnapshotHttpMessageHandler.Returning("{}");
        await using var provider = CreateProvider(handler);

        await Assert.ThrowsAsync<ArgumentException>(() => provider
            .GetRequiredService<IPlexClient>()
            .FindEpisodesByGuidAsync(section, guid));

        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task GetMovieSectionKeysAsync_ReturnsOnlyMovieSections()
    {
        const string json = """
                            {
                              "MediaContainer": {
                                "size": 4,
                                "Directory": [
                                  { "key": "1", "type": "movie" },
                                  { "key": "2", "type": "show" },
                                  { "key": "5", "type": "movie" },
                                  { "key": "9", "type": "artist" }
                                ]
                              }
                            }
                            """;

        var handler = SnapshotHttpMessageHandler.Returning(json);
        await using var provider = CreateProvider(handler);

        var keys = await provider
            .GetRequiredService<IPlexClient>()
            .GetMovieSectionKeysAsync();

        Assert.Equal(["1", "5"], keys);
        IntegrationTestServices.AssertJsonGet(Assert.Single(handler.Requests),
            "https://plex.example/proxy/plex/library/sections");
    }

    [Theory]
    [InlineData("""{"MediaContainer":{"Directory":[{"key":"1","type":"movie"},{"key":"3"}]}}""")]
    [InlineData("""{"MediaContainer":{"size":2,"Directory":[{"key":"1","type":"movie"}]}}""")]
    [InlineData("""{"MediaContainer":{"Directory":[{"key":"../x","type":"movie"}]}}""")]
    public async Task GetMovieSectionKeysAsync_RejectsInvalidResponses(string json)
    {
        var handler = SnapshotHttpMessageHandler.Returning(json);
        await using var provider = CreateProvider(handler);

        await Assert.ThrowsAsync<InvalidOperationException>(() => provider
            .GetRequiredService<IPlexClient>()
            .GetMovieSectionKeysAsync());
    }

    [Fact]
    public async Task FindMoviesByGuidAsync_SendsTheFilterAndReadsTheRatingKey()
    {
        const string json = """
                            {
                              "MediaContainer": {
                                "size": 1,
                                "Metadata": [
                                  {
                                    "ratingKey": "777",
                                    "type": "movie",
                                    "guid": "plex://movie/5d776b59ad5437001f79c6f8",
                                    "title": "Synthetic movie"
                                  }
                                ]
                              }
                            }
                            """;

        var handler = SnapshotHttpMessageHandler.Returning(json);
        await using var provider = CreateProvider(handler);

        var matches = await provider
            .GetRequiredService<IPlexClient>()
            .FindMoviesByGuidAsync("1", "plex://movie/5d776b59ad5437001f79c6f8");

        var match = Assert.Single(matches);
        Assert.Equal("plex://movie/5d776b59ad5437001f79c6f8", match.Guid);
        Assert.Equal("movie", match.Type);
        Assert.Equal(777, match.RatingKey);

        var request = Assert.Single(handler.Requests);
        Assert.Equal("/proxy/plex/library/sections/1/all", request.Uri.AbsolutePath);
        var query = request.Query();
        Assert.Equal("1", query["type"]);
        Assert.Equal("plex://movie/5d776b59ad5437001f79c6f8", query["guid"]);
        Assert.Equal("2", query["X-Plex-Container-Size"]);
        Assert.Contains("guid=plex%3A%2F%2Fmovie%2F", request.Uri.Query, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("""{"MediaContainer":{"size":1}}""")]
    [InlineData("""{"MediaContainer":{"size":2,"Metadata":[{"type":"movie","guid":"plex://movie/a1","ratingKey":"7"}]}}""")]
    [InlineData("""{"MediaContainer":{}}""")]
    [InlineData("""null""")]
    public async Task FindMoviesByGuidAsync_RejectsAResultWithoutItsItems(string json)
    {
        var handler = SnapshotHttpMessageHandler.Returning(json);
        await using var provider = CreateProvider(handler);

        await Assert.ThrowsAsync<InvalidOperationException>(() => provider
            .GetRequiredService<IPlexClient>()
            .FindMoviesByGuidAsync("1", "plex://movie/a1"));
    }

    [Theory]
    [InlineData("""{"MediaContainer":{"size":0}}""", null)]
    [InlineData("""{"MediaContainer":{"Metadata":[{"type":"movie","guid":"plex://movie/a1","ratingKey":"x7"}]}}""", "none")]
    [InlineData("""{"MediaContainer":{"Metadata":[{"type":"movie","guid":"plex://movie/a1","ratingKey":42}]}}""", "42")]
    public async Task FindMoviesByGuidAsync_ParsesRatingKeysStrictly(string json, string? expectedKey)
    {
        var handler = SnapshotHttpMessageHandler.Returning(json);
        await using var provider = CreateProvider(handler);

        var matches = await provider
            .GetRequiredService<IPlexClient>()
            .FindMoviesByGuidAsync("1", "plex://movie/a1");

        if (expectedKey is null)
            Assert.Empty(matches);
        else
            Assert.Equal(expectedKey == "none" ? null : int.Parse(expectedKey, System.Globalization.CultureInfo.InvariantCulture),
                Assert.Single(matches).RatingKey);
    }

    [Theory]
    [InlineData("1", "plex://episode/5d9c")]
    [InlineData("1", "plex://movie/5d9c&type=4")]
    [InlineData("1", "tmdb://603")]
    [InlineData("1/../3", "plex://movie/5d9c")]
    [InlineData("", "plex://movie/5d9c")]
    public async Task FindMoviesByGuidAsync_RefusesMalformedInputBeforeSending(string section, string guid)
    {
        var handler = SnapshotHttpMessageHandler.Returning("{}");
        await using var provider = CreateProvider(handler);

        await Assert.ThrowsAsync<ArgumentException>(() => provider
            .GetRequiredService<IPlexClient>()
            .FindMoviesByGuidAsync(section, guid));

        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task GetShowGuidsAsync_ReturnsTheShowGuidAndItsExternalGuids()
    {
        const string json = """
                            {
                              "MediaContainer": {
                                "Metadata": [
                                  {
                                    "ratingKey": "777",
                                    "type": "show",
                                    "guid": "plex://show/5d9c0000000000000000bb01",
                                    "Guid": [
                                      { "id": "imdb://tt0000001" },
                                      { "id": "tmdb://201" },
                                      { "id": "tvdb://101" }
                                    ]
                                  }
                                ]
                              }
                            }
                            """;

        var handler = SnapshotHttpMessageHandler.Returning(json);
        await using var provider = CreateProvider(handler);

        var show = await provider
            .GetRequiredService<IPlexClient>()
            .GetShowGuidsAsync(777);

        Assert.Equal(777, show.RatingKey);
        Assert.Equal("show", show.Type);
        Assert.Equal(["plex://show/5d9c0000000000000000bb01", "imdb://tt0000001", "tmdb://201", "tvdb://101"],
            show.Guids);

        IntegrationTestServices.AssertJsonGet(Assert.Single(handler.Requests),
            "https://plex.example/proxy/plex/library/metadata/777?includeGuids=1");
    }

    [Theory]
    [InlineData("""{"MediaContainer":{}}""")]
    [InlineData("""{"MediaContainer":{"Metadata":[{"type":"show"}]}}""")]
    [InlineData("""{"MediaContainer":{"Metadata":[{"ratingKey":"1","type":"show"},{"ratingKey":"2","type":"show"}]}}""")]
    [InlineData("""not json""")]
    public async Task GetShowGuidsAsync_RejectsAnythingButOneItem(string json)
    {
        var handler = SnapshotHttpMessageHandler.Returning(json);
        await using var provider = CreateProvider(handler);

        await Assert.ThrowsAsync<InvalidOperationException>(() => provider
            .GetRequiredService<IPlexClient>()
            .GetShowGuidsAsync(777));
    }

    [Fact]
    public async Task LibraryRequestsFailWithTheStatusAndNoAddress()
    {
        var handler = SnapshotHttpMessageHandler.Returning(HttpStatusCode.NotFound);
        await using var provider = CreateProvider(handler);

        var exception = await Assert.ThrowsAsync<HttpRequestException>(() => provider
            .GetRequiredService<IPlexClient>()
            .GetShowGuidsAsync(777));

        Assert.Equal(HttpStatusCode.NotFound, exception.StatusCode);
        Assert.DoesNotContain("plex.example", exception.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("777", exception.Message, StringComparison.Ordinal);
    }

    private static ServiceProvider CreateProvider(SnapshotHttpMessageHandler handler) =>
        IntegrationTestServices.Build<IPlexClient>(handler,
            services => services.AddPlexClient(options =>
            {
                options.BaseUrl = "https://plex.example/proxy/plex";
                options.Token = "plex-token";
                options.ClientIdentifier = "cleanarr-tests";
                options.Product = "Cleanarr Tests";
                options.Version = "1.0.0";
            }));
}
