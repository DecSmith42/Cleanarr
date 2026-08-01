using Cleanarr.Application.Television;

namespace Cleanarr.Application.Tests.Television;

public sealed class SonarrSeriesManagementServiceTests
{
    [Fact]
    public async Task DeleteSeriesAsync_RevalidatesStableIdentityBeforeDeleting()
    {
        var client = new TvSonarrClient
        {
            Series =
            [
                new()
                {
                    Id = 7,
                    Title = "Synthetic",
                    Status = "ended",
                    TvdbId = 101,
                    TmdbId = 201,
                },
            ],
        };

        var service = new SonarrSeriesManagementService(client);

        await service.DeleteSeriesAsync(7, 101, 201);

        Assert.Equal(7, client.DeletedSeriesId);
    }

    [Fact]
    public async Task DeleteSeriesAsync_RejectsChangedIdentity()
    {
        var client = new TvSonarrClient
        {
            Series =
            [
                new()
                {
                    Id = 7,
                    Title = "Replacement",
                    Status = "ended",
                    TvdbId = 999,
                    TmdbId = 201,
                },
            ],
        };

        var service = new SonarrSeriesManagementService(client);

        await Assert.ThrowsAsync<InvalidOperationException>(() => service.DeleteSeriesAsync(7, 101, 201));

        Assert.Null(client.DeletedSeriesId);
    }

    [Fact]
    public async Task DeleteSeriesAsync_RejectsMissingStableIdentity()
    {
        var client = new TvSonarrClient();
        var service = new SonarrSeriesManagementService(client);

        await Assert.ThrowsAsync<InvalidOperationException>(() => service.DeleteSeriesAsync(7, null, null));

        Assert.Null(client.DeletedSeriesId);
    }
}
