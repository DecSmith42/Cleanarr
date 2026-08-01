namespace Cleanarr.Integrations.Tests;

public sealed class TmdbClientTests
{
    private const string AccessToken = "tmdb-read-access-token";

    [Fact]
    public async Task SearchMoviesAsync_DeserializesAndSendsExpectedRequest()
    {
        const string json = """
                            {
                              "page": 1,
                              "results": [
                                {
                                  "id": 603692,
                                  "title": "Test Movie",
                                  "original_title": "Test Movie",
                                  "release_date": "2023-05-01",
                                  "popularity": 123.4,
                                  "vote_average": 7.8,
                                  "vote_count": 4200,
                                  "adult": false,
                                  "overview": "A fictional test overview."
                                }
                              ],
                              "total_pages": 1,
                              "total_results": 1
                            }
                            """;

        var handler = SnapshotHttpMessageHandler.Returning(json);
        await using var provider = CreateProvider(handler);

        var result = await provider
            .GetRequiredService<ITmdbClient>()
            .SearchMoviesAsync("Test Movie", 2);

        Assert.Equal(1, result.Page);
        var movie = Assert.Single(result.Results);
        Assert.Equal(603692, movie.Id);
        Assert.Equal("Test Movie", movie.Title);
        Assert.Equal(new DateOnly(2023, 5, 1), movie.ReleaseDate);
        Assert.Equal(4200, movie.VoteCount);

        var request = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Get, request.Method);
        Assert.Equal("https://tmdb.example/proxy/tmdb/search/movie", request.Uri.GetLeftPart(UriPartial.Path));
        Assert.Equal($"Bearer {AccessToken}", request.Header("Authorization"));

        var query = request.Query();
        Assert.Equal("Test Movie", query["query"]);
        Assert.Equal("2", query["page"]);
        Assert.Equal("false", query["include_adult"]);
        Assert.Equal("en-US", query["language"]);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task SearchMoviesAsync_RejectsBlankQuery(string query)
    {
        var handler = SnapshotHttpMessageHandler.Returning(HttpStatusCode.OK);
        await using var provider = CreateProvider(handler);

        await Assert.ThrowsAsync<ArgumentException>(() => provider
            .GetRequiredService<ITmdbClient>()
            .SearchMoviesAsync(query));

        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task SearchMoviesAsync_RejectsNonPositivePage()
    {
        var handler = SnapshotHttpMessageHandler.Returning(HttpStatusCode.OK);
        await using var provider = CreateProvider(handler);

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => provider
            .GetRequiredService<ITmdbClient>()
            .SearchMoviesAsync("Test Movie", 0));

        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task GetMovieDetailsAsync_DeserializesAndSendsExpectedRequest()
    {
        const string json = """
                            {
                              "id": 603692,
                              "imdb_id": "tt0000001",
                              "title": "Test Movie",
                              "original_title": "Test Movie",
                              "overview": "A fictional test overview.",
                              "status": "Released",
                              "release_date": "2023-05-01",
                              "runtime": 118,
                              "popularity": 123.4,
                              "vote_average": 7.8,
                              "vote_count": 4200,
                              "adult": false,
                              "production_companies": [
                                { "id": 174, "name": "Test Studio", "origin_country": "US" }
                              ]
                            }
                            """;

        var handler = SnapshotHttpMessageHandler.Returning(json);
        await using var provider = CreateProvider(handler);

        var details = await provider
            .GetRequiredService<ITmdbClient>()
            .GetMovieDetailsAsync(603692);

        Assert.Equal(603692, details.Id);
        Assert.Equal("tt0000001", details.ImdbId);
        Assert.Equal("Test Movie", details.Title);
        Assert.Equal(new DateOnly(2023, 5, 1), details.ReleaseDate);
        Assert.Equal(118, details.Runtime);
        var company = Assert.Single(details.ProductionCompanies);
        Assert.Equal(174, company.Id);
        Assert.Equal("Test Studio", company.Name);

        var request = Assert.Single(handler.Requests);
        Assert.Equal("https://tmdb.example/proxy/tmdb/movie/603692", request.Uri.GetLeftPart(UriPartial.Path));
        Assert.Equal($"Bearer {AccessToken}", request.Header("Authorization"));
    }

    [Fact]
    public async Task GetMovieDetailsAsync_TreatsEmptyReleaseDateAsNull()
    {
        const string json = """
                            {
                              "id": 603692,
                              "title": "Test Movie",
                              "release_date": "",
                              "production_companies": []
                            }
                            """;

        var handler = SnapshotHttpMessageHandler.Returning(json);
        await using var provider = CreateProvider(handler);

        var details = await provider
            .GetRequiredService<ITmdbClient>()
            .GetMovieDetailsAsync(603692);

        Assert.Null(details.ReleaseDate);
    }

    [Fact]
    public async Task GetMovieDetailsAsync_RejectsNonPositiveId()
    {
        var handler = SnapshotHttpMessageHandler.Returning(HttpStatusCode.OK);
        await using var provider = CreateProvider(handler);

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => provider
            .GetRequiredService<ITmdbClient>()
            .GetMovieDetailsAsync(0));

        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task GetMovieDetailsAsync_ThrowsForNonSuccess()
    {
        var handler = SnapshotHttpMessageHandler.Returning(HttpStatusCode.NotFound);
        await using var provider = CreateProvider(handler);

        var exception = await Assert.ThrowsAsync<HttpRequestException>(() => provider
            .GetRequiredService<ITmdbClient>()
            .GetMovieDetailsAsync(603692));

        Assert.Equal(HttpStatusCode.NotFound, exception.StatusCode);
    }

    [Fact]
    public async Task GetMovieDetailsAsync_ThrowsForMalformedJson()
    {
        var handler = SnapshotHttpMessageHandler.Returning("""{"id":""");
        await using var provider = CreateProvider(handler);

        await Assert.ThrowsAsync<JsonException>(() => provider
            .GetRequiredService<ITmdbClient>()
            .GetMovieDetailsAsync(603692));
    }

    [Fact]
    public async Task GetMovieDetailsAsync_ThrowsForIncompleteJson()
    {
        const string json = """{"id": 603692, "title": " "}""";

        var handler = SnapshotHttpMessageHandler.Returning(json);
        await using var provider = CreateProvider(handler);

        await Assert.ThrowsAsync<InvalidDataException>(() => provider
            .GetRequiredService<ITmdbClient>()
            .GetMovieDetailsAsync(603692));
    }

    [Fact]
    public async Task GetMovieDetailsAsync_PropagatesCancellation()
    {
        var handler = SnapshotHttpMessageHandler.WaitingForCancellation();
        await using var provider = CreateProvider(handler);
        using var cancellation = new CancellationTokenSource();

        var task = provider
            .GetRequiredService<ITmdbClient>()
            .GetMovieDetailsAsync(603692, cancellation.Token);

        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => task);

        Assert.True(Assert.Single(handler.Requests)
            .CancellationToken.IsCancellationRequested);
    }

    [Fact]
    public async Task GetMovieCreditsAsync_DeserializesAndSendsExpectedRequest()
    {
        const string json = """
                            {
                              "id": 603692,
                              "cast": [
                                { "id": 6384, "name": "Test Actor", "character": "Lead", "order": 0 }
                              ],
                              "crew": [
                                { "id": 1892, "name": "Test Director", "department": "Directing", "job": "Director" }
                              ]
                            }
                            """;

        var handler = SnapshotHttpMessageHandler.Returning(json);
        await using var provider = CreateProvider(handler);

        var credits = await provider
            .GetRequiredService<ITmdbClient>()
            .GetMovieCreditsAsync(603692);

        Assert.Equal(603692, credits.Id);
        var cast = Assert.Single(credits.Cast);
        Assert.Equal(6384, cast.Id);
        Assert.Equal("Lead", cast.Character);
        var crew = Assert.Single(credits.Crew);
        Assert.Equal(1892, crew.Id);
        Assert.Equal("Director", crew.Job);

        var request = Assert.Single(handler.Requests);
        Assert.Equal("https://tmdb.example/proxy/tmdb/movie/603692/credits", request.Uri.GetLeftPart(UriPartial.Path));
    }

    [Fact]
    public async Task GetMovieCreditsAsync_RejectsNonPositiveId()
    {
        var handler = SnapshotHttpMessageHandler.Returning(HttpStatusCode.OK);
        await using var provider = CreateProvider(handler);

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => provider
            .GetRequiredService<ITmdbClient>()
            .GetMovieCreditsAsync(-1));

        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task GetProductionCompanyAsync_DeserializesAndSendsExpectedRequest()
    {
        const string json = """
                            {
                              "id": 174,
                              "name": "Test Studio",
                              "description": "A fictional test studio.",
                              "origin_country": "US"
                            }
                            """;

        var handler = SnapshotHttpMessageHandler.Returning(json);
        await using var provider = CreateProvider(handler);

        var company = await provider
            .GetRequiredService<ITmdbClient>()
            .GetProductionCompanyAsync(174);

        Assert.Equal(174, company.Id);
        Assert.Equal("Test Studio", company.Name);
        Assert.Equal("US", company.OriginCountry);

        var request = Assert.Single(handler.Requests);
        Assert.Equal("https://tmdb.example/proxy/tmdb/company/174", request.Uri.GetLeftPart(UriPartial.Path));
    }

    [Fact]
    public async Task GetProductionCompanyAsync_RejectsNonPositiveId()
    {
        var handler = SnapshotHttpMessageHandler.Returning(HttpStatusCode.OK);
        await using var provider = CreateProvider(handler);

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => provider
            .GetRequiredService<ITmdbClient>()
            .GetProductionCompanyAsync(0));

        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task GetMovieDetailsAsync_RetriesRateLimitedRequestAndSucceeds()
    {
        const string json = """{"id": 603692, "title": "Test Movie"}""";
        var attempt = 0;

        var handler = new SnapshotHttpMessageHandler((_, _) =>
        {
            attempt++;

            if (attempt == 1)
            {
                var rateLimited = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
                rateLimited.Headers.RetryAfter = new(TimeSpan.FromMilliseconds(1));

                return Task.FromResult(rateLimited);
            }

            var success = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json"),
            };

            return Task.FromResult(success);
        });

        await using var provider = CreateProvider(handler, options => options.MaxRateLimitRetries = 2);

        var details = await provider
            .GetRequiredService<ITmdbClient>()
            .GetMovieDetailsAsync(603692);

        Assert.Equal(603692, details.Id);
        Assert.Equal(2, handler.Requests.Count);
    }

    [Fact]
    public async Task GetMovieDetailsAsync_ThrowsRateLimitExceededWhenRetryBudgetIsExhausted()
    {
        var handler = new SnapshotHttpMessageHandler((_, _) =>
        {
            var rateLimited = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
            rateLimited.Headers.RetryAfter = new(TimeSpan.FromMilliseconds(1));

            return Task.FromResult(rateLimited);
        });

        await using var provider = CreateProvider(handler, options => options.MaxRateLimitRetries = 1);

        var exception = await Assert.ThrowsAsync<TmdbRateLimitExceededException>(() => provider
            .GetRequiredService<ITmdbClient>()
            .GetMovieDetailsAsync(603692));

        Assert.Equal(HttpStatusCode.TooManyRequests, exception.StatusCode);
        Assert.NotNull(exception.RetryAfter);
        Assert.Equal(2, handler.Requests.Count);
    }

    [Fact]
    public void RegistrationResolvesTmdbClientWithValidOptions()
    {
        var services = new ServiceCollection();

        services.AddTmdbClient(options =>
        {
            options.BaseUrl = "https://tmdb.example";
            options.AccessToken = AccessToken;
        });

        using var provider = services.BuildServiceProvider(true);

        Assert.IsType<TmdbClient>(provider.GetRequiredService<ITmdbClient>());
    }

    [Fact]
    public async Task ApiKeyAuthentication_AddsApiKeyToQueryWithoutBearerHeader()
    {
        const string json = """{"id": 603692, "title": "Test Movie"}""";
        var handler = SnapshotHttpMessageHandler.Returning(json);

        await using var provider = CreateProvider(handler,
            options =>
            {
                options.AccessToken = string.Empty;
                options.ApiKey = "tmdb-v3-api-key";
            });

        await provider
            .GetRequiredService<ITmdbClient>()
            .GetMovieDetailsAsync(603692);

        var request = Assert.Single(handler.Requests);
        Assert.DoesNotContain("Authorization", request.Headers.Keys);

        Assert.Equal("tmdb-v3-api-key",
            request
                .Query()["api_key"]);
    }

    [Fact]
    public void RegistrationRejectsInvalidBaseUrl()
    {
        var services = new ServiceCollection();

        services.AddTmdbClient(options =>
        {
            options.BaseUrl = "relative/url";
            options.AccessToken = AccessToken;
        });

        using var provider = services.BuildServiceProvider(true);

        Assert.Throws<OptionsValidationException>(provider.GetRequiredService<ITmdbClient>);
    }

    [Theory]
    [InlineData(" ")]
    [InlineData("token\r\ninjected")]
    public void RegistrationRejectsInvalidAccessToken(string accessToken)
    {
        var services = new ServiceCollection();

        services.AddTmdbClient(options =>
        {
            options.BaseUrl = "https://tmdb.example";
            options.AccessToken = accessToken;
        });

        using var provider = services.BuildServiceProvider(true);

        Assert.Throws<OptionsValidationException>(provider.GetRequiredService<ITmdbClient>);
    }

    [Fact]
    public void RegistrationRejectsMultipleCredentials()
    {
        var services = new ServiceCollection();

        services.AddTmdbClient(options =>
        {
            options.BaseUrl = "https://tmdb.example";
            options.AccessToken = AccessToken;
            options.ApiKey = "tmdb-v3-api-key";
        });

        using var provider = services.BuildServiceProvider(true);

        Assert.Throws<OptionsValidationException>(provider.GetRequiredService<ITmdbClient>);
    }

    [Fact]
    public void RegistrationRejectsNegativeRateLimitRetries()
    {
        var services = new ServiceCollection();

        services.AddTmdbClient(options =>
        {
            options.BaseUrl = "https://tmdb.example";
            options.AccessToken = AccessToken;
            options.MaxRateLimitRetries = -1;
        });

        using var provider = services.BuildServiceProvider(true);

        Assert.Throws<OptionsValidationException>(provider.GetRequiredService<ITmdbClient>);
    }

    private static ServiceProvider CreateProvider(
        SnapshotHttpMessageHandler handler,
        Action<TmdbOptions>? configure = null) =>
        IntegrationTestServices.Build<ITmdbClient>(handler,
            services => services.AddTmdbClient(options =>
            {
                options.BaseUrl = "https://tmdb.example/proxy/tmdb";
                options.AccessToken = AccessToken;
                configure?.Invoke(options);
            }));
}
