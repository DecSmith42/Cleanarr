namespace Cleanarr.Integrations.Tests;

public sealed class RadarrClientTests
{
    private const string ApiKey = "radarr-key";

    [Fact]
    public async Task GetMoviesAsync_DeserializesAndSendsExpectedRequest()
    {
        const string json = """
                            [
                              {
                                "title": "The Angry Birds Movie 2",
                                "originalLanguage": { "id": 1, "name": "English" },
                                "images": [{ "coverType": "poster", "url": "/poster.jpg" }],
                                "hasFile": true,
                                "movieFileId": 2158,
                                "tmdbId": 454640,
                                "added": "2019-09-03T12:53:08Z",
                                "ratings": {
                                  "tmdb": { "votes": 1921, "value": 7, "type": "user" },
                                  "metacritic": { "votes": 0, "value": 60, "type": "user" }
                                },
                                "movieFile": {
                                  "movieId": 2,
                                  "path": "/movies/angry-birds.mkv",
                                  "size": 5220452580,
                                  "dateAdded": "2019-10-22T23:10:22Z",
                                  "quality": {
                                    "quality": { "name": "WEBDL-1080p" },
                                    "revision": { "version": 1, "isRepack": false }
                                  }
                                },
                                "statistics": {
                                  "movieFileCount": 1,
                                  "sizeOnDisk": 5220452580,
                                  "releaseGroups": ["Obfuscated"]
                                },
                                "id": 2
                              }
                            ]
                            """;

        var handler = SnapshotHttpMessageHandler.Returning(json);
        await using var provider = CreateProvider(handler);

        var movies = await provider
            .GetRequiredService<IRadarrClient>()
            .GetMoviesAsync();

        var movie = Assert.Single(movies);
        Assert.Equal(2, movie.Id);
        Assert.Equal("The Angry Birds Movie 2", movie.Title);
        Assert.Equal(454640, movie.TmdbId);
        Assert.True(movie.HasFile);
        Assert.Equal(2158, movie.MovieFileId);
        Assert.Equal(7, movie.Ratings?.Tmdb?.Value);
        Assert.Equal(60, movie.Ratings?.Metacritic?.Value);
        Assert.Equal("English", movie.OriginalLanguage?.Name);
        Assert.Equal("WEBDL-1080p", movie.MovieFile?.Quality?.Quality?.Name);
        Assert.Equal(DateTimeOffset.Parse("2019-10-22T23:10:22Z"), movie.MovieFile?.DateAdded);
        Assert.Equal(5220452580, movie.Statistics?.SizeOnDisk);
        var request = Assert.Single(handler.Requests);
        IntegrationTestServices.AssertJsonGet(request, "https://radarr.example/proxy/radarr/api/v3/movie");
        Assert.Equal(ApiKey, request.Header("X-Api-Key"));
    }

    [Fact]
    public async Task GetMoviesAsync_WhenTheMovieFileOmitsDateAdded_LeavesItUnknown()
    {
        var handler = SnapshotHttpMessageHandler.Returning("""
                                                            [{ "title": "No Import Date", "id": 3, "hasFile": true,
                                                               "movieFile": { "size": 1000 } }]
                                                            """);

        await using var provider = CreateProvider(handler);

        var movie = Assert.Single(await provider
            .GetRequiredService<IRadarrClient>()
            .GetMoviesAsync());

        Assert.NotNull(movie.MovieFile);
        Assert.Null(movie.MovieFile.DateAdded);
    }

    [Fact]
    public async Task GetMoviesAsync_ParsesTheMovieFolderAndTheEmbeddedFilePath_WithOrWithoutIt()
    {
        var handler = SnapshotHttpMessageHandler.Returning("""
                                                            [{ "title": "Sample Film A", "id": 3, "tmdbId": 30, "hasFile": true,
                                                               "path": "/remote/movies/Sample Film A (2001)",
                                                               "rootFolderPath": "/remote/movies/",
                                                               "movieFile": { "size": 1000, "relativePath": "a.mkv",
                                                                 "path": "/remote/movies/Sample Film A (2001)/a.mkv" } },
                                                             { "title": "Sample Film B", "id": 4, "tmdbId": 40, "hasFile": true,
                                                               "path": "/remote/movies/Sample Film B (2002)",
                                                               "movieFile": { "size": 1000, "relativePath": "b.mkv" } }]
                                                            """);

        await using var provider = CreateProvider(handler);

        var movies = await provider
            .GetRequiredService<IRadarrClient>()
            .GetMoviesAsync();

        Assert.Equal("/remote/movies/Sample Film A (2001)", movies[0].Path);
        Assert.Equal("/remote/movies/Sample Film A (2001)/a.mkv", movies[0].MovieFile!.Path);
        Assert.Equal("/remote/movies/Sample Film B (2002)", movies[1].Path);
        Assert.Null(movies[1].MovieFile!.Path);
    }

    [Fact]
    public async Task GetImportListMoviesAsync_DeserializesAndSendsExpectedRequest()
    {
        const string json = """
                            [
                              {
                                "tmdbId": 454640,
                                "lists": [2, 7]
                              }
                            ]
                            """;

        var handler = SnapshotHttpMessageHandler.Returning(json);
        await using var provider = CreateProvider(handler);

        var movies = await provider
            .GetRequiredService<IRadarrClient>()
            .GetImportListMoviesAsync();

        var movie = Assert.Single(movies);
        Assert.Equal(454640, movie.TmdbId);
        Assert.Equal([2, 7], movie.Lists);
        var request = Assert.Single(handler.Requests);
        IntegrationTestServices.AssertJsonGet(request, "https://radarr.example/proxy/radarr/api/v3/importlist/movie");
        Assert.Equal(ApiKey, request.Header("X-Api-Key"));
    }

    [Fact]
    public async Task GetImportListMoviesAsync_ThrowsWhenTmdbIdIsMissing()
    {
        var handler = SnapshotHttpMessageHandler.Returning("""[{"lists":[2]}]""");
        await using var provider = CreateProvider(handler);

        await Assert.ThrowsAsync<JsonException>(() => provider
            .GetRequiredService<IRadarrClient>()
            .GetImportListMoviesAsync());
    }

    [Fact]
    public async Task DeleteMovieAsync_DeletesRecordAndFilesWithoutAddingImportExclusion()
    {
        var handler = SnapshotHttpMessageHandler.Returning(HttpStatusCode.OK);
        await using var provider = CreateProvider(handler);

        await provider
            .GetRequiredService<IRadarrClient>()
            .DeleteMovieAsync(42);

        var request = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Delete, request.Method);

        Assert.Equal("https://radarr.example/proxy/radarr/api/v3/movie/42?deleteFiles=true&addImportExclusion=false",
            request.Uri.ToString());

        Assert.Equal(ApiKey, request.Header("X-Api-Key"));
    }

    [Fact]
    public async Task DeleteMovieAsync_ThrowsForNonSuccess()
    {
        var handler = SnapshotHttpMessageHandler.Returning(HttpStatusCode.Conflict);
        await using var provider = CreateProvider(handler);

        var exception = await Assert.ThrowsAsync<HttpRequestException>(() => provider
            .GetRequiredService<IRadarrClient>()
            .DeleteMovieAsync(42));

        Assert.Equal(HttpStatusCode.Conflict, exception.StatusCode);
    }

    [Fact]
    public async Task GetSystemStatusAsync_DeserializesAndSendsExpectedRequest()
    {
        const string json = """
                            {
                              "appName": "Radarr",
                              "instanceName": "Movies",
                              "version": "5.2.1",
                              "branch": "main",
                              "urlBase": "/radarr",
                              "startTime": "2026-07-25T12:30:00+00:00",
                              "isDocker": true
                            }
                            """;

        var handler = SnapshotHttpMessageHandler.Returning(json);
        await using var provider = CreateProvider(handler);

        var status = await provider
            .GetRequiredService<IRadarrClient>()
            .GetSystemStatusAsync();

        Assert.Equal("Radarr", status.AppName);
        Assert.Equal("Movies", status.InstanceName);
        Assert.Equal("5.2.1", status.Version);
        Assert.Equal("main", status.Branch);
        Assert.Equal("/radarr", status.UrlBase);
        Assert.Equal(DateTimeOffset.Parse("2026-07-25T12:30:00+00:00"), status.StartTime);
        Assert.True(status.IsDocker);
        var request = Assert.Single(handler.Requests);
        IntegrationTestServices.AssertJsonGet(request, "https://radarr.example/proxy/radarr/api/v3/system/status");
        Assert.Equal(ApiKey, request.Header("X-Api-Key"));
    }

    [Fact]
    public async Task GetSystemStatusAsync_ThrowsForNonSuccess()
    {
        var handler = SnapshotHttpMessageHandler.Returning(HttpStatusCode.BadGateway);
        await using var provider = CreateProvider(handler);

        var exception = await Assert.ThrowsAsync<HttpRequestException>(() => provider
            .GetRequiredService<IRadarrClient>()
            .GetSystemStatusAsync());

        Assert.Equal(HttpStatusCode.BadGateway, exception.StatusCode);
    }

    [Fact]
    public async Task GetSystemStatusAsync_ThrowsForMalformedJson()
    {
        var handler = SnapshotHttpMessageHandler.Returning("""{"appName":""");
        await using var provider = CreateProvider(handler);

        await Assert.ThrowsAsync<JsonException>(() => provider
            .GetRequiredService<IRadarrClient>()
            .GetSystemStatusAsync());
    }

    [Fact]
    public async Task GetSystemStatusAsync_ThrowsForIncompleteJson()
    {
        const string json = """
                            {
                              "appName": " ",
                              "version": "5.2.1",
                              "startTime": "2026-07-25T12:30:00Z",
                              "isDocker": false
                            }
                            """;

        var handler = SnapshotHttpMessageHandler.Returning(json);
        await using var provider = CreateProvider(handler);

        await Assert.ThrowsAsync<InvalidDataException>(() => provider
            .GetRequiredService<IRadarrClient>()
            .GetSystemStatusAsync());
    }

    [Fact]
    public async Task GetSystemStatusAsync_ThrowsWhenRequiredFieldIsMissing()
    {
        const string json = """
                            {
                              "appName": "Radarr",
                              "startTime": "2026-07-25T12:30:00Z",
                              "isDocker": false
                            }
                            """;

        var handler = SnapshotHttpMessageHandler.Returning(json);
        await using var provider = CreateProvider(handler);

        await Assert.ThrowsAsync<JsonException>(() => provider
            .GetRequiredService<IRadarrClient>()
            .GetSystemStatusAsync());
    }

    [Fact]
    public async Task GetSystemStatusAsync_PropagatesCancellation()
    {
        var handler = SnapshotHttpMessageHandler.WaitingForCancellation();
        await using var provider = CreateProvider(handler);
        using var cancellation = new CancellationTokenSource();

        var request = provider
            .GetRequiredService<IRadarrClient>()
            .GetSystemStatusAsync(cancellation.Token);

        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => request);

        Assert.True(Assert.Single(handler.Requests)
            .CancellationToken.IsCancellationRequested);
    }

    private static ServiceProvider CreateProvider(SnapshotHttpMessageHandler handler) =>
        IntegrationTestServices.Build<IRadarrClient>(handler,
            services => services.AddRadarrClient(options =>
            {
                options.BaseUrl = "https://radarr.example/proxy/radarr";
                options.ApiKey = ApiKey;
            }));
}
