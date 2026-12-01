using System.Reflection;

namespace Cleanarr.Integrations.Tests;

public sealed class SonarrSeasonSourceTests
{
    [Fact]
    public async Task SeriesAndEpisodeFiles_MapSeriesTypeAndOptionalSeasonNumber()
    {
        var handler = new SnapshotHttpMessageHandler((request, _) => Task.FromResult(Response(request
                .Uri
                .AbsolutePath
                .Split('/')[^1] switch
            {
                "series" => """
                            [{"id":7,"title":"Synthetic show","status":"ended","tags":[],"seriesType":"daily"},
                             {"id":8,"title":"Other synthetic show","status":"ended","tags":[]}]
                            """,
                "episodefile" => """
                                 [{"id":9,"seriesId":7,"size":400,"seasonNumber":2},
                                  {"id":10,"seriesId":7,"size":100}]
                                 """,
                _ => throw new InvalidOperationException(),
            })));

        await using var provider = CreateProvider(handler);
        var client = provider.GetRequiredService<ISonarrClient>();

        var series = await client.GetSeriesAsync();
        var files = await client.GetEpisodeFilesAsync(7);

        Assert.Equal("daily", series[0].SeriesType);
        Assert.Null(series[1].SeriesType);
        Assert.Equal(2, files.Single(static file => file.Id == 9).SeasonNumber);
        Assert.Null(files.Single(static file => file.Id == 10).SeasonNumber);
    }

    [Theory]
    [InlineData("""{"autoUnmonitorPreviouslyDownloadedEpisodes":true,"recycleBin":"","recycleBinCleanupDays":7}""",
        true,
        false)]
    [InlineData("""{"autoUnmonitorPreviouslyDownloadedEpisodes":false,"recycleBin":"   "}""", false, false)]
    [InlineData("""{"autoUnmonitorPreviouslyDownloadedEpisodes":false,"recycleBin":null}""", false, false)]
    [InlineData("""{"autoUnmonitorPreviouslyDownloadedEpisodes":true}""", true, false)]
    [InlineData("""{"autoUnmonitorPreviouslyDownloadedEpisodes":false,"recycleBin":"/synthetic/recycle"}""",
        false,
        true)]
    [InlineData("""{"autoUnmonitorPreviouslyDownloadedEpisodes":true,"recycleBin":"/synthetic/recycle"}""",
        true,
        true)]
    public async Task MediaManagementSettings_ReduceRecycleBinToAFlag(
        string json,
        bool expectedAutoUnmonitor,
        bool expectedRecycleBin)
    {
        var handler = SnapshotHttpMessageHandler.Returning(json);
        await using var provider = CreateProvider(handler);

        var settings = await provider
            .GetRequiredService<ISonarrClient>()
            .GetMediaManagementSettingsAsync();

        Assert.Equal(new SonarrMediaManagementSettings(expectedAutoUnmonitor, expectedRecycleBin), settings);
        Assert.DoesNotContain("synthetic", settings.ToString(), StringComparison.OrdinalIgnoreCase);
        var request = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Get, request.Method);

        Assert.Equal("https://sonarr.example/proxy/sonarr/api/v3/config/mediamanagement",
            request.Uri.AbsoluteUri);

        Assert.Equal("synthetic-secret", request.Header("X-Api-Key"));
    }

    [Theory]
    [InlineData("""{"recycleBin":""}""")]
    [InlineData("""{"autoUnmonitorPreviouslyDownloadedEpisodes":"yes","recycleBin":""}""")]
    [InlineData("""{"autoUnmonitorPreviouslyDownloadedEpisodes":false,"recycleBin":5}""")]
    [InlineData("null")]
    public async Task MediaManagementSettings_RejectIncompleteResponses(string json)
    {
        await using var provider = CreateProvider(SnapshotHttpMessageHandler.Returning(json));

        await Assert.ThrowsAsync<InvalidDataException>(() => provider
            .GetRequiredService<ISonarrClient>()
            .GetMediaManagementSettingsAsync());
    }

    [Fact]
    public void MediaManagementSettings_HaveNoStringMember()
    {
        const BindingFlags all = BindingFlags.Instance |
                                 BindingFlags.Static |
                                 BindingFlags.Public |
                                 BindingFlags.NonPublic |
                                 BindingFlags.DeclaredOnly;

        var returnType = typeof(ISonarrClient)
            .GetMethod(nameof(ISonarrClient.GetMediaManagementSettingsAsync))!
            .ReturnType
            .GetGenericArguments()
            .Single();

        Assert.Equal(typeof(SonarrMediaManagementSettings), returnType);

        var memberTypes = returnType
            .GetFields(all)
            .Select(static field => field.FieldType)
            .Concat(returnType
                .GetProperties(all)
                .Select(static property => property.PropertyType))
            .ToArray();

        Assert.NotEmpty(memberTypes);
        Assert.All(memberTypes, static type => Assert.Equal(typeof(bool), type));
    }

    [Fact]
    public async Task Queue_FollowsEveryPageAndKeepsOnlyTheRequestedSeries()
    {
        var pages = new Queue<string>([
            QueuePage(1,
                3,
                """{"id":11,"seriesId":7,"episodeId":21,"seasonNumber":1}""",
                """{"id":12,"seriesId":8,"episodeId":31,"seasonNumber":1}"""),
            QueuePage(2, 3, """{"id":13,"seriesId":7}"""),
        ]);

        var handler = new SnapshotHttpMessageHandler((_, _) => Task.FromResult(Response(pages.Dequeue())));
        await using var provider = CreateProvider(handler);

        var items = await provider
            .GetRequiredService<ISonarrClient>()
            .GetQueueForSeriesAsync(7);

        Assert.Equal([new(11, 7, 21, 1), new SonarrQueueItem(13, 7, null, null)], items);
        Assert.Empty(pages);
        Assert.Equal(2, handler.Requests.Count);

        Assert.Equal(["1", "2"],
            handler.Requests.Select(static request => request.Query()["page"]));

        Assert.All(handler.Requests,
            static request =>
            {
                Assert.Equal(HttpMethod.Get, request.Method);
                Assert.Equal("https://sonarr.example/proxy/sonarr/api/v3/queue", request.Uri.GetLeftPart(UriPartial.Path));
                var query = request.Query();
                Assert.Equal("250", query["pageSize"]);
                Assert.Equal("added", query["sortKey"]);
                Assert.Equal("ascending", query["sortDirection"]);
                Assert.Equal("false", query["includeUnknownSeriesItems"]);
                Assert.Equal("7", query["seriesIds"]);
                Assert.Equal("synthetic-secret", request.Header("X-Api-Key"));
            });
    }

    [Fact]
    public async Task Queue_EmptyQueueNeedsOneRequest()
    {
        var handler = SnapshotHttpMessageHandler.Returning(QueuePage(1, 0));
        await using var provider = CreateProvider(handler);

        Assert.Empty(await provider
            .GetRequiredService<ISonarrClient>()
            .GetQueueForSeriesAsync(7));

        Assert.Single(handler.Requests);
    }

    public static TheoryData<string[]> InvalidQueues() =>
        new()
        {
            // The total changes between pages.
            new[]
            {
                QueuePage(1, 2, """{"id":11,"seriesId":7}"""),
                QueuePage(2, 3, """{"id":12,"seriesId":7}"""),
            },
            // An item repeats across pages, so another was skipped.
            new[]
            {
                QueuePage(1, 2, """{"id":11,"seriesId":7}"""),
                QueuePage(2, 2, """{"id":11,"seriesId":7}"""),
            },
            // An empty page arrives before the total is reached.
            new[]
            {
                QueuePage(1, 2, """{"id":11,"seriesId":7}"""),
                QueuePage(2, 2),
            },
            // The server answers with a different page.
            new[] { QueuePage(2, 1, """{"id":11,"seriesId":7}""") },
            // More items than the client reads.
            new[] { QueuePage(1, 10_001, """{"id":11,"seriesId":7}""") },
            new[] { QueuePage(1, -1) },
            new[] { QueuePage(1, 1, """{"id":11,"seriesId":7,"episodeId":0}""") },
            new[] { QueuePage(1, 1, """{"id":11,"seriesId":7,"seasonNumber":-1}""") },
            new[] { QueuePage(1, 1, """{"id":11,"seriesId":0}""") },
            // An item with no series could belong to any series, so it cannot be left out.
            new[] { QueuePage(1, 1, """{"id":11}""") },
            new[] { QueuePage(1, 1, """{"id":11,"seriesId":null}""") },
            new[] { QueuePage(1, 1, "null") },
            new[] { QueuePage(1, 1, """{"seriesId":7}""") },
            new[] { """{"page":1,"records":[]}""" },
            new[] { """{"page":1,"totalRecords":0}""" },
        };

    [Theory]
    [MemberData(nameof(InvalidQueues))]
    public async Task Queue_RejectsIncompleteOrChangingPages(string[] responses)
    {
        var pages = new Queue<string>(responses);
        var handler = new SnapshotHttpMessageHandler((_, _) => Task.FromResult(Response(pages.Dequeue())));
        await using var provider = CreateProvider(handler);

        await Assert.ThrowsAsync<InvalidDataException>(() => provider
            .GetRequiredService<ISonarrClient>()
            .GetQueueForSeriesAsync(7));
    }

    [Fact]
    public async Task Queue_RejectsNonPositiveSeriesWithoutARequest()
    {
        var handler = SnapshotHttpMessageHandler.Returning(QueuePage(1, 0));
        await using var provider = CreateProvider(handler);

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => provider
            .GetRequiredService<ISonarrClient>()
            .GetQueueForSeriesAsync(0));

        Assert.Empty(handler.Requests);
    }

    [Theory]
    [InlineData("settings")]
    [InlineData("queue")]
    public async Task NewReads_TranslateFailuresWithoutSecrets(string operation)
    {
        var handler = SnapshotHttpMessageHandler.Returning(HttpStatusCode.BadGateway);
        await using var provider = CreateProvider(handler);
        var client = provider.GetRequiredService<ISonarrClient>();

        var exception = await Assert.ThrowsAsync<HttpRequestException>(() => operation == "settings"
            ? client.GetMediaManagementSettingsAsync()
            : client.GetQueueForSeriesAsync(7));

        Assert.Equal(HttpStatusCode.BadGateway, exception.StatusCode);
        Assert.DoesNotContain("synthetic-secret", exception.ToString());
    }

    private static string QueuePage(int page, int total, params string[] records) =>
        $$"""{"page":{{page}},"pageSize":250,"sortKey":"added","sortDirection":"ascending","totalRecords":{{total}},"records":[{{string.Join(",", records)}}]}""";

    private static HttpResponseMessage Response(string json) =>
        new(HttpStatusCode.OK)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json"),
        };

    private static ServiceProvider CreateProvider(SnapshotHttpMessageHandler handler) =>
        IntegrationTestServices.Build<ISonarrClient>(handler,
            services => services.AddSonarrClient(options =>
            {
                options.BaseUrl = "https://sonarr.example/proxy/sonarr";
                options.ApiKey = "synthetic-secret";
            }));
}
