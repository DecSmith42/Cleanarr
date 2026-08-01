using Cleanarr.Application.Radarr;
using Cleanarr.Radarr;

namespace Cleanarr.Application.Tests.Radarr;

public sealed class RadarrMovieManagementServiceTests
{
    [Fact]
    public async Task DeleteMovieAsync_RevalidatesIdentityBeforeDeleting()
    {
        var client = new FakeClient([
            new()
            {
                Id = 42,
                TmdbId = 603,
                Title = "The Matrix",
            },
        ]);

        var service = new RadarrMovieManagementService(client);

        await service.DeleteMovieAsync(42, 603);

        Assert.Equal([42], client.DeletedMovieIds);
    }

    [Fact]
    public async Task DeleteMovieAsync_WhenRadarrIdNowBelongsToAnotherMovie_DoesNotDelete()
    {
        var client = new FakeClient([
            new()
            {
                Id = 42,
                TmdbId = 604,
                Title = "Different movie",
            },
        ]);

        var service = new RadarrMovieManagementService(client);

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => service.DeleteMovieAsync(42, 603));

        Assert.Contains("no longer matches", exception.Message);
        Assert.Empty(client.DeletedMovieIds);
    }

    [Fact]
    public async Task DeleteMovieAsync_WhenMovieNoLongerExists_DoesNotDelete()
    {
        var client = new FakeClient([]);
        var service = new RadarrMovieManagementService(client);

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => service.DeleteMovieAsync(42, 603));

        Assert.Contains("no longer exists", exception.Message);
        Assert.Empty(client.DeletedMovieIds);
    }

    private sealed class FakeClient(IReadOnlyList<RadarrMovie> movies) : IRadarrClient
    {
        public List<int> DeletedMovieIds { get; } = [];

        public Task<RadarrSystemStatus> GetSystemStatusAsync(CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<RadarrMovie[]> GetMoviesAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(movies.ToArray());

        public Task<RadarrImportListMovie[]> GetImportListMoviesAsync(CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task DeleteMovieAsync(int movieId, CancellationToken cancellationToken = default)
        {
            DeletedMovieIds.Add(movieId);

            return Task.CompletedTask;
        }
    }
}
