using Cleanarr.E2EHost.Fakes;
using Cleanarr.E2EHost.Scenarios;
using Cleanarr.Tautulli;

namespace Cleanarr.E2EHost.Tests;

public sealed class TvFixtureTests
{
    [Fact]
    public async Task TvAndMovieMetadata_UseSeparateNamespacesForEqualNumericIds()
    {
        var definition = ScenarioCatalog.Create(E2EScenario.Populated);
        var movie = await definition.TmdbClient.GetMovieDetailsAsync(100_001);
        var series = await definition.TmdbClient.GetTvDetailsAsync(100_001);
        Assert.Equal("Harbor Signal", movie.Title);
        Assert.Equal("Cobalt Observatory", series.Name);
        var external = await definition.TmdbClient.GetTvExternalIdsAsync(100_001);
        Assert.Equal(1_100_001, external.TvdbId);

        Assert.Equal(100_001,
            Assert.Single(await definition.TmdbClient.FindTvByTvdbIdAsync(1_100_001))
                .Id);
    }

    [Fact]
    public async Task EpisodeHistory_HasDistinctRowsAcrossShowKeysAndFiltersTheRequestedWindow()
    {
        var definition = ScenarioCatalog.Create(E2EScenario.Populated);
        var history = await definition.TautulliClient.GetEpisodeHistoryAsync(definition.UtcNow.AddDays(-365));
        Assert.Equal(5, history.Count);

        Assert.Equal(5,
            history
                .Select(row => row.RowId)
                .Distinct()
                .Count());

        Assert.Equal(2,
            history
                .Select(row => row.UserId)
                .Distinct()
                .Count());

        Assert.Equal(3,
            history
                .Select(row => row.GrandparentRatingKey)
                .Distinct()
                .Count());

        Assert.All(history, row => Assert.Equal("episode", row.MediaType));

        Assert.All(history,
            row =>
            {
                Assert.True(row.ParentMediaIndex >= 0);
                Assert.True(row.MediaIndex > 0);
            });

        var filtered = await definition.TautulliClient.GetEpisodeHistoryAsync(definition.UtcNow.AddDays(-37));
        Assert.Equal(2, filtered.Count);

        foreach (var key in history
                     .Select(row => row.GrandparentRatingKey!.Value)
                     .Distinct())
        {
            var show = await definition.TautulliClient.GetShowMetadataAsync(key);
            Assert.Equal("show", show.MediaType);

            Assert.Contains(key == SeriesFixture.NumberingMismatchShowKey
                    ? "tvdb://1100009"
                    : "tvdb://1100001",
                show.Guids);
        }
    }

    [Fact]
    public async Task ChildrenMetadata_MatchesSonarrForBaselineAndAddsAnEpisodeForTheMismatchSeries()
    {
        var definition = ScenarioCatalog.Create(E2EScenario.Populated);
        var tautulli = definition.TautulliClient;

        foreach (var (showKey, expected) in new[]
                 {
                     (SeriesFixture.BaselineShowKey, new[] { (0, 1), (1, 1), (1, 2), (2, 1) }),
                     (SeriesFixture.SecondBaselineShowKey, new[] { (0, 1), (1, 1), (1, 2), (2, 1) }),
                     (SeriesFixture.NumberingMismatchShowKey, new[] { (0, 1), (1, 1), (1, 2), (1, 3), (2, 1) }),
                 })
        {
            var seasons = await tautulli.GetChildrenMetadataAsync(showKey, TautulliChildrenParent.Show);
            Assert.All(seasons, season => Assert.Equal(showKey, season.ParentRatingKey));
            Assert.All(seasons, season => Assert.Null(season.ParentMediaIndex));
            List<(int, int)> episodes = [];

            foreach (var season in seasons)
            {
                var children = await tautulli.GetChildrenMetadataAsync(season.RatingKey, TautulliChildrenParent.Season);

                Assert.All(children,
                    child =>
                    {
                        Assert.Equal(season.RatingKey, child.ParentRatingKey);
                        Assert.Equal(season.MediaIndex, child.ParentMediaIndex);
                    });

                episodes.AddRange(children.Select(child => (season.MediaIndex, child.MediaIndex)));
            }

            Assert.Equal(expected, episodes.Order());
        }

        await Assert.ThrowsAsync<InvalidDataException>(() =>
            tautulli.GetChildrenMetadataAsync(SeriesFixture.BaselineShowKey, TautulliChildrenParent.Season));

        await Assert.ThrowsAsync<InvalidDataException>(() =>
            tautulli.GetChildrenMetadataAsync(123_456, TautulliChildrenParent.Show));
    }

    [Fact]
    public async Task TvFakes_RespectCancellationWithoutNetworkCalls()
    {
        var definition = ScenarioCatalog.Create(E2EScenario.Populated);
        using var source = new CancellationTokenSource();
        await source.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            definition.SonarrClient.GetSeriesAsync(source.Token));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            definition.SonarrClient.GetEpisodesAsync(100_001, source.Token));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            definition.TautulliClient.GetEpisodeHistoryAsync(definition.UtcNow, source.Token));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            definition.TmdbClient.GetTvDetailsAsync(100_001, source.Token));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            definition.TvStorageMeasurementProvider.GetCurrentAsync(source.Token));
    }

    [Fact]
    public async Task MissingTvStorage_DoesNotReuseTheMovieMeasurement()
    {
        var definition = ScenarioCatalog.Create(E2EScenario.ProtectedIncomplete);
        Assert.NotNull(await definition.StorageMeasurementProvider.GetCurrentAsync());
        Assert.Null(await definition.TvStorageMeasurementProvider.GetCurrentAsync());
        Assert.IsType<FakeSonarrClient>(definition.SonarrClient);
    }

    [Fact]
    public async Task SeerrConflictFixture_IsDeterministicAndNamesTwoSeries()
    {
        var first = ScenarioCatalog.Create(E2EScenario.Populated);
        var second = ScenarioCatalog.Create(E2EScenario.Populated);
        var seerr = Assert.IsType<FakeSeerrClient>(first.SeerrClient);

        Assert.Equal(seerr.Requests, Assert.IsType<FakeSeerrClient>(second.SeerrClient).Requests);

        var conflict = Assert.Single(seerr.Requests,
            request => request.Kind == Cleanarr.Seerr.Models.SeerrMediaKind.Tv &&
                       request.TmdbId == SeerrFixture.ConflictTmdbSeriesId);

        var catalog = await first.SonarrClient.GetSeriesAsync();
        var byTmdb = Assert.Single(catalog, series => series.TmdbId == conflict.TmdbId);
        var byTvdb = Assert.Single(catalog, series => series.TvdbId == conflict.TvdbId);
        Assert.NotEqual(byTmdb.Id, byTvdb.Id);

        // The fake filters at or after since and returns newest first, as the real client does.
        var history = await seerr.GetRequestHistoryAsync(first.UtcNow - SeerrFixture.RequestedSeriesAge);
        Assert.Equal([conflict.RequestId, 1, 3], history.Requests.Select(request => request.RequestId));
        Assert.All(history.Requests, request => Assert.DoesNotContain('@', request.RequesterDisplayName ?? ""));
    }
}
