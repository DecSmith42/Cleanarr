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

    private static ServiceProvider CreateProvider(SnapshotHttpMessageHandler handler) =>
        IntegrationTestServices.Build<ISonarrClient>(handler,
            services => services.AddSonarrClient(options =>
            {
                options.BaseUrl = "https://sonarr.example/proxy/sonarr";
                options.ApiKey = ApiKey;
            }));
}
