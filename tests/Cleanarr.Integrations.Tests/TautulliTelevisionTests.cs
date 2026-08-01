namespace Cleanarr.Integrations.Tests;

public sealed class TautulliTelevisionTests
{
    private static readonly DateTimeOffset Since = DateTimeOffset.Parse("2024-01-01T12:00:00Z");

    [Fact]
    public async Task EpisodeHistory_UsesFilteredPagingUngroupedEpisodesAndUtcWindow()
    {
        var pages = new Queue<string>([
            Page(100, 4, Row(4, Since.AddSeconds(1)), Row(3, Since)),
            Page(100, 4, Row(2, Since.AddSeconds(-1)), Row(1, Since.AddDays(-1))),
        ]);

        var handler = new SnapshotHttpMessageHandler((_, _) => Task.FromResult(Response(pages.Dequeue())));
        await using var provider = CreateProvider(handler);

        var records = await provider
            .GetRequiredService<ITautulliClient>()
            .GetEpisodeHistoryAsync(Since);

        Assert.Equal(new long[] { 4, 3 }, records.Select(static row => row.RowId));
        Assert.Equal(17, records[0].GrandparentRatingKey);
        Assert.Equal("Synthetic show", records[0].GrandparentTitle);
        Assert.Equal("com.plexapp.agents.thetvdb://123/1/1?lang=en", records[0].Guid);
        Assert.Equal(2, handler.Requests.Count);
        Assert.Empty(pages);

        Assert.Equal("0",
            handler
                .Requests[0]
                .Query()["start"]);

        Assert.Equal("2",
            handler
                .Requests[1]
                .Query()["start"]);

        Assert.All(handler.Requests,
            request =>
            {
                Assert.Equal(HttpMethod.Get, request.Method);

                Assert.Equal("https://tautulli.example/proxy/tautulli/api/v2",
                    request.Uri.GetLeftPart(UriPartial.Path));

                var query = request.Query();
                Assert.Equal("episode", query["media_type"]);
                Assert.Equal("0", query["grouping"]);
                Assert.Equal("0", query["include_activity"]);
                Assert.Equal("get_history", query["cmd"]);
                Assert.Equal("2023-12-31", query["after"]);
                Assert.Equal("synthetic + secret", query["apikey"]);
            });
    }

    [Fact]
    public async Task EpisodeHistory_DeduplicatesStableRowsAndRetainsUnknownAncestryAndViewer()
    {
        var row =
            $$"""{"row_id":"1","date":"{{Since.ToUnixTimeSeconds()}}","media_type":"episode","user_id":"","grandparent_rating_key":""}""";

        await using var provider = CreateProvider(SnapshotHttpMessageHandler.Returning(Page(1, 1, row, row)));

        var result = Assert.Single(await provider
            .GetRequiredService<ITautulliClient>()
            .GetEpisodeHistoryAsync(Since));

        Assert.Equal(1, result.RowId);
        Assert.Null(result.UserId);
        Assert.Null(result.GrandparentRatingKey);
        Assert.Null(result.Started);
    }

    [Fact]
    public async Task EpisodeHistory_EmptyFilteredResultIsKnownEmptyDespiteOtherMediaHistory()
    {
        var handler = SnapshotHttpMessageHandler.Returning(Page(123, 0));
        await using var provider = CreateProvider(handler);

        Assert.Empty(await provider
            .GetRequiredService<ITautulliClient>()
            .GetEpisodeHistoryAsync(Since));

        Assert.Single(handler.Requests);
    }

    [Theory]
    [InlineData("""{"recordsTotal":0,"data":[]}""")]
    [InlineData("""{"recordsTotal":10,"recordsFiltered":1,"data":[]}""")]
    [InlineData("""{"recordsTotal":0,"recordsFiltered":1,"data":[]}""")]
    [InlineData("""{"recordsTotal":1,"recordsFiltered":1,"data":null}""")]
    [InlineData("""{"recordsTotal":1,"recordsFiltered":1,"data":[{"date":1704110400,"media_type":"episode"}]}""")]
    [InlineData("""{"recordsTotal":1,"recordsFiltered":1,"data":[{"row_id":1,"media_type":"episode"}]}""")]
    [InlineData(
        """{"recordsTotal":1,"recordsFiltered":1,"data":[{"row_id":1,"date":1704110400,"media_type":"movie"}]}""")]
    [InlineData(
        """{"recordsTotal":1,"recordsFiltered":1,"data":[{"row_id":1,"date":999999999999,"media_type":"episode"}]}""")]
    [InlineData(
        """{"recordsTotal":1,"recordsFiltered":1,"data":[{"row_id":1,"date":1704110400,"started":50,"stopped":1,"media_type":"episode"}]}""")]
    public async Task EpisodeHistory_RejectsIncompleteOrMalformedResponses(string data)
    {
        await using var provider = CreateProvider(SnapshotHttpMessageHandler.Returning(Envelope(data)));

        await Assert.ThrowsAsync<InvalidDataException>(() => provider
            .GetRequiredService<ITautulliClient>()
            .GetEpisodeHistoryAsync(Since));
    }

    [Theory]
    [InlineData("truncated")]
    [InlineData("duplicate")]
    [InlineData("filtered-changed")]
    [InlineData("total-changed")]
    [InlineData("conflict")]
    [InlineData("unordered")]
    public async Task EpisodeHistory_RejectsUnstablePagination(string mode)
    {
        var first = Page(9, 2, Row(2, Since.AddSeconds(2)));

        var second = mode switch
        {
            "truncated" => Page(9, 2),
            "duplicate" => first,
            "filtered-changed" => Page(9, 3, Row(1, Since)),
            "total-changed" => Page(10, 2, Row(1, Since)),
            "conflict" => Page(9, 2, Row(2, Since)),
            _ => Page(9, 2, Row(1, Since.AddSeconds(3))),
        };

        var count = 0;

        var handler = new SnapshotHttpMessageHandler((_, _) => Task.FromResult(Response(++count == 1
            ? first
            : second)));

        await using var provider = CreateProvider(handler);

        await Assert.ThrowsAsync<InvalidDataException>(() => provider
            .GetRequiredService<ITautulliClient>()
            .GetEpisodeHistoryAsync(Since));

        Assert.Equal(2, count);
    }

    [Fact]
    public async Task ShowMetadata_UsesShowKeyAndKeepsStableGuidsSeparateFromEpisodes()
    {
        const string metadata = """
                                {"rating_key":"17","media_type":"show","title":"Synthetic show","year":"",
                                 "guid":"plex://show/synthetic","guids":["tvdb://123","tmdb://456","imdb://tt1234567"]}
                                """;

        var handler = SnapshotHttpMessageHandler.Returning(Envelope(metadata));
        await using var provider = CreateProvider(handler);

        var show = await provider
            .GetRequiredService<ITautulliClient>()
            .GetShowMetadataAsync(17);

        Assert.Equal(17, show.RatingKey);
        Assert.Null(show.Year);
        Assert.Equal(3, show.Guids.Count);

        Assert.Equal("17",
            Assert
                .Single(handler.Requests)
                .Query()["rating_key"]);
    }

    [Theory]
    [InlineData("""{"rating_key":"18","media_type":"show"}""")]
    [InlineData("""{"rating_key":"17","media_type":"episode"}""")]
    [InlineData("""{"rating_key":"17","media_type":"movie"}""")]
    [InlineData("""{"rating_key":"17","media_type":"show","guids":null}""")]
    [InlineData("null")]
    public async Task ShowMetadata_RejectsMismatchedOrIncompleteItems(string metadata)
    {
        await using var provider = CreateProvider(SnapshotHttpMessageHandler.Returning(Envelope(metadata)));

        await Assert.ThrowsAsync<InvalidDataException>(() => provider
            .GetRequiredService<ITautulliClient>()
            .GetShowMetadataAsync(17));
    }

    [Fact]
    public async Task Television_ValidatesArgumentsWithoutSendingRequests()
    {
        var handler = SnapshotHttpMessageHandler.Returning(Envelope("{}"));
        await using var provider = CreateProvider(handler);
        var client = provider.GetRequiredService<ITautulliClient>();

        await Assert.ThrowsAsync<ArgumentException>(() =>
            client.GetEpisodeHistoryAsync(Since.ToOffset(TimeSpan.FromHours(1))));

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
            client.GetEpisodeHistoryAsync(DateTimeOffset.UtcNow.AddDays(1)));

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => client.GetShowMetadataAsync(0));
        Assert.Empty(handler.Requests);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Television_PreservesCallerCancellation(bool history)
    {
        var handler = SnapshotHttpMessageHandler.WaitingForCancellation();
        await using var provider = CreateProvider(handler);
        using var cancellation = new CancellationTokenSource();
        var client = provider.GetRequiredService<ITautulliClient>();

        Task task = history
            ? client.GetEpisodeHistoryAsync(Since, cancellation.Token)
            : client.GetShowMetadataAsync(17, cancellation.Token);

        cancellation.Cancel();
        var exception = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => task);
        Assert.Equal(cancellation.Token, exception.CancellationToken);
    }

    [Theory]
    [InlineData("transport")]
    [InlineData("timeout")]
    [InlineData("json")]
    [InlineData("envelope")]
    public async Task Television_DoesNotExposeCredentialsFromFailures(string mode)
    {
        const string secret = "synthetic + secret";

        var handler = mode switch
        {
            "transport" => SnapshotHttpMessageHandler.Throwing(new($"https://host?apikey={secret}")),
            "timeout" => new((_, _) =>
                Task.FromException<HttpResponseMessage>(new TaskCanceledException($"https://host?apikey={secret}"))),
            "json" => SnapshotHttpMessageHandler.Returning(
                Envelope($$"""{"rating_key":"{{secret}}","media_type":"show"}""")),
            _ => SnapshotHttpMessageHandler.Returning(
                $$$"""{"response":{"result":"error","message":"{{{secret}}}"}}"""),
        };

        await using var provider = CreateProvider(handler);

        var exception = await Assert.ThrowsAnyAsync<Exception>(() => provider
            .GetRequiredService<ITautulliClient>()
            .GetShowMetadataAsync(17));

        Assert.DoesNotContain(secret, exception.ToString());
        Assert.DoesNotContain(Uri.EscapeDataString(secret), exception.ToString());
    }

    private static string Row(long id, DateTimeOffset date) =>
        $$"""{"row_id":{{id}},"date":{{date.ToUnixTimeSeconds()}},"media_type":"episode","user_id":2,"rating_key":77,"grandparent_rating_key":17,"grandparent_title":"Synthetic show","guid":"com.plexapp.agents.thetvdb://123/1/1?lang=en"}""";

    private static string Page(int total, int filtered, params string[] rows) =>
        Envelope($$"""{"recordsTotal":{{total}},"recordsFiltered":{{filtered}},"data":[{{string.Join(",", rows)}}]}""");

    private static string Envelope(string data) =>
        $$$"""{"response":{"result":"success","data":{{{data}}}}}""";

    private static HttpResponseMessage Response(string json) =>
        new(HttpStatusCode.OK)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json"),
        };

    private static ServiceProvider CreateProvider(SnapshotHttpMessageHandler handler) =>
        IntegrationTestServices.Build<ITautulliClient>(handler,
            services => services.AddTautulliClient(options =>
            {
                options.BaseUrl = "https://tautulli.example/proxy/tautulli";
                options.ApiKey = "synthetic + secret";
            }));
}
