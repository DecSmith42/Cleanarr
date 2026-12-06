using Cleanarr.Application.Radarr;
using Cleanarr.Radarr;

namespace Cleanarr.Application.Tests.Radarr;

public sealed class RadarrImportListProviderTests
{
    [Fact]
    public async Task GetListedTmdbIdsAsync_DeduplicatesStableIds()
    {
        var provider = new RadarrImportListProvider(new FakeClient([
            new()
            {
                TmdbId = 42,
                Lists = [1],
            },
            new()
            {
                TmdbId = 42,
                Lists = [2],
            },
            new()
            {
                TmdbId = 99,
                Lists = [1, 2],
            },
        ]));

        var result = await provider.GetListedTmdbIdsAsync();

        Assert.Equal(new HashSet<int>
            {
                42,
                99,
            },
            result);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public async Task GetListedTmdbIdsAsync_RejectsInvalidTmdbIds(int tmdbId)
    {
        var provider = new RadarrImportListProvider(new FakeClient([
            new()
            {
                TmdbId = tmdbId,
            },
        ]));

        await Assert.ThrowsAsync<InvalidDataException>(() => provider.GetListedTmdbIdsAsync());
    }

    private sealed class FakeClient(IReadOnlyList<RadarrImportListMovie> importListMovies) : IRadarrClient
    {
        public Task<RadarrSystemStatus> GetSystemStatusAsync(CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<RadarrMovie[]> GetMoviesAsync(CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<RadarrImportListMovie[]> GetImportListMoviesAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(importListMovies.ToArray());

        public Task<RadarrMediaManagementSettings> GetMediaManagementSettingsAsync(
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task DeleteMovieAsync(int movieId, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }
}
