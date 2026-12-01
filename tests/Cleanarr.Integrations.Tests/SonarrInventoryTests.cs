namespace Cleanarr.Integrations.Tests;

public sealed class SonarrInventoryTests
{
    [Fact]
    public async Task Inventory_PreservesWholeSeriesScopeAndNullableFields()
    {
        var handler = new SnapshotHttpMessageHandler((request, _) =>
        {
            var json = request
                    .Uri
                    .AbsolutePath
                    .Split('/')[^1] switch
                {
                    "series" => """
                                [{"id":7,"tvdbId":123,"title":"Synthetic show","status":"ended","tags":[4],
                                  "monitored":false,"added":"2020-01-01T00:00:00Z",
                                  "statistics":{"episodeFileCount":1,"totalEpisodeCount":3,"sizeOnDisk":400}}]
                                """,
                    "episode" => """
                                 [{"id":1,"seriesId":7,"seasonNumber":0,"episodeNumber":1,"episodeFileId":9,
                                   "hasFile":true,"monitored":false,"airDateUtc":"2021-02-03T04:00:00Z"},
                                  {"id":2,"seriesId":7,"seasonNumber":1,"episodeNumber":1,"episodeFileId":9,"hasFile":true},
                                  {"id":3,"seriesId":7,"seasonNumber":1,"episodeNumber":2,"hasFile":false,"episodeFileId":0}]
                                 """,
                    "episodefile" => """
                                     [{"id":9,"seriesId":7,"size":400,"dateAdded":"2021-03-01T00:00:00Z"},
                                      {"id":9,"seriesId":7,"size":400,"dateAdded":"2021-03-01T00:00:00Z"}]
                                     """,
                    _ => throw new InvalidOperationException(),
                };

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json"),
            });
        });

        await using var provider = CreateProvider(handler);
        var client = provider.GetRequiredService<ISonarrClient>();
        var series = Assert.Single(await client.GetSeriesAsync());
        var episodes = await client.GetEpisodesAsync(7);
        var file = Assert.Single(await client.GetEpisodeFilesAsync(7));

        Assert.Equal(123, series.TvdbId);
        Assert.Null(series.TmdbId);
        Assert.Null(series.Year);
        Assert.Equal(1, series.Statistics?.EpisodeFileCount);
        Assert.False(series.Monitored);
        Assert.Equal(3, episodes.Count);
        Assert.Equal(0, episodes[0].SeasonNumber);
        Assert.False(episodes[0].Monitored);
        Assert.Null(episodes[1].AirDateUtc);
        Assert.Equal(400, file.Size);
        Assert.Equal(DateTimeOffset.Parse("2021-03-01T00:00:00Z"), file.DateAdded);

        // Absent paths parse as null: a storage allocation finding later, never an incomplete inventory.
        Assert.Null(series.Path);
        Assert.Null(file.Path);

        Assert.All(handler.Requests,
            request =>
            {
                Assert.Equal(HttpMethod.Get, request.Method);
                Assert.StartsWith("https://sonarr.example/proxy/sonarr/api/v3/", request.Uri.AbsoluteUri);
                Assert.Equal("synthetic-secret", request.Header("X-Api-Key"));
            });

        Assert.All(handler.Requests.Skip(1),
            request => Assert.Equal("7",
                request
                    .Query()["seriesId"]));
    }

    [Fact]
    public async Task Inventory_ParsesTheSeriesFolderAndEpisodeFilePaths()
    {
        var handler = new SnapshotHttpMessageHandler((request, _) =>
        {
            var json = request
                    .Uri
                    .AbsolutePath
                    .Split('/')[^1] switch
                {
                    "series" => """
                                [{"id":7,"title":"Synthetic show","status":"ended","tags":[],
                                  "path":"/remote/tv/Synthetic show","rootFolderPath":"/remote/tv/"}]
                                """,
                    "episodefile" => """
                                     [{"id":9,"seriesId":7,"size":400,"relativePath":"Season 1/s01e01.mkv",
                                       "path":"/remote/tv/Synthetic show/Season 1/s01e01.mkv"}]
                                     """,
                    _ => throw new InvalidOperationException(),
                };

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json"),
            });
        });

        await using var provider = CreateProvider(handler);
        var client = provider.GetRequiredService<ISonarrClient>();

        Assert.Equal("/remote/tv/Synthetic show", Assert.Single(await client.GetSeriesAsync()).Path);

        var file = Assert.Single(await client.GetEpisodeFilesAsync(7));
        Assert.Equal("/remote/tv/Synthetic show/Season 1/s01e01.mkv", file.Path);

        // The record prints identifiers only, so formatting a file never leaks its path.
        Assert.DoesNotContain("/remote", file.ToString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("continuing")]
    [InlineData("ended")]
    [InlineData("upcoming")]
    [InlineData("deleted")]
    [InlineData("unknown")]
    [InlineData("future-upstream-state")]
    public async Task Series_PreservesLifecycleForPerSeriesDomainValidation(string status)
    {
        var handler = SnapshotHttpMessageHandler.Returning(
            $$"""[{"id":7,"title":"Synthetic show","status":"{{status}}","tags":[]}]""");

        await using var provider = CreateProvider(handler);

        Assert.Equal(status,
            Assert.Single(await provider
                    .GetRequiredService<ISonarrClient>()
                    .GetSeriesAsync())
                .Status);
    }

    [Theory]
    [InlineData("""[{"id":7,"title":"Show","status":null,"tags":[]}]""")]
    [InlineData("""[{"id":7,"title":"Show","status":" ","tags":[]}]""")]
    [InlineData("""[{"id":7,"title":"Show","status":"ended"}]""")]
    [InlineData("""[{"id":7,"title":"Show","status":"ended","tags":null}]""")]
    [InlineData("""[{"id":7,"title":"Show","status":"ended","tags":[],"statistics":{"sizeOnDisk":-1}}]""")]
    [InlineData(
        """[{"id":7,"title":"Show","status":"ended","tags":[]},{"id":7,"title":"Show","status":"ended","tags":[]}]""")]
    [InlineData("""{"records":[]}""")]
    [InlineData("null")]
    [InlineData("[null]")]
    public async Task Series_RejectsMalformedOrIncompleteInventory(string json)
    {
        await using var provider = CreateProvider(SnapshotHttpMessageHandler.Returning(json));

        await Assert.ThrowsAsync<InvalidDataException>(() => provider
            .GetRequiredService<ISonarrClient>()
            .GetSeriesAsync());
    }

    [Theory]
    [InlineData("""[{"id":1,"seriesId":8,"seasonNumber":0,"episodeNumber":1}]""")]
    [InlineData("""[{"id":1,"seriesId":7,"episodeNumber":1}]""")]
    [InlineData("""[{"id":1,"seriesId":7,"seasonNumber":0,"episodeNumber":1,"hasFile":true}]""")]
    [InlineData("""[{"id":1,"seriesId":7,"seasonNumber":0,"episodeNumber":1,"hasFile":false,"episodeFileId":9}]""")]
    public async Task Episodes_RejectInconsistentIdentityAndMissingRequiredValues(string json)
    {
        await using var provider = CreateProvider(SnapshotHttpMessageHandler.Returning(json));

        await Assert.ThrowsAsync<InvalidDataException>(() => provider
            .GetRequiredService<ISonarrClient>()
            .GetEpisodesAsync(7));
    }

    [Theory]
    [InlineData("""[{"id":9,"seriesId":7}]""")]
    [InlineData("""[{"id":9,"seriesId":7,"size":-1}]""")]
    [InlineData("""[{"id":9,"seriesId":8,"size":1}]""")]
    [InlineData("""[{"id":9,"seriesId":7,"size":1},{"id":9,"seriesId":7,"size":2}]""")]
    [InlineData(
        """[{"id":9,"seriesId":7,"size":1},{"id":9,"seriesId":7,"size":1,"dateAdded":"2020-01-01T00:00:00Z"}]""")]
    public async Task Files_RejectUnknownSizeOrConflictingIdentity(string json)
    {
        await using var provider = CreateProvider(SnapshotHttpMessageHandler.Returning(json));

        await Assert.ThrowsAsync<InvalidDataException>(() => provider
            .GetRequiredService<ISonarrClient>()
            .GetEpisodeFilesAsync(7));
    }

    [Fact]
    public async Task MalformedResponses_NeverPutAPathInTheThrownMessage()
    {
        await using var seriesProvider = CreateProvider(SnapshotHttpMessageHandler.Returning(
            """[{"title":"Show","status":"ended","tags":[],"path":"/remote/tv/Sentinel Series"}]"""));

        var seriesError = await Assert.ThrowsAsync<InvalidDataException>(() => seriesProvider
            .GetRequiredService<ISonarrClient>()
            .GetSeriesAsync());

        await using var filesProvider = CreateProvider(SnapshotHttpMessageHandler.Returning(
            """
            [{"id":9,"seriesId":7,"size":1,"path":"/remote/tv/Sentinel Series/a.mkv"},
             {"id":9,"seriesId":7,"size":1,"path":"/remote/tv/Sentinel Series/b.mkv"}]
            """));

        var filesError = await Assert.ThrowsAsync<InvalidDataException>(() => filesProvider
            .GetRequiredService<ISonarrClient>()
            .GetEpisodeFilesAsync(7));

        foreach (var error in new Exception[] { seriesError, filesError })
        {
            Assert.DoesNotContain("/remote", error.ToString(), StringComparison.Ordinal);
            Assert.DoesNotContain("Sentinel", error.ToString(), StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task Files_DistinguishKnownZeroSizeFromUnknownAddition()
    {
        await using var provider = CreateProvider(
            SnapshotHttpMessageHandler.Returning("""[{"id":9,"seriesId":7,"size":0}]"""));

        var file = Assert.Single(await provider
            .GetRequiredService<ISonarrClient>()
            .GetEpisodeFilesAsync(7));

        Assert.Equal(0, file.Size);
        Assert.Null(file.DateAdded);
    }

    [Fact]
    public async Task Inventory_RejectsInvalidArgumentsWithoutSendingRequests()
    {
        var handler = SnapshotHttpMessageHandler.Returning("[]");
        await using var provider = CreateProvider(handler);
        var client = provider.GetRequiredService<ISonarrClient>();
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => client.GetEpisodesAsync(0));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => client.GetEpisodeFilesAsync(-1));
        Assert.Empty(handler.Requests);
    }

    [Theory]
    [InlineData("series")]
    [InlineData("episodes")]
    [InlineData("files")]
    public async Task Inventory_PropagatesCallerCancellation(string operation)
    {
        var handler = SnapshotHttpMessageHandler.WaitingForCancellation();
        await using var provider = CreateProvider(handler);
        using var cancellation = new CancellationTokenSource();
        var client = provider.GetRequiredService<ISonarrClient>();
        var task = Invoke(client, operation, cancellation.Token);
        cancellation.Cancel();
        var exception = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => task);
        Assert.Equal(cancellation.Token, exception.CancellationToken);
    }

    [Theory]
    [InlineData("series")]
    [InlineData("episodes")]
    [InlineData("files")]
    public async Task Inventory_SanitizesTransportErrors(string operation)
    {
        var handler = SnapshotHttpMessageHandler.Throwing(new("synthetic-secret https://private.example/path",
            null,
            HttpStatusCode.BadGateway));

        await using var provider = CreateProvider(handler);

        var exception = await Assert.ThrowsAsync<HttpRequestException>(() =>
            Invoke(provider.GetRequiredService<ISonarrClient>(), operation));

        Assert.Equal(HttpStatusCode.BadGateway, exception.StatusCode);
        Assert.DoesNotContain("synthetic-secret", exception.ToString());
        Assert.DoesNotContain("private.example", exception.ToString());
    }

    private static Task Invoke(ISonarrClient client, string operation, CancellationToken cancellationToken = default) =>
        operation switch
        {
            "series" => client.GetSeriesAsync(cancellationToken),
            "episodes" => client.GetEpisodesAsync(7, cancellationToken),
            _ => client.GetEpisodeFilesAsync(7, cancellationToken),
        };

    private static ServiceProvider CreateProvider(SnapshotHttpMessageHandler handler) =>
        IntegrationTestServices.Build<ISonarrClient>(handler,
            services => services.AddSonarrClient(options =>
            {
                options.BaseUrl = "https://sonarr.example/proxy/sonarr";
                options.ApiKey = "synthetic-secret";
            }));
}
