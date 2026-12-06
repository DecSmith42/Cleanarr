using Cleanarr.Application.Automation;
using Cleanarr.Application.Ranking;
using Cleanarr.Application.Requests;
using Cleanarr.Application.Storage;
using Cleanarr.Application.Television;
using Cleanarr.Application.Tests.Automation;
using Cleanarr.Application.Tests.Requests;
using Cleanarr.Domain.Automation;
using Cleanarr.Domain.Television;
using Cleanarr.Domain.Time;

namespace Cleanarr.Application.Tests.Television;

/// <summary>
///     Design 08's precondition, from design 06 item 6: with season candidates on and season rows written by a real
///     ranking run, the whole-series preview, and automation's read of it, still holds whole-series rows only. A season
///     is never a candidate there, and no item carries a season's bytes in place of its series' bytes.
/// </summary>
public sealed class TvSeasonCandidatesNeverEnterSeriesPreviewTests
{
    private static readonly DateTimeOffset Now = TvTestData.Now;

    /// <summary>Four series of two or three seasons each, so every season's bytes differ from its series' bytes.</summary>
    private static SeriesScoringInput[] Inputs() =>
    [
        TvTestData.SeasonInput(),
        TvTestData.SeasonInput(2),
        TvTestData.SeasonInput(3, "anime"),
        TvTestData.SeasonInput(4) with
        {
            Episodes =
            [
                new(1, 1, 1, Now.AddYears(-1), 10),
                new(2, 2, 1, Now.AddYears(-1), 11),
                new(3, 3, 1, Now.AddYears(-1), 12),
            ],
            Files =
            [
                new(10, 500, Now.AddYears(-1), 1),
                new(11, 1500, Now.AddYears(-1), 2),
                new(12, 2500, Now.AddYears(-1), 3),
            ],
        },
    ];

    [Fact]
    public async Task SeriesPreview_WithSeasonCandidatesOn_HoldsOnlyWholeSeriesRows()
    {
        var (stores, runId) = await RankedRunAsync();

        var snapshots = await stores.GetSnapshotsAsync(runId);
        var seasons = await stores.GetSeasonSnapshotsAsync(runId);

        // The precondition: the run wrote season rows, several per series, alongside the series rows.
        Assert.Equal(4, snapshots.Count);
        Assert.True(seasons.Count >= 8);
        Assert.All(snapshots, series => Assert.True(seasons.Count(s => s.SonarrId == series.SonarrId) >= 2));

        var preview = await Workflow(stores)
            .RecommendAsync(snapshots, stores.Policy);

        Assert.True(preview.IsAvailable);
        Assert.False(preview.IsPerVolume);
        Assert.NotEmpty(preview.Items);
        Assert.True(preview.Items.Count <= snapshots.Count);
        Assert.Equal(preview.Items.Count, preview.Items.Select(i => i.SonarrId).Distinct().Count());

        foreach (var item in preview.Items)
        {
            var series = Assert.Single(snapshots, s => s.SonarrId == item.SonarrId);

            Assert.Equal(series.StoredBytes, item.StoredBytes);
            Assert.True(item.StoredBytes > seasons.Where(s => s.SonarrId == item.SonarrId).Max(s => s.StoredBytes));
            Assert.Equal(series.TvdbId, item.TvdbId);
        }

        // Every candidate is a series row of the run, so none is a season row mapped into a series shape.
        Assert.Equal(preview.Items.Sum(i => i.StoredBytes), preview.TotalReclaimedBytes);
    }

    [Fact]
    public async Task AutomationSource_WithSeasonCandidatesOn_PlansWholeSeriesKeysOnly()
    {
        var (stores, runId) = await RankedRunAsync();

        var snapshots = await stores.GetSnapshotsAsync(runId);
        var seasons = await stores.GetSeasonSnapshotsAsync(runId);
        Assert.True(seasons.Count >= 8);

        var source = new TvAutomationSource(new AutomationDryRunSafetyTests.MemoryPolicyStore(),
            stores,
            stores,
            new FixedMeasurement(),
            Workflow(stores),
            null!);

        var preview = await source.PreviewAsync(runId, CancellationToken.None);

        Assert.True(preview.IsAvailable);
        Assert.NotEmpty(preview.Items);
        Assert.True(preview.Items.Count <= snapshots.Count);

        var keys = preview.Items
            .Select(i => Assert.IsType<SeriesPlanKey>(i.Key))
            .ToArray();

        Assert.Equal(keys.Length, keys.Select(k => k.SonarrId).Distinct().Count());
        Assert.Equal(keys.Select(k => k.SonarrId), preview.Items.Select(i => i.ManagerId));

        foreach (var item in preview.Items)
        {
            var series = Assert.Single(snapshots, s => s.SonarrId == item.ManagerId);

            Assert.Equal(series.StoredBytes, item.ExpectedBytes);
            Assert.Equal(series.TvdbId, item.TvdbId);
            Assert.Equal(series.TmdbId, item.TmdbId);
            Assert.True(item.ExpectedBytes > seasons.Where(s => s.SonarrId == item.ManagerId).Max(s => s.StoredBytes));
        }
    }

    /// <summary>Runs the real TV ranking with season candidates on, so the stores hold series and season rows.</summary>
    private static async Task<(TvMemoryStores Stores, Guid RunId)> RankedRunAsync()
    {
        var stores = new TvMemoryStores
        {
            Policy = new()
            {
                // Large enough that the whole-series preview selects every series.
                FreeSpaceBufferBytes = 1_000_000,
                Season = new()
                {
                    EnableSeasonCandidates = true,
                },
            },
        };

        var zeroWatch = new TvSeasonWatch(new Dictionary<int, SeasonWatchAggregate>(), []);
        var inputs = Inputs();

        await new TvRankingWorkflow(stores,
                stores,
                new FixedGatherer(new(inputs, [])
                {
                    SeasonWatch = inputs.ToDictionary(i => i.Identity.SonarrId, _ => zeroWatch),
                }),
                stores,
                new TvRankingProgressTracker(),
                new FrozenClock(Now),
                Workflow(stores),
                new SeerrRequesterDirectory())
            .RunAsync();

        var run = Assert.Single(stores.Runs);
        Assert.Equal(RankingRunStatus.Completed, run.Status);

        return (stores, run.RunId);
    }

    private static TvStorageRecommendationWorkflow Workflow(TvMemoryStores stores) =>
        new(new FixedMeasurement(), stores, stores, new FrozenClock(Now));

    private sealed class FixedMeasurement : ITvStorageMeasurementProvider
    {
        public Task<StorageMeasurement?> GetCurrentAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<StorageMeasurement?>(new()
            {
                FreeBytes = 0,
                TotalBytes = 10_000_000,
                AsOfUtc = Now,
            });
    }

    private sealed class FixedGatherer(TvGatheringResult result) : ITvRankingInputGatherer
    {
        public Task<TvGatheringResult> GatherAsync(
            SeriesPolicy policy,
            DateTimeOffset now,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(result);
    }
}
