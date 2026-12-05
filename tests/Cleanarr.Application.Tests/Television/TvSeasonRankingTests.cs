using System.Text.Json;
using Cleanarr.Application.Ranking;
using Cleanarr.Application.Requests;
using Cleanarr.Application.Tests.Requests;
using Cleanarr.Application.Television;
using Cleanarr.Domain.Television;
using Cleanarr.Domain.Time;
using Cleanarr.Sonarr;
using Cleanarr.Tautulli;
using Microsoft.Extensions.Options;

namespace Cleanarr.Application.Tests.Television;

/// <summary>
///     Season rows in the TV workflow, their diagnostics, the overview, and the Sonarr inputs seasons are derived from
///     (design 06 sections 5.2, 7.3, 8.1 and 14).
/// </summary>
public sealed class TvSeasonRankingTests
{
    private static readonly DateTimeOffset YearAgo = TvTestData.Now.AddYears(-1);

    private static TvSeasonWatch Unverified =>
        new(null, [new(SeasonFindingCodes.WatchSeasonNumberingUnverified, "Synthetic numbering mismatch.")]);

    private static TvSeasonWatch Zero => new(new Dictionary<int, SeasonWatchAggregate>(), []);

    /// <summary>
    ///     Season 1 owns file 20, season 2 owns file 21 and the two-episode file 23, specials own file 22, and file 30
    ///     holds an episode of each of seasons 1 and 2.
    /// </summary>
    private static SeriesScoringInput SharedFileInput(int id = 2) =>
        TvTestData.SeasonInput(id) with
        {
            Episodes =
            [
                new(1, 0, 1, YearAgo, 22),
                new(2, 1, 1, YearAgo, 20),
                new(3, 1, 2, YearAgo, 30),
                new(4, 2, 1, YearAgo, 30),
                new(5, 2, 2, YearAgo, 21),
                new(6, 2, 3, YearAgo, 23),
                new(7, 2, 4, YearAgo, 23),
            ],
            Files =
            [
                new(20, 1000, YearAgo, 1),
                new(21, 2000, YearAgo, 2),
                new(22, 500, YearAgo, 0),
                new(23, 700, YearAgo, 2),
                new(30, 1500, YearAgo, 1),
            ],
        };

    /// <summary>Sonarr files file 40 under season 2, although its only episode is in season 1.</summary>
    private static SeriesScoringInput DisagreeingFileInput(int id = 3) =>
        TvTestData.SeasonInput(id) with
        {
            Episodes =
            [
                new(1, 1, 1, YearAgo, 40),
                new(2, 1, 2, YearAgo, 41),
                new(3, 2, 1, YearAgo, 42),
            ],
            Files =
            [
                new(40, 1200, YearAgo, 2),
                new(41, 800, YearAgo, 1),
                new(42, 900, YearAgo, 2),
            ],
        };

    /// <summary>Season 1 shares file 30 with season 2, and each season also owns a file of its own.</summary>
    private static SeriesScoringInput SharedOnlyInput(int id) =>
        TvTestData.SeasonInput(id) with
        {
            Episodes =
            [
                new(1, 1, 1, YearAgo, 20),
                new(2, 1, 2, YearAgo, 30),
                new(3, 2, 1, YearAgo, 30),
                new(4, 2, 2, YearAgo, 21),
            ],
            Files =
            [
                new(20, 1000, YearAgo, 1),
                new(21, 2000, YearAgo, 2),
                new(30, 1500, YearAgo, 1),
            ],
        };

    private static TvSeasonPolicySettings SeasonsOnSettings =>
        new()
        {
            EnableSeasonCandidates = true,
        };

    [Fact]
    public async Task SeasonCandidatesOnWriteARowForEverySeasonOfEverySeriesWithBalancedBytes()
    {
        SeriesScoringInput[] inputs =
        [
            TvTestData.SeasonInput(), SharedFileInput(), DisagreeingFileInput(),
            TvTestData.SeasonInput(4, "anime"),
        ];

        var stores = new TvMemoryStores
        {
            Policy = new()
            {
                Season = SeasonsOnSettings,
            },
        };

        var progress = new RecordingProgress();

        var gatherer = new SeasonGatherer(new(inputs, [])
        {
            SeasonWatch = new Dictionary<int, TvSeasonWatch>
            {
                [1] = Unverified,
                [2] = Zero,
                [3] = new(new Dictionary<int, SeasonWatchAggregate>
                    {
                        [1] = new(2, 1, TvTestData.Now.AddDays(-5), TvTestData.Now.AddDays(-365), TvTestData.Now),
                    },
                    []),
                [4] = Unverified,
            },
        });

        await Workflow(stores, gatherer, progress)
            .RunAsync();

        var run = Assert.Single(stores.Runs);
        Assert.Equal(RankingRunStatus.Completed, run.Status);
        Assert.NotNull(run.SeasonDiagnostics);
        var seasons = stores.Seasons[run.RunId];
        var series = stores.Snapshots[run.RunId];

        Assert.Equal(inputs
                .SelectMany(i => i.Episodes.Select(e => (i.Identity.SonarrId, e.SeasonNumber)))
                .Distinct()
                .Order(),
            seasons
                .Select(s => (s.SonarrId, s.SeasonNumber))
                .Order());

        Assert.All(seasons,
            s =>
            {
                Assert.Equal(run.PolicyVersion, s.PolicyVersion);
                Assert.Equal(TvTestData.Now, s.EvaluatedUtc);
                Assert.Equal(s.Files.Sum(f => f.SizeBytes), s.StoredBytes);
            });

        foreach (var input in inputs)
        {
            var id = input.Identity.SonarrId;

            AssertBytesBalance(input,
                series.Single(s => s.SonarrId == id),
                seasons
                    .Where(s => s.SonarrId == id)
                    .ToArray());
        }

        // Explicit bytes for the shared-file series: 500 + 1000 + (2000 + 700) owned, and file 30 counted once.
        Assert.Equal([500L, 1000L, 2700L],
            seasons
                .Where(s => s.SonarrId == 2)
                .Select(s => s.StoredBytes));

        Assert.Equal(5700, series.Single(s => s.SonarrId == 2).StoredBytes);

        // Season-only findings are on season rows and never on any series row.
        Assert.All(seasons.Where(s => s.SonarrId == 1),
            s =>
            {
                Assert.Contains(s.EligibilityFindings,
                    f => f.Code == SeasonFindingCodes.WatchSeasonNumberingUnverified);
                Assert.Contains(s.EligibilityFindings, f => f.Code == SeasonFindingCodes.WatchUnavailable);
                Assert.Null(s.EpisodePlays);
                Assert.Null(s.TotalScore);
            });

        Assert.All(series,
            s => Assert.DoesNotContain(s
                    .EligibilityFindings
                    .Concat(s.ProtectionFindings)
                    .Concat(s.ScoringFindings),
                f => f.Code.StartsWith("season-", StringComparison.Ordinal) ||
                     f.Code.StartsWith("watch-season-", StringComparison.Ordinal)));

        Assert.True(series.Single(s => s.SonarrId == 1).IsEligible);

        var shared = seasons
            .Where(s => s.SonarrId == 2)
            .ToDictionary(s => s.SeasonNumber);

        Assert.Contains(shared[1].EligibilityFindings, f => f.Code == SeasonFindingCodes.FileSpansSeasons);
        Assert.Contains(shared[2].EligibilityFindings, f => f.Code == SeasonFindingCodes.FileSpansSeasons);
        Assert.DoesNotContain(shared[0].EligibilityFindings, f => f.Code == SeasonFindingCodes.FileSpansSeasons);
        Assert.Contains(shared[0].ProtectionFindings, f => f.Code == SeasonFindingCodes.SpecialsProtected);
        Assert.All(shared.Values, s => Assert.Equal(0, s.EpisodePlays));
        Assert.Equal([23], shared[2].Files.Where(f => f.SizeBytes == 700).Select(f => f.EpisodeFileId));
        Assert.DoesNotContain(seasons.SelectMany(s => s.Files), f => f.EpisodeFileId == 30);

        var disagreeing = seasons
            .Where(s => s.SonarrId == 3)
            .ToDictionary(s => s.SeasonNumber);

        Assert.Contains(disagreeing[1].EligibilityFindings, f => f.Code == SeasonFindingCodes.FileSpansSeasons);
        Assert.DoesNotContain(disagreeing[2].EligibilityFindings, f => f.Code == SeasonFindingCodes.FileSpansSeasons);
        Assert.Equal(2, disagreeing[1].EpisodePlays);
        Assert.Equal(0, disagreeing[2].EpisodePlays);

        Assert.All(seasons.Where(s => s.SonarrId == 4),
            s => Assert.Contains(s.EligibilityFindings, f => f.Code == SeasonFindingCodes.SeriesTypeUnsupported));

        Assert.Contains(progress.Reports,
            p => p.Phase == TvRankingProgressPhase.EvaluatingSeasons && p.TotalItems == inputs.Length);

        // The page shows the phase number as "Phase n of total", so the workflow must never report a lower number later.
        var phases = progress
            .Reports
            .Select(p => (int)p.Phase)
            .ToArray();

        Assert.Equal(phases.Order(), phases);

        Assert.Equal(shared[2], await stores.GetSeasonSnapshotAsync(run.RunId, 2, 2));
    }

    [Fact]
    public async Task SeasonCandidatesOffWriteNoSeasonRowsAndLeaveTheSeriesRankingIdentical()
    {
        SeriesScoringInput[] rich = [TvTestData.SeasonInput(), SharedFileInput(), DisagreeingFileInput()];

        // The same series with nothing season-related: no series type and no Sonarr file season numbers.
        var plain = rich
            .Select(i => i with
            {
                SeriesType = null,
                Files = i
                    .Files
                    .Select(f => f with
                    {
                        SeasonNumber = null,
                    })
                    .ToArray(),
            })
            .ToArray();

        var seasonWatch = new Dictionary<int, TvSeasonWatch>
        {
            [1] = Unverified,
            [2] = Zero,
            [3] = Zero,
        };

        var off = new TvMemoryStores();
        var offProgress = new RecordingProgress();

        await Workflow(off,
                new(new(rich, [])
                {
                    SeasonWatch = seasonWatch,
                }),
                offProgress)
            .RunAsync();

        var none = new TvMemoryStores();

        await Workflow(none, new(new(plain, [])), new RecordingProgress())
            .RunAsync();

        var on = new TvMemoryStores
        {
            Policy = new()
            {
                Season = SeasonsOnSettings,
            },
        };

        await Workflow(on,
                new(new(rich, [])
                {
                    SeasonWatch = seasonWatch,
                }),
                new RecordingProgress())
            .RunAsync();

        var offRun = Assert.Single(off.Runs);
        Assert.Null(offRun.SeasonDiagnostics);
        Assert.Empty(off.Seasons);
        Assert.Empty(await off.GetSeasonSnapshotsAsync(offRun.RunId));
        Assert.DoesNotContain(offProgress.Reports, p => p.Phase == TvRankingProgressPhase.EvaluatingSeasons);

        var offJson = JsonSerializer.Serialize(off.Snapshots[offRun.RunId]);
        Assert.Equal(JsonSerializer.Serialize(none.Snapshots[Assert.Single(none.Runs).RunId]), offJson);

        // Turning seasons on adds season rows but changes no series row.
        var onRun = Assert.Single(on.Runs);
        Assert.NotEmpty(on.Seasons[onRun.RunId]);
        Assert.Equal(offJson, JsonSerializer.Serialize(on.Snapshots[onRun.RunId]));
    }

    [Fact]
    public async Task RealPipelineRanksSeasonsOnlyWhileSeasonCandidatesAreOn()
    {
        var off = await RunRealPipelineAsync(false);
        var on = await RunRealPipelineAsync(true);

        Assert.Equal(0, off.Tautulli.ChildrenCalls);
        Assert.Empty(off.Stores.Seasons);
        Assert.Null(Assert.Single(off.Stores.Runs).SeasonDiagnostics);

        var onRun = Assert.Single(on.Stores.Runs);
        Assert.Equal(RankingRunStatus.Completed, onRun.Status);
        Assert.Equal(3, on.Tautulli.ChildrenCalls);
        Assert.NotNull(onRun.SeasonDiagnostics);

        var seasons = on.Stores.Seasons[onRun.RunId];
        Assert.Equal([1, 2], seasons.Select(s => s.SeasonNumber));
        Assert.Equal([2, 1], seasons.Select(s => s.EpisodePlays));
        Assert.Equal([1, 1], seasons.Select(s => s.DistinctViewers));
        Assert.All(seasons, s => Assert.Empty(s.EligibilityFindings));
        Assert.All(seasons, s => Assert.True(s.CanRecommend));
        Assert.Equal([1000L, 2000L], seasons.Select(s => s.StoredBytes));

        var series = Assert.Single(on.Stores.Snapshots[onRun.RunId]);
        Assert.Equal(3, series.EpisodePlays);

        Assert.Equal(JsonSerializer.Serialize(off.Stores.Snapshots[Assert.Single(off.Stores.Runs).RunId]),
            JsonSerializer.Serialize(on.Stores.Snapshots[onRun.RunId]));
    }

    [Fact]
    public async Task RealPipelineAppliesASeasonRuleToItsSeasonRowAndTheSeriesRowOnly()
    {
        var (stores, _) = await RunRealPipelineAsync(true,
            rule: new()
            {
                Id = Guid.NewGuid(),
                Kind = TvProtectionKind.Season,
                ExternalId = 101,
                SeasonNumber = 2,
                DisplayLabel = "Keep season 2",
                IsActive = true,
            });

        var run = Assert.Single(stores.Runs);
        var seasons = stores.Seasons[run.RunId];

        Assert.True(seasons[0].CanRecommend);
        Assert.Equal([new TvFinding(SeasonFindingCodes.ProtectedSeason, "Keep season 2")], seasons[1].ProtectionFindings);
        Assert.False(seasons[1].CanRecommend);

        var series = Assert.Single(stores.Snapshots[run.RunId]);
        Assert.True(series.IsProtected);
        Assert.Contains(series.ProtectionFindings, f => f.Code == SeriesFindingCodes.SeriesHasProtectedSeason);
    }

    [Fact]
    public async Task ActiveSeriesModeReachesTheStoredSeasonRowsAndLeavesTheSeriesRowUnchanged()
    {
        // A continuing series whose season 2 also lists an unaired episode with no file.
        var input = TvTestData.SeasonInput() with
        {
            Lifecycle = SeriesLifecycle.Continuing,
            Episodes = [.. TvTestData.SeasonInput().Episodes, new(5, 2, 3, TvTestData.Now.AddDays(10), null)],
        };

        async Task<(IReadOnlyList<TvSeasonRankingItem> Seasons, TvRankingItem Series)> RunAsync(bool modeOn)
        {
            var stores = new TvMemoryStores
            {
                Policy = new()
                {
                    Season = SeasonsOnSettings with
                    {
                        SeasonCandidatesInActiveSeries = modeOn,
                    },
                },
            };

            var gatherer = new SeasonGatherer(new([input], [])
            {
                SeasonWatch = new Dictionary<int, TvSeasonWatch>
                {
                    [1] = Zero,
                },
            });

            await Workflow(stores, gatherer, new RecordingProgress())
                .RunAsync();

            var run = Assert.Single(stores.Runs);
            Assert.Equal(RankingRunStatus.Completed, run.Status);

            return (stores.Seasons[run.RunId], Assert.Single(stores.Snapshots[run.RunId]));
        }

        var off = await RunAsync(false);
        var on = await RunAsync(true);

        Assert.All(off.Seasons,
            s => Assert.Contains(s.ProtectionFindings,
                f => f.Code == SeasonFindingCodes.SeriesProtectionPrefix + SeriesFindingCodes.ContinuingSeries));

        var seasons = on.Seasons.ToDictionary(s => s.SeasonNumber);
        Assert.Empty(seasons[1].ProtectionFindings);
        Assert.True(seasons[1].CanRecommend);

        Assert.Equal([SeasonFindingCodes.HasUnaired, SeasonFindingCodes.Latest],
            seasons[2]
                .ProtectionFindings
                .Select(f => f.Code)
                .Order(StringComparer.Ordinal));

        Assert.Contains(on.Series.ProtectionFindings, f => f.Code == SeriesFindingCodes.ContinuingSeries);
        Assert.Equal(JsonSerializer.Serialize(off.Series), JsonSerializer.Serialize(on.Series));
    }

    [Fact]
    public async Task RealPipelineKeepsANumberingMismatchOnTheSeasonRowsOnly()
    {
        var off = await RunRealPipelineAsync(false);
        var mismatch = await RunRealPipelineAsync(true, plexMissesAStoredEpisode: true);

        var run = Assert.Single(mismatch.Stores.Runs);
        Assert.Equal(RankingRunStatus.Completed, run.Status);
        Assert.True(mismatch.Tautulli.ChildrenCalls > 0);

        // A failed numbering check is a season finding, not a run source failure.
        Assert.DoesNotContain(run.Failures, f => f.Source == "Tautulli");

        var seasons = mismatch.Stores.Seasons[run.RunId];
        Assert.Equal([1, 2], seasons.Select(s => s.SeasonNumber));

        Assert.All(seasons,
            s =>
            {
                Assert.Contains(s.EligibilityFindings,
                    f => f.Code == SeasonFindingCodes.WatchSeasonNumberingUnverified);

                Assert.Null(s.EpisodePlays);
                Assert.False(s.CanRecommend);
            });

        // Both seasons are blocked by the numbering check alone; the two-season standard series adds no bytes.
        Assert.Equal(new TvSeasonDiagnostics(2, 0, 0, 0), run.SeasonDiagnostics);

        var series = Assert.Single(mismatch.Stores.Snapshots[run.RunId]);
        Assert.True(series.IsEligible);
        Assert.Equal(3, series.EpisodePlays);

        Assert.Equal(JsonSerializer.Serialize(off.Stores.Snapshots[Assert.Single(off.Stores.Runs).RunId]),
            JsonSerializer.Serialize(mismatch.Stores.Snapshots[run.RunId]));
    }

    private static async Task<(TvMemoryStores Stores, TvTautulliClient Tautulli)> RunRealPipelineAsync(
        bool seasons,
        bool plexMissesAStoredEpisode = false,
        TvProtectionRule? rule = null)
    {
        var stores = new TvMemoryStores();

        if (rule is not null)
            stores.Protections.Add(rule);

        if (seasons)
            stores.Policy = new()
            {
                Season = SeasonsOnSettings,
            };

        var sonarr = new TvSonarrClient
        {
            Series =
            [
                new()
                {
                    Id = 1,
                    TvdbId = 101,
                    Title = "Synthetic",
                    Status = "ended",
                    SeriesType = "standard",
                    Added = TvTestData.Now.AddYears(-2),
                },
            ],
            Episodes = TvTestData
                .SeasonEpisodes
                .Select((e, index) => new SonarrEpisode
                {
                    Id = index + 1,
                    SeriesId = 1,
                    SeasonNumber = e.Season,
                    EpisodeNumber = e.Episode,
                    AirDateUtc = YearAgo,
                    EpisodeFileId = 10 + index,
                    HasFile = true,
                })
                .ToArray(),
            Files = TvTestData
                .SeasonEpisodes
                .Select((e, index) => new SonarrEpisodeFile
                {
                    Id = 10 + index,
                    SeriesId = 1,
                    SeasonNumber = e.Season,
                    Size = e.Season * 500,
                    DateAdded = YearAgo,
                })
                .ToArray(),
        };

        var tautulli = new TvTautulliClient
        {
            Rows =
            [
                TvTestData.SeasonRow(1, 1, 1, daysAgo: 9),
                TvTestData.SeasonRow(2, 1, 2, daysAgo: 8),
                TvTestData.SeasonRow(3, 2, 2, daysAgo: 7),
            ],
        };

        tautulli.Shows[50] = TvTestData.Show();
        tautulli.AddShowChildren(50,
            plexMissesAStoredEpisode
                ? [(1, 1), (1, 2), (2, 1)]
                : TvTestData.SeasonEpisodes);

        var progress = new TvRankingProgressTracker();
        var clock = new FrozenClock(TvTestData.Now);

        var gatherer = new TvRankingInputGatherer(new SonarrInventoryProvider(sonarr),
            new TvMetadataProvider(new TvTmdbClient(), stores),
            new TvWatchAggregator(tautulli,
                stores,
                Options.Create(new TautulliOptions()),
                Options.Create(new SonarrOptions())),
            progress,
            new(),
            new FakeSeerrRequestHistoryProvider());

        await new TvRankingWorkflow(stores,
                stores,
                gatherer,
                stores,
                progress,
                clock,
                Storage(stores),
                new SeerrRequesterDirectory())
            .RunAsync();

        return (stores, tautulli);
    }

    [Fact]
    public void DiagnosticsCountNumberingOnlySharedFileOnlySingleSeasonOrDailyBytesAndOneEpisodePlays()
    {
        var policy = TvTestData.SeasonsOn;

        var singleSeason = TvTestData.SeasonInput(4) with
        {
            Episodes = [new(1, 0, 1, YearAgo, 51), new(2, 1, 1, YearAgo, 50)],
            Files = [new(50, 1000, YearAgo, 1), new(51, 300, YearAgo, 0)],
        };

        SeriesScoringInput[] inputs =
        [
            TvTestData.SeasonInput(), SharedOnlyInput(2), TvTestData.SeasonInput(3, "daily"), singleSeason,
            TvTestData.SeasonInput(5),
        ];

        var watch = new Dictionary<int, TvSeasonWatch>
        {
            [1] = Unverified,
            [2] = Zero,
            [3] = Zero,
            [4] = Zero,
            [5] = new(new Dictionary<int, SeasonWatchAggregate>
                {
                    [1] = new(3, 1, TvTestData.Now.AddDays(-200), TvTestData.Now.AddDays(-365), TvTestData.Now),
                    [2] = new(2, 2, TvTestData.Now.AddDays(-100), TvTestData.Now.AddDays(-365), TvTestData.Now),
                },
                [])
            {
                PlayedEpisodeCounts = new Dictionary<int, int>
                {
                    [1] = 1,
                    [2] = 2,
                },
            },
        };

        var result = Evaluate(inputs, watch, policy);

        Assert.Equal(new TvSeasonDiagnostics(2, 2, 6000 + 1300, 1), result.Diagnostics);
        Assert.True(result.Items.Single(s => s is { SonarrId: 5, SeasonNumber: 1 }).CanRecommend);
    }

    [Fact]
    public void NumberingOnlyCountIgnoresSeasonsWithAnotherBlocker()
    {
        var result = Evaluate([TvTestData.SeasonInput(seriesType: "anime"), SharedOnlyInput(2)],
            new Dictionary<int, TvSeasonWatch>
            {
                [1] = Unverified,
                [2] = Unverified,
            },
            TvTestData.SeasonsOn);

        Assert.Equal(0, result.Diagnostics.SeasonsNumberingOnly);
        Assert.Equal(0, result.Diagnostics.SeasonsSharedFileOnly);
    }

    [Theory]
    [InlineData("watch-history-unavailable", false)]
    [InlineData("watch-identity-unresolved", false)]
    [InlineData("watch-history-unavailable", true)]
    public void UnavailableSeriesHistoryIsCarriedToEverySeasonAndNeverBecomesZero(string code, bool omitSeasonWatch)
    {
        var input = TvTestData.SeasonInput() with
        {
            Watch = null,
            SourceFindings = [new(code, "Synthetic series watch finding.")],
        };

        var watch = omitSeasonWatch
            ? new Dictionary<int, TvSeasonWatch>()
            : new Dictionary<int, TvSeasonWatch>
            {
                [1] = TvSeasonWatch.Unavailable,
            };

        var result = Evaluate([input], watch, TvTestData.SeasonsOn);

        Assert.Equal(2, result.Items.Count);

        Assert.All(result.Items,
            s =>
            {
                Assert.Contains(s.EligibilityFindings, f => f.Code == code);
                Assert.Contains(s.EligibilityFindings, f => f.Code == SeasonFindingCodes.WatchUnavailable);
                Assert.Null(s.EpisodePlays);
                Assert.Null(s.DistinctViewers);
                Assert.Null(s.TotalScore);
                Assert.False(s.CanRecommend);
            });
    }

    [Fact]
    public void ZeroPlaysNeedAvailableSeasonActivityAndUseTheSeriesWindow()
    {
        var zero = Evaluate([TvTestData.SeasonInput()],
            new Dictionary<int, TvSeasonWatch>
            {
                [1] = Zero,
            },
            TvTestData.SeasonsOn);

        Assert.All(zero.Items,
            s =>
            {
                Assert.Equal(0, s.EpisodePlays);
                Assert.Equal(0, s.DistinctViewers);
                Assert.Null(s.LastWatchedUtc);

                Assert.Equal(TvTestData.SeasonInput()
                        .Watch!.WindowStartUtc,
                    s.WatchWindowStartUtc);

                Assert.True(s.CanRecommend);
            });

        var unverified = Evaluate([TvTestData.SeasonInput()],
            new Dictionary<int, TvSeasonWatch>
            {
                [1] = Unverified,
            },
            TvTestData.SeasonsOn);

        Assert.All(unverified.Items, s => Assert.Null(s.EpisodePlays));
    }

    [Fact]
    public async Task OverviewGroupsSeasonsBySeriesInSeasonOrderAndDropsSeasonsOfExcludedSeries()
    {
        var stores = new TvMemoryStores
        {
            Policy = new()
            {
                Season = SeasonsOnSettings,
            },
        };

        await Workflow(stores,
                new(new([TvTestData.SeasonInput(), SharedFileInput()], [])
                {
                    SeasonWatch = new Dictionary<int, TvSeasonWatch>
                    {
                        [1] = Zero,
                        [2] = Zero,
                    },
                }),
                new RecordingProgress())
            .RunAsync();

        // Stored in reverse order, so the grouping must sort by season itself.
        var runId = Assert.Single(stores.Runs).RunId;

        stores.Seasons[runId] = stores
            .Seasons[runId]
            .Reverse()
            .ToArray();

        var query = Query(stores);
        var full = await query.GetOverviewAsync();
        Assert.Equal([1, 2], full.Seasons.Keys.Order());
        Assert.Equal([1, 2], full.Seasons[1].Select(s => s.SeasonNumber));
        Assert.Equal([0, 1, 2], full.Seasons[2].Select(s => s.SeasonNumber));
        Assert.All(full.Seasons, p => Assert.All(p.Value, s => Assert.Equal(p.Key, s.SonarrId)));

        var excluded = await query.GetOverviewAsync(new HashSet<int> { 2 });
        Assert.Equal([1], excluded.Seasons.Keys);
        Assert.Equal([1, 2], excluded.Seasons[1].Select(s => s.SeasonNumber));
    }

    [Fact]
    public async Task OverviewHasNoSeasonsWhenTheRunRankedNone()
    {
        var stores = new TvMemoryStores();

        await Workflow(stores, new(new([TvTestData.SeasonInput()], [])), new RecordingProgress())
            .RunAsync();

        Assert.Empty((await Query(stores).GetOverviewAsync()).Seasons);
        Assert.Empty((await Query(new TvMemoryStores()).GetOverviewAsync()).Seasons);
    }

    [Fact]
    public async Task SonarrInventoryMapsSeriesTypeAndEpisodeFileSeasonNumbers()
    {
        var series = new SonarrSeries
        {
            Id = 1,
            Title = "Synthetic",
            Status = "ended",
            SeriesType = "daily",
            Added = YearAgo,
        };

        var client = new TvSonarrClient
        {
            Series = [series],
            Files =
            [
                new()
                {
                    Id = 10,
                    SeriesId = 1,
                    SeasonNumber = 2,
                    Size = 100,
                    DateAdded = YearAgo,
                },
                new()
                {
                    Id = 11,
                    SeriesId = 1,
                    Size = 200,
                    DateAdded = YearAgo,
                },
            ],
            Episodes =
            [
                new()
                {
                    Id = 1,
                    SeriesId = 1,
                    SeasonNumber = 2,
                    EpisodeNumber = 1,
                    EpisodeFileId = 10,
                    HasFile = true,
                },
                new()
                {
                    Id = 2,
                    SeriesId = 1,
                    SeasonNumber = 3,
                    EpisodeNumber = 1,
                    EpisodeFileId = 11,
                    HasFile = true,
                },
            ],
        };

        var input = (await new SonarrInventoryProvider(client).GetInputAsync(series, TvTestData.Now)).Input;

        Assert.True(input.InventoryComplete);
        Assert.Equal("daily", input.SeriesType);
        Assert.Equal(2, input.Files.Single(f => f.FileId == 10).SeasonNumber);
        Assert.Null(input.Files.Single(f => f.FileId == 11).SeasonNumber);

        var untypedSeries = new SonarrSeries
        {
            Id = 1,
            Title = "Synthetic",
            Status = "ended",
            Added = YearAgo,
        };

        var untyped = (await new SonarrInventoryProvider(client).GetInputAsync(untypedSeries, TvTestData.Now)).Input;

        Assert.Null(untyped.SeriesType);
    }

    private static TvSeasonRankingResult Evaluate(
        IReadOnlyList<SeriesScoringInput> inputs,
        IReadOnlyDictionary<int, TvSeasonWatch> watch,
        SeriesPolicy policy)
    {
        var evaluator = new SeriesEvaluator();

        return TvSeasonRanking.Evaluate(inputs
                .Select(i => evaluator.Evaluate(i, policy, [], TvTestData.Now))
                .ToArray(),
            watch,
            policy,
            [],
            TvTestData.Now);
    }

    /// <summary>
    ///     Season-owned bytes plus the bytes of every file no season owns, each once, equal the series bytes, and no
    ///     file is owned by two seasons.
    /// </summary>
    private static void AssertBytesBalance(
        SeriesScoringInput input,
        TvRankingItem series,
        IReadOnlyList<TvSeasonRankingItem> seasons)
    {
        var owned = seasons
            .SelectMany(s => s.Files)
            .Select(f => f.EpisodeFileId)
            .ToArray();

        Assert.Equal(owned.Length,
            owned
                .Distinct()
                .Count());

        var unowned = input
            .Files
            .DistinctBy(f => f.FileId)
            .Where(f => !owned.Contains(f.FileId))
            .Sum(f => f.SizeBytes);

        Assert.Equal(series.StoredBytes, seasons.Sum(s => s.StoredBytes) + unowned);
    }

    private static TvStorageRecommendationWorkflow Storage(TvMemoryStores stores) =>
        new(new NullTvStorageMeasurementProvider(), stores, stores, new FrozenClock(TvTestData.Now));

    private static TvRankingQueryService Query(TvMemoryStores stores) =>
        new(stores,
            stores,
            Storage(stores),
            new Scheduler(),
            new FakeSeerrRequestHistoryProvider(),
            new SeerrRequesterDirectory());

    private static TvRankingWorkflow Workflow(
        TvMemoryStores stores,
        SeasonGatherer gatherer,
        ITvRankingProgressReporter progress) =>
        new(stores,
            stores,
            gatherer,
            stores,
            progress,
            new FrozenClock(TvTestData.Now),
            Storage(stores),
            new SeerrRequesterDirectory());

    private sealed class SeasonGatherer(TvGatheringResult result) : ITvRankingInputGatherer
    {
        public Task<TvGatheringResult> GatherAsync(
            SeriesPolicy policy,
            DateTimeOffset now,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(result);
    }

    private sealed class RecordingProgress : ITvRankingProgressReporter
    {
        public List<TvRankingProgress> Reports { get; } = [];

        public TvRankingProgress? Current => Reports.LastOrDefault();

        public void Report(
            TvRankingProgressPhase phase,
            string phaseLabel,
            int currentItem = 0,
            int? totalItems = null) =>
            Reports.Add(new(phase, phaseLabel, currentItem, totalItems));

        public void Complete() { }
    }

    private sealed class Scheduler : IRankingScheduler
    {
        public Task TriggerManualRunAsync(CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }
}
