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
