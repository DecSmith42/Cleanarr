namespace Cleanarr.Integrations.Tests;

public sealed class TmdbTelevisionTests
{
    [Fact]
    public async Task Television_UsesDistinctTypedEndpointsAndPreservesAllAggregateRoles()
    {
        var handler = new SnapshotHttpMessageHandler((request, _) =>
        {
            var json = request.Uri.AbsolutePath switch
            {
                "/proxy/tmdb/3/tv/42" => """
                                         {"id":42,"name":"Synthetic show","vote_average":7.5,"vote_count":30,
                                          "first_air_date":"2020-01-01","last_air_date":"","status":"Ended",
                                          "production_companies":[{"id":8,"name":"Synthetic company"}],
                                          "created_by":[{"id":2,"name":"Synthetic creator"}]}
                                         """,
                "/proxy/tmdb/3/tv/42/external_ids" => """{"id":42,"tvdb_id":123,"imdb_id":"tt1234567"}""",
                "/proxy/tmdb/3/tv/42/aggregate_credits" => """
                                                           {"id":42,
                                                            "cast":[{"id":3,"name":"Synthetic actor","order":0,
                                                              "roles":[{"character":"First role","episode_count":10},
                                                                       {"character":"Second role","episode_count":1}]}],
                                                            "crew":[{"id":4,"name":"Synthetic crew","department":"Writing",
                                                              "jobs":[{"job":"Writer","episode_count":2},{"job":"Director","episode_count":3}]}]}
                                                           """,
                "/proxy/tmdb/3/find/123" => """
                                            {"movie_results":[{"id":999,"title":"Unrelated movie"}],
                                             "tv_episode_results":[{"id":888}],"tv_season_results":[{"id":777}],
                                             "tv_results":[{"id":42,"name":"Synthetic show","first_air_date":"2020-01-01"}]}
                                            """,
                _ => throw new InvalidOperationException(request.Uri.AbsolutePath),
            };

            return Task.FromResult(Response(json));
        });

        await using var provider = CreateProvider(handler);
        var client = provider.GetRequiredService<ITmdbClient>();
        var details = await client.GetTvDetailsAsync(42);
        var ids = await client.GetTvExternalIdsAsync(42);
        var credits = await client.GetTvAggregateCreditsAsync(42);
        var result = Assert.Single(await client.FindTvByTvdbIdAsync(123));

        Assert.Equal(7.5m, details.VoteAverage);
        Assert.Equal(30, details.VoteCount);
        Assert.Equal(new DateOnly(2020, 1, 1), details.FirstAirDate);
        Assert.Null(details.LastAirDate);

        Assert.Equal(8,
            Assert.Single(details.ProductionCompanies)
                .Id);

        Assert.Equal(2,
            Assert.Single(details.CreatedBy)
                .Id);

        Assert.Equal(123, ids.TvdbId);
        Assert.Equal("tt1234567", ids.ImdbId);

        Assert.Equal(2,
            Assert.Single(credits.Cast)
                .Roles.Count);

        Assert.Equal(2,
            Assert.Single(credits.Crew)
                .Jobs.Count);

        Assert.Equal(42, result.Id);

        Assert.Equal("tvdb_id",
            handler
                .Requests[^1]
                .Query()["external_source"]);

        Assert.All(handler.Requests,
            request =>
            {
                Assert.Equal(HttpMethod.Get, request.Method);
                Assert.Equal("Bearer synthetic-token", request.Header("Authorization"));

                Assert.Equal("en-US",
                    request
                        .Query()["language"]);
            });
    }

    [Theory]
    [InlineData("""{"id":42,"name":"Show","created_by":[],"production_companies":[]}""", null, null)]
    [InlineData("""{"id":42,"name":"Show","created_by":[],"production_companies":[],"vote_average":0,"vote_count":0}""",
        0,
        0)]
    public async Task Details_DistinguishUnknownRatingsFromZero(string json, int? expectedRating, int? expectedVotes)
    {
        await using var provider = CreateProvider(SnapshotHttpMessageHandler.Returning(json));

        var details = await provider
            .GetRequiredService<ITmdbClient>()
            .GetTvDetailsAsync(42);

        Assert.Equal(expectedRating, details.VoteAverage);
        Assert.Equal(expectedVotes, details.VoteCount);
    }

    [Theory]
    [InlineData("details", """{"id":43,"name":"Show","created_by":[],"production_companies":[]}""")]
    [InlineData("details", """{"id":42,"name":"Show","production_companies":[]}""")]
    [InlineData("details", """{"id":42,"name":"Show","created_by":[],"production_companies":null}""")]
    [InlineData("details", """{"id":42,"name":"Show","created_by":[],"production_companies":[],"vote_average":11}""")]
    [InlineData("details", """{"id":42,"name":"Show","created_by":[],"production_companies":[],"vote_count":-1}""")]
    [InlineData("details",
        """{"id":42,"name":"Show","created_by":[{"id":0,"name":"Person"}],"production_companies":[]}""")]
    [InlineData("external", """{"id":43,"tvdb_id":123,"imdb_id":null}""")]
    [InlineData("external", """{"id":42,"imdb_id":null}""")]
    [InlineData("external", """{"id":42,"tvdb_id":-1,"imdb_id":null}""")]
    [InlineData("external", """{"id":42,"tvdb_id":123,"imdb_id":"not-an-imdb-id"}""")]
    [InlineData("credits", """{"id":42,"cast":[]}""")]
    [InlineData("credits", """{"id":43,"cast":[],"crew":[]}""")]
    [InlineData("credits", """{"id":42,"cast":null,"crew":[]}""")]
    [InlineData("credits", """{"id":42,"cast":[{"id":3,"name":"Person"}],"crew":[]}""")]
    [InlineData("credits", """{"id":42,"cast":[],"crew":[{"id":4,"name":"Person","jobs":[{}]}]}""")]
    [InlineData("credits", """{"id":42,"cast":[],"crew":[{"id":4,"name":"Person","jobs":[]}]}""")]
    [InlineData("find", """{"movie_results":[]}""")]
    [InlineData("find", """{"tv_results":null}""")]
    [InlineData("find", """{"tv_results":[{"id":42,"name":"Show"},{"id":42,"name":"Show"}]}""")]
    [InlineData("find", """{"tv_results":[{"id":0,"name":"Show"}]}""")]
    public async Task Television_RejectsIncompleteOrMismatchedResponses(string operation, string json)
    {
        await using var provider = CreateProvider(SnapshotHttpMessageHandler.Returning(json));

        await Assert.ThrowsAsync<InvalidDataException>(() =>
            Invoke(provider.GetRequiredService<ITmdbClient>(), operation));
    }

    [Fact]
    public async Task ExternalIds_PreserveExplicitMissingStableIdentifiers()
    {
        await using var provider = CreateProvider(
            SnapshotHttpMessageHandler.Returning("""{"id":42,"tvdb_id":null,"imdb_id":null}"""));

        var ids = await provider
            .GetRequiredService<ITmdbClient>()
            .GetTvExternalIdsAsync(42);

        Assert.Null(ids.TvdbId);
        Assert.Null(ids.ImdbId);
    }

    [Fact]
    public async Task Find_ReturnsAllTvMatchesSoCallerCanRejectAmbiguity()
    {
        await using var provider = CreateProvider(SnapshotHttpMessageHandler.Returning(
            """{"tv_results":[{"id":42,"name":"First"},{"id":43,"name":"Second"}],"movie_results":[{"id":44}]}"""));

        var matches = await provider
            .GetRequiredService<ITmdbClient>()
            .FindTvByTvdbIdAsync(123);

        Assert.Equal(new[] { 42, 43 }, matches.Select(static match => match.Id));
    }

    [Theory]
    [InlineData("details")]
    [InlineData("external")]
    [InlineData("credits")]
    [InlineData("find")]
    public async Task Television_PropagatesCallerCancellation(string operation)
    {
        await using var provider = CreateProvider(SnapshotHttpMessageHandler.WaitingForCancellation());
        using var cancellation = new CancellationTokenSource();
        var task = Invoke(provider.GetRequiredService<ITmdbClient>(), operation, cancellation.Token);
        cancellation.Cancel();
        var exception = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => task);
        Assert.Equal(cancellation.Token, exception.CancellationToken);
    }

    [Fact]
    public async Task Television_RejectsNonpositiveIdsWithoutSendingRequests()
    {
        var handler = SnapshotHttpMessageHandler.Returning("{}");
        await using var provider = CreateProvider(handler);
        var client = provider.GetRequiredService<ITmdbClient>();
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => client.GetTvDetailsAsync(0));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => client.GetTvExternalIdsAsync(-1));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => client.GetTvAggregateCreditsAsync(0));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => client.FindTvByTvdbIdAsync(-1));
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task Television_RetainsRateLimitFailureTypeAndRetryMetadata()
    {
        var handler = new SnapshotHttpMessageHandler((_, _) =>
        {
            var response = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
            response.Headers.RetryAfter = new(TimeSpan.FromSeconds(10));

            return Task.FromResult(response);
        });

        await using var provider = CreateProvider(handler);

        var exception = await Assert.ThrowsAsync<TmdbRateLimitExceededException>(() => provider
            .GetRequiredService<ITmdbClient>()
            .GetTvDetailsAsync(42));

        Assert.Equal(TimeSpan.FromSeconds(10), exception.RetryAfter);
        Assert.Single(handler.Requests);
    }

    [Theory]
    [InlineData("transport")]
    [InlineData("timeout")]
    [InlineData("json")]
    public async Task Television_SanitizesFailuresWithApiKeyAuthentication(string mode)
    {
        const string secret = "synthetic-secret";

        var handler = mode switch
        {
            "transport" => SnapshotHttpMessageHandler.Throwing(new($"https://host?api_key={secret}")),
            "timeout" => new((_, _) =>
                Task.FromException<HttpResponseMessage>(new TaskCanceledException($"https://host?api_key={secret}"))),
            _ => SnapshotHttpMessageHandler.Returning($$"""{"id":"{{secret}}"}"""),
        };

        await using var provider = IntegrationTestServices.Build<ITmdbClient>(handler,
            services => services.AddTmdbClient(options =>
            {
                options.BaseUrl = "https://tmdb.example/proxy/tmdb";
                options.ApiKey = secret;
            }));

        var exception = await Assert.ThrowsAnyAsync<Exception>(() => provider
            .GetRequiredService<ITmdbClient>()
            .GetTvDetailsAsync(42));

        Assert.DoesNotContain(secret, exception.ToString());
        Assert.DoesNotContain(Uri.EscapeDataString(secret), exception.ToString());

        Assert.Equal(secret,
            Assert
                .Single(handler.Requests)
                .Query()["api_key"]);
    }

    private static Task Invoke(ITmdbClient client, string operation, CancellationToken cancellationToken = default) =>
        operation switch
        {
            "details" => client.GetTvDetailsAsync(42, cancellationToken),
            "external" => client.GetTvExternalIdsAsync(42, cancellationToken),
            "credits" => client.GetTvAggregateCreditsAsync(42, cancellationToken),
            _ => client.FindTvByTvdbIdAsync(123, cancellationToken),
        };

    private static HttpResponseMessage Response(string json) =>
        new(HttpStatusCode.OK)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json"),
        };

    private static ServiceProvider CreateProvider(SnapshotHttpMessageHandler handler) =>
        IntegrationTestServices.Build<ITmdbClient>(handler,
            services => services.AddTmdbClient(options =>
            {
                options.BaseUrl = "https://tmdb.example/proxy/tmdb/3";
                options.AccessToken = "synthetic-token";
                options.Language = "en-US";
                options.MaxRateLimitRetries = 0;
            }));
}
