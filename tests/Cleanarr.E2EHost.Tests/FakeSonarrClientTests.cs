using System.Net;
using Cleanarr.E2EHost.Fakes;
using Cleanarr.E2EHost.Scenarios;
using Cleanarr.Sonarr;

namespace Cleanarr.E2EHost.Tests;

/// <summary>The fake's file-level writes, monitoring state, queue and fault injection (design 06 PR 4).</summary>
public sealed class FakeSonarrClientTests
{
    private const int SeriesId = 5;
    private static readonly DateTimeOffset Now = new(2026, 10, 1, 9, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task DeletedFiles_AndMonitoringChanges_ShowInLaterReads()
    {
        var sonarr = Fake();

        Assert.Equal(SonarrEpisodeFileDeleteResult.Deleted, await sonarr.DeleteEpisodeFileAsync(501));
        await sonarr.SetEpisodesMonitoredAsync([11, 12], false);

        Assert.Equal([502, 503], (await sonarr.GetEpisodeFilesAsync(SeriesId)).Select(file => file.Id));

        var episodes = await sonarr.GetEpisodesAsync(SeriesId);
        var first = Assert.Single(episodes, episode => episode.Id == 11);
        Assert.Equal(0, first.EpisodeFileId);
        Assert.False(first.HasFile);
        Assert.False(first.Monitored);
        Assert.True(Assert.Single(episodes, episode => episode.Id == 13).Monitored);

        // A file Sonarr no longer has is a 404, and deleting it again changes nothing.
        Assert.Equal(SonarrEpisodeFileDeleteResult.NotFound, await sonarr.DeleteEpisodeFileAsync(501));
        Assert.Equal(SonarrEpisodeFileDeleteResult.NotFound, await sonarr.DeleteEpisodeFileAsync(999));
        Assert.Equal([501], sonarr.DeletedEpisodeFileIds);
        Assert.Equal(3, sonarr.EpisodeFileDeleteRequests);
        Assert.Equal(1, sonarr.MonitorRequests);
    }

    [Fact]
    public async Task FileDeleteFaults_ApplyToTheNthRequestAndDeleteNothing()
    {
        var sonarr = Fake();

        sonarr.FileDeleteFaults = new Dictionary<int, FakeSonarrFileFault>
        {
            [1] = FakeSonarrFileFault.Fail,
            [2] = FakeSonarrFileFault.TimeOut,
            [3] = FakeSonarrFileFault.NotFound,
        };

        var failed = await Assert.ThrowsAsync<HttpRequestException>(() => sonarr.DeleteEpisodeFileAsync(501));
        Assert.Equal(HttpStatusCode.InternalServerError, failed.StatusCode);

        var timedOut = await Assert.ThrowsAsync<HttpRequestException>(() => sonarr.DeleteEpisodeFileAsync(502));
        Assert.Null(timedOut.StatusCode);

        Assert.Equal(SonarrEpisodeFileDeleteResult.NotFound, await sonarr.DeleteEpisodeFileAsync(503));
        Assert.Empty(sonarr.DeletedEpisodeFileIds);
        Assert.Equal(3, (await sonarr.GetEpisodeFilesAsync(SeriesId)).Count);

        Assert.Equal(SonarrEpisodeFileDeleteResult.Deleted, await sonarr.DeleteEpisodeFileAsync(503));
        Assert.Equal(4, sonarr.EpisodeFileDeleteRequests);
    }

    [Fact]
    public async Task MonitorFault_CountsTheRequestAndChangesNothing()
    {
        var sonarr = Fake();
        sonarr.MonitorException = new HttpRequestException("The Sonarr request failed.", null, HttpStatusCode.BadGateway);

        await Assert.ThrowsAsync<HttpRequestException>(() => sonarr.SetEpisodesMonitoredAsync([11], false));
        await Assert.ThrowsAsync<ArgumentException>(() => sonarr.SetEpisodesMonitoredAsync([11, 11], false));

        sonarr.MonitorException = null;
        await Assert.ThrowsAsync<InvalidDataException>(() => sonarr.SetEpisodesMonitoredAsync([11, 99], false));

        Assert.Equal(2, sonarr.MonitorRequests);
        Assert.Empty(sonarr.MonitoredOverrides);
    }

    [Fact]
    public async Task QueueAndSettings_AreServedAndCanFail()
    {
        var item = new SonarrQueueItem(1, SeriesId, 12, 1);

        var sonarr = new FakeSonarrClient(SyntheticServices.HealthySonarrStatus(Now))
        {
            Queue = new Dictionary<int, IReadOnlyList<SonarrQueueItem>>
            {
                [SeriesId] = [item],
            },
        };

        Assert.Equal([item], await sonarr.GetQueueForSeriesAsync(SeriesId));
        Assert.Empty(await sonarr.GetQueueForSeriesAsync(6));
        Assert.Equal(new(false, true), await sonarr.GetMediaManagementSettingsAsync());

        sonarr.MediaManagementSettings = new(true, false);
        Assert.Equal(new(true, false), await sonarr.GetMediaManagementSettingsAsync());

        sonarr.QueueException = new InvalidDataException("Truncated.");
        sonarr.MediaManagementException = new HttpRequestException("Unavailable.");
        await Assert.ThrowsAsync<InvalidDataException>(() => sonarr.GetQueueForSeriesAsync(SeriesId));
        await Assert.ThrowsAsync<HttpRequestException>(() => sonarr.GetMediaManagementSettingsAsync());
    }

    private static FakeSonarrClient Fake() =>
        new(SyntheticServices.HealthySonarrStatus(Now))
        {
            Episodes = new Dictionary<int, IReadOnlyList<SonarrEpisode>>
            {
                [SeriesId] =
                [
                    Episode(11, 501),
                    Episode(12, 502),
                    Episode(13, 503),
                ],
            },
            EpisodeFiles = new Dictionary<int, IReadOnlyList<SonarrEpisodeFile>>
            {
                [SeriesId] =
                [
                    File(501),
                    File(502),
                    File(503),
                ],
            },
        };

    private static SonarrEpisode Episode(int id, int fileId) =>
        new()
        {
            Id = id,
            SeriesId = SeriesId,
            SeasonNumber = 1,
            EpisodeNumber = id - 10,
            EpisodeFileId = fileId,
            HasFile = true,
            Monitored = true,
        };

    private static SonarrEpisodeFile File(int id) =>
        new()
        {
            Id = id,
            SeriesId = SeriesId,
            SeasonNumber = 1,
            Size = 1000,
        };
}
