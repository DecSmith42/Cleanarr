using Cleanarr.Application.Television;
using Cleanarr.Domain.Television;
using Cleanarr.Sonarr;
using Cleanarr.Tautulli;
using Microsoft.Extensions.Options;

namespace Cleanarr.Application.Tests.Television;

public sealed class TvProviderTests
{
    private static TvWatchAggregator Watch(
        TvTautulliClient client,
        TvMemoryStores? stores = null,
        string tautulliUrl = "http://synthetic.invalid/tautulli") =>
        new(client,
            stores ?? new(),
            Options.Create(new TautulliOptions
            {
                BaseUrl = tautulliUrl,
            }),
            Options.Create(new SonarrOptions
            {
                BaseUrl = "http://synthetic.invalid/sonarr",
            }));

    [Fact]
    public async Task EpisodeRowsDeduplicateAndAggregateAllShowKeysByStableSeries()
    {
        var first = TvTestData.Row(1, user: 1, daysAgo: 3);

        var client = new TvTautulliClient
        {
            Rows = [first, first, TvTestData.Row(2, user: 1, daysAgo: 2), TvTestData.Row(3, 51, 2)],
        };

        client.Shows[50] = TvTestData.Show();
        client.Shows[51] = TvTestData.Show(51);

        var result = await Watch(client)
            .GatherAsync([TvTestData.Input()], new(), TvTestData.Now);

        var aggregate = result.Aggregates[1];
        Assert.Equal(3, aggregate.EpisodePlays);
        Assert.Equal(2, aggregate.DistinctViewers);
        Assert.Equal(TvTestData.Now.AddDays(-1), aggregate.LastWatchedUtc);
        Assert.Empty(result.Failures);

        // Design 09 §4.5: the same correlation gives the series the accounts that played it, for the requester rule.
        Assert.Equal([1L, 2L], result.ViewerAccounts[1].Order());
        Assert.Empty(result.UnattributedPlaySonarrIds);
    }

    /// <summary>
    ///     Tautulli's built-in Local user (<c>user_id</c> 0) is never a requester's account: its play is not a viewing
    ///     account and marks the series unattributed, while the play aggregate still counts it.
    /// </summary>
    [Fact]
    public async Task LocalUserPlayIsNotAViewingAccountAndMarksTheSeriesUnattributed()
    {
        var client = new TvTautulliClient
        {
            Rows = [TvTestData.Row(1, user: 0, daysAgo: 3), TvTestData.Row(2, user: 4, daysAgo: 2)],
        };

        client.Shows[50] = TvTestData.Show();

        var result = await Watch(client)
            .GatherAsync([TvTestData.Input(), TvTestData.Input(2)], new(), TvTestData.Now);

        Assert.Equal(2, result.Aggregates[1].EpisodePlays);
        Assert.Equal([4L], result.ViewerAccounts[1]);
        Assert.Equal([1], result.UnattributedPlaySonarrIds);
        Assert.Empty(result.ViewerAccounts[2]);
    }

    [Fact]
    public async Task UniqueTvdbAndImdbResolveWhenUnmatchedTmdbNamespaceIsAmbiguous()
    {
        var client = new TvTautulliClient
        {
            Rows = [TvTestData.Row(1)],
        };

        client.Shows[50] = new()
        {
            RatingKey = 50,
            MediaType = "show",
            Guids = ["imdb://tt1001", "tmdb://201", "tmdb://202", "tmdb://203", "tvdb://101"],
        };

        var input = TvTestData.Input() with
        {
            Identity = TvTestData.Input()
                    .Identity with
                {
                    TmdbId = null,
                },
        };

        var result = await Watch(client)
            .GatherAsync([input], new(), TvTestData.Now);

        Assert.Equal(1, result.Aggregates[1].EpisodePlays);
        Assert.Empty(result.Findings);
        Assert.Empty(result.Failures);
    }

    [Fact]
    public async Task CompleteEmptyHistoryIsExplicitZeroButUnavailableIsUnknown()
    {
        var client = new TvTautulliClient();

        var result = await Watch(client)
            .GatherAsync([TvTestData.Input()], new(), TvTestData.Now);

        Assert.Equal(0, result.Aggregates[1].EpisodePlays);
        Assert.Null(result.Aggregates[1].LastWatchedUtc);
        client.Failure = new HttpRequestException("SECRET_URI");

        result = await Watch(client)
            .GatherAsync([TvTestData.Input()], new(), TvTestData.Now);

        Assert.Empty(result.Aggregates);
        Assert.Single(result.Findings);
        Assert.DoesNotContain("SECRET_URI", result.Failures[0].ErrorMessage);
    }

    [Fact]
    public async Task UnboundOrphanHistoryDoesNotDiscardKnownLibraryAggregates()
    {
        var client = new TvTautulliClient
        {
            Rows = [TvTestData.Row(1), TvTestData.Row(2, 99, grandparentTitle: "Removed from Plex")],
        };

        client.Shows[50] = TvTestData.Show();

        var result = await Watch(client)
            .GatherAsync([TvTestData.Input(), TvTestData.Input(2)], new(), TvTestData.Now);

        Assert.Equal(1, result.Aggregates[1].EpisodePlays);
        Assert.Equal(0, result.Aggregates[2].EpisodePlays);
        Assert.Empty(result.Findings);
        Assert.Single(result.Failures);

        // Viewer accounts exist for exactly the series with watch data; a series with no plays has an empty set.
        Assert.Equal(result.Aggregates.Keys.Order(), result.ViewerAccounts.Keys.Order());
        Assert.Empty(result.ViewerAccounts[2]);
    }

    [Fact]
    public async Task LegacyEpisodeGuidResolvesWhenShowMetadataIsUnavailable()
    {
        var client = new TvTautulliClient
        {
            Rows = [TvTestData.Row(1, guid: "com.plexapp.agents.thetvdb://101/1/1?lang=en")],
        };

        var result = await Watch(client)
            .GatherAsync([TvTestData.Input()], new(), TvTestData.Now);

        Assert.Equal(1, result.Aggregates[1].EpisodePlays);
        Assert.Empty(result.Findings);
        Assert.Empty(result.Failures);
    }

    [Fact]
    public async Task OrphanHistoryTitleBoundsTheUnresolvedSeries()
    {
        var client = new TvTautulliClient
        {
            Rows =
            [
                TvTestData.Row(1,
                    grandparentTitle: TvTestData.Input()
                        .Title),
            ],
        };

        var result = await Watch(client)
            .GatherAsync([TvTestData.Input(), TvTestData.Input(2)], new(), TvTestData.Now);

        Assert.False(result.Aggregates.ContainsKey(1));
        Assert.Equal(0, result.Aggregates[2].EpisodePlays);
        Assert.Single(result.Findings);
        Assert.Contains(1, result.Findings.Keys);
        Assert.Single(result.Failures);
    }

    [Fact]
    public async Task UnexpectedWatchFailurePropagatesInsteadOfBecomingAnUnavailableSource()
    {
        var client = new TvTautulliClient
        {
            Failure = new NullReferenceException("Unexpected implementation failure."),
        };

        await Assert.ThrowsAsync<NullReferenceException>(() => Watch(client)
            .GatherAsync([TvTestData.Input()], new(), TvTestData.Now));
    }

    [Fact]
    public async Task ConflictingIdentityBoundsAffectedSeriesWithoutDiscardingSuccessfulOtherSeries()
    {
        var client = new TvTautulliClient
        {
            Rows = [TvTestData.Row(1)],
        };

        client.Shows[50] = new()
        {
            RatingKey = 50,
            MediaType = "show",
            Guids = ["tmdb://201", "tvdb://999"],
        };

        var result = await Watch(client)
            .GatherAsync([TvTestData.Input(), TvTestData.Input(2)], new(), TvTestData.Now);

        Assert.False(result.Aggregates.ContainsKey(1));
        Assert.Equal(0, result.Aggregates[2].EpisodePlays);
    }

    [Fact]
    public async Task StableShowOutsideLibraryDoesNotContaminateItsNoPlays()
    {
        var client = new TvTautulliClient
        {
            Rows = [TvTestData.Row(1)],
        };

        client.Shows[50] = TvTestData.Show(tmdbId: 999);

        var result = await Watch(client)
            .GatherAsync([TvTestData.Input()], new(), TvTestData.Now);

        Assert.Equal(0, result.Aggregates[1].EpisodePlays);
        Assert.Empty(result.Findings);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" ")]
    public async Task ImdbOnlyHistoryCannotExcludeSeriesWithoutKnownImdbIdentity(string? imdbId)
    {
        var client = new TvTautulliClient
        {
            Rows = [TvTestData.Row(1)],
        };

        client.Shows[50] = new()
        {
            RatingKey = 50,
            MediaType = "show",
            Guids = ["imdb://tt9999"],
        };

        var unknownNamespace = TvTestData.Input() with
        {
            Identity = TvTestData.Input()
                    .Identity with
                {
                    ImdbId = imdbId,
                },
        };

        var result = await Watch(client)
            .GatherAsync([unknownNamespace, TvTestData.Input(2)], new(), TvTestData.Now);

        Assert.False(result.Aggregates.ContainsKey(1));
        Assert.Contains(1, result.Findings.Keys);
        Assert.Equal(0, result.Aggregates[2].EpisodePlays);
    }

    [Fact]
    public async Task ConflictingNamespaceValuesCannotHideAnyPotentiallyAffectedSeries()
    {
        var client = new TvTautulliClient
        {
            Rows = [TvTestData.Row(1)],
        };

        client.Shows[50] = new()
        {
            RatingKey = 50,
            MediaType = "show",
            Guids = ["tvdb://101", "tvdb://102", "tmdb://201"],
        };

        var result = await Watch(client)
            .GatherAsync([TvTestData.Input(), TvTestData.Input(2)], new(), TvTestData.Now);

        Assert.Empty(result.Aggregates);
        Assert.Equal(2, result.Findings.Count);
        Assert.Single(result.Failures);
    }

    [Fact]
    public async Task UtcWindowIncludesExactBoundaryExcludesOldAndFutureRows()
    {
        var client = new TvTautulliClient
        {
            Rows = [TvTestData.Row(1, daysAgo: 365), TvTestData.Row(2, daysAgo: 366), TvTestData.Row(3, daysAgo: -1)],
        };

        client.Shows[50] = TvTestData.Show();

        var result = await Watch(client)
            .GatherAsync([TvTestData.Input()], new(), TvTestData.Now);

        Assert.Equal(1, result.Aggregates[1].EpisodePlays);
        Assert.Equal(TvTestData.Now.AddDays(-365), result.Aggregates[1].LastWatchedUtc);
    }

    [Fact]
    public async Task CachedLocalMappingsAreSourceInstanceScopedAndRetainValidationTime()
    {
        var stores = new TvMemoryStores();

        var client = new TvTautulliClient
        {
            Rows = [TvTestData.Row(1)],
        };

        client.Shows[50] = TvTestData.Show();

        await Watch(client, stores)
            .GatherAsync([TvTestData.Input()], new(), TvTestData.Now);

        await Watch(client, stores)
            .GatherAsync([TvTestData.Input()], new(), TvTestData.Now.AddHours(1));

        Assert.Equal(1, client.MetadataCalls);

        Assert.Equal(TvTestData.Now,
            stores.Mappings.Single()
                .Value.ValidatedUtc);

        await Watch(client, stores, "http://other.invalid/tautulli")
            .GatherAsync([TvTestData.Input()], new(), TvTestData.Now);

        Assert.Equal(2, client.MetadataCalls);
        Assert.Equal(2, stores.Mappings.Count);
    }

    [Fact]
    public async Task SonarrMultiEpisodeFilesSpecialsAndUnmonitoredInputsStayWholeSeries()
    {
        var series = new SonarrSeries
        {
            Id = 1,
            Title = "Synthetic",
            Status = "ended",
            Added = TvTestData.Now.AddYears(-1),
        };

        var file = new SonarrEpisodeFile
        {
            Id = 10,
            SeriesId = 1,
            Size = 100,
            DateAdded = TvTestData.Now.AddDays(-1),
        };

        var client = new TvSonarrClient
        {
            Series = [series],
            Files = [file, file],
            Episodes =
            [
                new()
                {
                    Id = 1,
                    SeriesId = 1,
                    SeasonNumber = 0,
                    EpisodeNumber = 1,
                    EpisodeFileId = 10,
                    HasFile = true,
                    Monitored = false,
                },
                new()
                {
                    Id = 2,
                    SeriesId = 1,
                    SeasonNumber = 1,
                    EpisodeNumber = 1,
                    EpisodeFileId = 10,
                    HasFile = true,
                },
            ],
        };

        var input = (await new SonarrInventoryProvider(client).GetInputAsync(series, TvTestData.Now)).Input;
        Assert.True(input.InventoryComplete);
        Assert.Equal(100, input.StoredBytes);
        Assert.Equal(2, input.StoredEpisodeCount);
        Assert.Equal(TvTestData.Now.AddDays(-1), input.EffectiveAddedUtc);

        client.Files =
        [
            file,
            file with
            {
                Size = -1,
            },
        ];

        var incomplete = (await new SonarrInventoryProvider(client).GetInputAsync(series, TvTestData.Now)).Input;
        Assert.False(incomplete.InventoryComplete);
        Assert.NotEmpty(incomplete.SourceFindings);
    }

    [Fact]
    public async Task MetadataResolvesTvdbIncludesCreatorsCompleteCreditsAndPreservesCacheFreshness()
    {
        var client = new TvTmdbClient();
        var store = new TvMemoryStores();
        var provider = new TvMetadataProvider(client, store);

        var identity = TvTestData.Input()
                .Identity with
            {
                TmdbId = null,
            };

        var fetched = await provider.GetAsync(identity, TimeSpan.FromDays(7), TvTestData.Now);
        Assert.Contains(fetched.Credits, c => c.Role == SeriesCreditRole.Creator);
        Assert.Contains(fetched.Credits, c => c.Role == SeriesCreditRole.Writer);
        var cached = await provider.GetAsync(identity, TimeSpan.FromDays(7), TvTestData.Now.AddDays(1));
        Assert.Equal(TvTestData.Now, cached.FetchedUtc);
        Assert.Equal(1, client.DetailsCalls);
        await provider.GetAsync(identity, TimeSpan.FromDays(7), TvTestData.Now.AddDays(8));
        Assert.Equal(2, client.DetailsCalls);
    }

    [Fact]
    public async Task AmbiguousOrConflictingTvIdentityNeverReturnsMetadata()
    {
        var client = new TvTmdbClient
        {
            Results =
            [
                new()
                {
                    Id = 201,
                },
                new()
                {
                    Id = 202,
                },
            ],
        };

        var provider = new TvMetadataProvider(client, new TvMemoryStores());

        await Assert.ThrowsAsync<InvalidOperationException>(() => provider.GetAsync(TvTestData.Input()
                    .Identity with
                {
                    TmdbId = null,
                },
            TimeSpan.FromDays(7),
            TvTestData.Now));

        client.ExternalIds = new()
        {
            Id = 201,
            TvdbId = 999,
            ImdbId = "tt1001",
        };

        await Assert.ThrowsAsync<InvalidOperationException>(() => provider.GetAsync(TvTestData.Input()
                .Identity,
            TimeSpan.FromDays(7),
            TvTestData.Now));
    }

    [Fact]
    public async Task InventoryStatisticsCannotStandInForMissingFilesOrEpisodes()
    {
        var series = new SonarrSeries
        {
            Id = 1,
            Status = "ended",
            Statistics = new()
            {
                TotalEpisodeCount = 10,
                SizeOnDisk = 1000,
            },
        };

        var input = (await new SonarrInventoryProvider(new TvSonarrClient()).GetInputAsync(series, TvTestData.Now)).Input;
        Assert.False(input.InventoryComplete);
        Assert.NotEmpty(input.SourceFindings);
        Assert.Equal(0, input.StoredBytes);
    }

    [Fact]
    public async Task CancellationPropagatesInsteadOfBecomingNoPlays()
    {
        using var cancellation = new CancellationTokenSource();
        await cancellation.CancelAsync();

        var client = new TvTautulliClient
        {
            Failure = new OperationCanceledException(cancellation.Token),
        };

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Watch(client)
            .GatherAsync([TvTestData.Input()], new(), TvTestData.Now, cancellation.Token));
    }
}
