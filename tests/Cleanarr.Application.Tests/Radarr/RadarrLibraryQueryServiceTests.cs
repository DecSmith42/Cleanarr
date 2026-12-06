using Cleanarr.Application.Radarr;
using Cleanarr.Domain.Time;
using Cleanarr.Radarr;
using Cleanarr.Tautulli;

namespace Cleanarr.Application.Tests.Radarr;

public sealed class RadarrLibraryQueryServiceTests
{
    private static readonly DateTimeOffset Now = new(2024, 6, 15, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task GetLibraryAsync_CountsPlaysInTheWindowMatchedByNormalizedTitleAndYear()
    {
        var service = CreateService([Movie(1, "Harbor Signal", 2021), Movie(2, "Silent Foundry", 2020)],
            [
                Play("Harbor Signal", 2021, Now.AddDays(-30)),
                Play("harbor-signal!", 2021, Now.AddDays(-10)),
                Play("Harbor Signal", 2021, Now.AddDays(-400)),
                Play("Harbor Signal", 2019, Now.AddDays(-5)),
                Play("Harbor Signal", 2021, Now.AddDays(-2), "episode"),
            ]);

        var library = await service.GetLibraryAsync();

        Assert.True(library.InventoryAvailable);
        Assert.True(library.WatchHistoryAvailable);
        Assert.Empty(library.Failures);
        Assert.Equal(Now - RadarrLibraryQueryService.WatchWindow, library.WatchWindowStartUtc);

        var watched = Assert.Single(library.Movies, movie => movie.RadarrId == 1);
        Assert.Equal(RadarrWatchMatch.Matched, watched.WatchMatch);
        Assert.Equal(2, watched.PlaysInWindow);
        Assert.Equal(Now.AddDays(-10), watched.LastWatchedUtc);

        var unwatched = Assert.Single(library.Movies, movie => movie.RadarrId == 2);
        Assert.Equal(RadarrWatchMatch.Matched, unwatched.WatchMatch);
        Assert.Equal(0, unwatched.PlaysInWindow);
        Assert.Null(unwatched.LastWatchedUtc);
    }

    [Fact]
    public async Task GetLibraryAsync_KeepsTheInventoryWhenTautulliFails()
    {
        var service = CreateService([Movie(1, "Harbor Signal", 2021)],
            historyException: new HttpRequestException("Tautulli is unreachable."));

        var library = await service.GetLibraryAsync();

        Assert.True(library.InventoryAvailable);
        Assert.False(library.WatchHistoryAvailable);

        var failure = Assert.Single(library.Failures);
        Assert.Equal("Tautulli", failure.Source);
        Assert.Equal("Tautulli is unreachable.", failure.ErrorMessage);

        var movie = Assert.Single(library.Movies);
        Assert.Equal(RadarrWatchMatch.HistoryUnavailable, movie.WatchMatch);
        Assert.Null(movie.PlaysInWindow);
        Assert.Null(movie.LastWatchedUtc);
    }

    [Fact]
    public async Task GetLibraryAsync_ReportsAnUnavailableInventoryWhenRadarrFails()
    {
        var service = CreateService([], moviesException: new HttpRequestException("Radarr is unreachable."));

        var library = await service.GetLibraryAsync();

        Assert.False(library.InventoryAvailable);
        Assert.Empty(library.Movies);

        var failure = Assert.Single(library.Failures);
        Assert.Equal("Radarr", failure.Source);
        Assert.Equal("Radarr is unreachable.", failure.ErrorMessage);
    }

    [Fact]
    public async Task GetLibraryAsync_DoesNotAttributePlaysToAmbiguousOrUnmatchableMovies()
    {
        var service = CreateService([
                Movie(1, "Glass Meridian", 2024),
                Movie(2, "Glass: Meridian", 2024),
                Movie(3, "Paper Orbit", 0),
            ],
            [Play("Glass Meridian", 2024, Now.AddDays(-3)), Play("Paper Orbit", 2023, Now.AddDays(-3))]);

        var library = await service.GetLibraryAsync();

        Assert.All(library.Movies,
            movie =>
            {
                Assert.Equal(RadarrWatchMatch.Ambiguous, movie.WatchMatch);
                Assert.Null(movie.PlaysInWindow);
                Assert.Null(movie.LastWatchedUtc);
            });
    }

    [Fact]
    public async Task GetLibraryAsync_PropagatesCallerCancellation()
    {
        using var cancellation = new CancellationTokenSource();
        await cancellation.CancelAsync();

        var service = CreateService([Movie(1, "Harbor Signal", 2021)]);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.GetLibraryAsync(cancellation.Token));
    }

    private static RadarrLibraryQueryService CreateService(
        IReadOnlyList<RadarrMovie> movies,
        IReadOnlyList<TautulliHistoryRecord>? history = null,
        Exception? moviesException = null,
        Exception? historyException = null) =>
        new(new FakeRadarrClient(movies, moviesException),
            new FakeTautulliClient(history ?? [], historyException),
            new FrozenClock(Now));

    private static RadarrMovie Movie(int id, string title, int year) =>
        new()
        {
            Id = id,
            TmdbId = 100_000 + id,
            Title = title,
            Year = year,
            HasFile = true,
            Monitored = true,
            SizeOnDisk = 1_000,
            Added = Now.AddYears(-2),
        };

    private static TautulliHistoryRecord Play(string title, int year, DateTimeOffset watchedUtc, string type = "movie") =>
        new()
        {
            Date = watchedUtc.ToUnixTimeSeconds(),
            Title = title,
            Year = year,
            MediaType = type,
            RatingKey = 1,
            UserId = 1,
        };

    private sealed class FakeRadarrClient(IReadOnlyList<RadarrMovie> movies, Exception? moviesException)
        : IRadarrClient
    {
        public Task<RadarrSystemStatus> GetSystemStatusAsync(CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<RadarrMovie[]> GetMoviesAsync(CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();

            return moviesException is null
                ? Task.FromResult(movies.ToArray())
                : Task.FromException<RadarrMovie[]>(moviesException);
        }

        public Task<RadarrImportListMovie[]> GetImportListMoviesAsync(CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<RadarrMediaManagementSettings> GetMediaManagementSettingsAsync(
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task DeleteMovieAsync(int movieId, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }

    private sealed class FakeTautulliClient(IReadOnlyList<TautulliHistoryRecord> history, Exception? historyException)
        : ITautulliClient
    {
        public Task<IReadOnlyList<TautulliEpisodeHistoryRecord>> GetEpisodeHistoryAsync(
            DateTimeOffset since,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<TautulliUser>> GetUsersAsync(CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<TautulliChildMetadata>> GetChildrenMetadataAsync(
            int ratingKey,
            TautulliChildrenParent parent,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Children metadata is not used by this fake yet.");

        public Task<IReadOnlyList<TautulliActivitySession>> GetActivityAsync(
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<TautulliShowMetadata> GetShowMetadataAsync(
            int ratingKey,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<TautulliInfo> GetTautulliInfoAsync(CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<TautulliHistoryRecord>> GetMovieHistoryAsync(
            DateOnly after,
            DateOnly before,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();

            return historyException is null
                ? Task.FromResult(history)
                : Task.FromException<IReadOnlyList<TautulliHistoryRecord>>(historyException);
        }

        public Task<TautulliMovieMetadata> GetMovieMetadataAsync(
            int ratingKey,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }
}
