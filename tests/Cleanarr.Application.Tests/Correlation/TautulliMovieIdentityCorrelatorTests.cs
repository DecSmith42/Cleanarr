using Cleanarr.Application.Correlation;
using Cleanarr.Domain.Time;

namespace Cleanarr.Application.Tests.Correlation;

public sealed class TautulliMovieIdentityCorrelatorTests
{
    private static readonly DateTimeOffset NowUtc = new(2024, 6, 15, 0, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan FreshnessThreshold = TimeSpan.FromDays(7);

    private static SourceMovieReference Reference(int ratingKey, MovieSource source = MovieSource.Tautulli) =>
        new()
        {
            Source = source,
            SourceId = ratingKey.ToString(),
        };

    private static IMovieIdentityCorrelator CreateCorrelator(
        FakeTautulliClient tautulliClient,
        FakeMovieIdentityMappingCache cache,
        FakeKnownMovieCatalog? catalog = null,
        IClock? clock = null,
        TimeSpan? freshnessThreshold = null) =>
        new TautulliMovieIdentityCorrelator(tautulliClient,
            cache,
            catalog ?? new FakeKnownMovieCatalog([]),
            clock ?? new FrozenClock(NowUtc),
            freshnessThreshold ?? FreshnessThreshold);

    // --- Direct IDs -----------------------------------------------------

    [Fact]
    public async Task ResolveAsync_WithDirectTmdbGuid_ReturnsConfirmedIdentityAndCachesIt()
    {
        var client = new FakeTautulliClient();

        client.SetMetadata(100,
            new()
            {
                RatingKey = 100,
                MediaType = "movie",
                Title = "Test Movie",
                Year = 2020,
                Guids = ["imdb://tt1234567", "tmdb://603"],
            });

        var cache = new FakeMovieIdentityMappingCache();
        var correlator = CreateCorrelator(client, cache);

        var result = await correlator.ResolveAsync(Reference(100));

        Assert.Equal(CorrelationConfidence.Confirmed, result.Confidence);
        Assert.Equal(603, result.Identity!.TmdbId);
        Assert.Equal("tt1234567", result.Identity.ImdbId);
        Assert.Equal("100", result.Identity.PlexRatingKey);
        Assert.Equal(NowUtc, result.LastVerifiedUtc);
        Assert.Equal(1, cache.SaveCallCount);
        Assert.Equal(CorrelationConfidence.Confirmed, cache.SavedMappings[0].Confidence);
    }

    [Fact]
    public async Task ResolveAsync_ForRadarrSource_ThrowsNotSupported()
    {
        var correlator = CreateCorrelator(new(), new());

        await Assert.ThrowsAsync<NotSupportedException>(() =>
            correlator.ResolveAsync(Reference(1, MovieSource.Radarr)));
    }

    // --- GUID parsing -----------------------------------------------------

    [Fact]
    public async Task ResolveAsync_WithMalformedGuidsAmongValidOnes_IgnoresMalformedEntries()
    {
        var client = new FakeTautulliClient();

        client.SetMetadata(200,
            new()
            {
                RatingKey = 200,
                MediaType = "movie",
                Title = "Noisy Guids",
                Year = 2018,
                Guids = ["not-a-guid", "tmdb://abc", "tmdb://603", "imdb://12345", "imdb://tt1234567"],
            });

        var correlator = CreateCorrelator(client, new());

        var result = await correlator.ResolveAsync(Reference(200));

        Assert.Equal(CorrelationConfidence.Confirmed, result.Confidence);
        Assert.Equal(603, result.Identity!.TmdbId);
        Assert.Equal("tt1234567", result.Identity.ImdbId);
    }

    [Fact]
    public async Task ResolveAsync_WithOnlyMalformedGuidsAndNoCatalogMatch_IsUnresolved()
    {
        var client = new FakeTautulliClient();

        client.SetMetadata(201,
            new()
            {
                RatingKey = 201,
                MediaType = "movie",
                Title = "Unmatched",
                Year = 2018,
                Guids = ["not-a-guid", "tmdb://abc", "imdb://12345"],
            });

        var cache = new FakeMovieIdentityMappingCache();
        var correlator = CreateCorrelator(client, cache);

        var result = await correlator.ResolveAsync(Reference(201));

        Assert.Equal(CorrelationConfidence.Unresolved, result.Confidence);
        Assert.Null(result.Identity);
        Assert.Equal(0, cache.SaveCallCount);
    }

    [Fact]
    public async Task ResolveAsync_WithImdbOnlyGuid_ResolvesViaUniqueCatalogMatch()
    {
        var client = new FakeTautulliClient();

        client.SetMetadata(300,
            new()
            {
                RatingKey = 300,
                MediaType = "movie",
                Title = "Some Movie",
                Year = 2015,
                Guids = ["imdb://tt7654321"],
            });

        var catalog = new FakeKnownMovieCatalog([
            new()
            {
                Identity = new()
                {
                    TmdbId = 42,
                    ImdbId = "tt7654321",
                },
                Title = "Some Movie",
                Year = 2015,
            },
        ]);

        var correlator = CreateCorrelator(client, new(), catalog);

        var result = await correlator.ResolveAsync(Reference(300));

        Assert.Equal(CorrelationConfidence.Confirmed, result.Confidence);
        Assert.Equal(42, result.Identity!.TmdbId);
        Assert.Equal("tt7654321", result.Identity.ImdbId);
    }

    // --- Ambiguous/unique title-year fallback ------------------------------

    [Fact]
    public async Task ResolveAsync_WithNoGuidsAndUniqueTitleYearMatch_ReturnsLowConfidenceFallback()
    {
        var client = new FakeTautulliClient();

        client.SetMetadata(400,
            new()
            {
                RatingKey = 400,
                MediaType = "movie",
                Title = "The Great Movie!",
                Year = 2011,
                Guids = [],
            });

        var catalog = new FakeKnownMovieCatalog([
            new()
            {
                Identity = new()
                {
                    TmdbId = 99,
                },
                Title = "the great movie",
                Year = 2011,
            },
            new()
            {
                Identity = new()
                {
                    TmdbId = 7,
                },
                Title = "a different movie",
                Year = 2011,
            },
        ]);

        var cache = new FakeMovieIdentityMappingCache();
        var correlator = CreateCorrelator(client, cache, catalog);

        var result = await correlator.ResolveAsync(Reference(400));

        Assert.Equal(CorrelationConfidence.LowConfidenceFallback, result.Confidence);
        Assert.Equal(99, result.Identity!.TmdbId);
        Assert.Equal(1, cache.SaveCallCount);
        Assert.Equal(CorrelationConfidence.LowConfidenceFallback, cache.SavedMappings[0].Confidence);
    }

    [Fact]
    public async Task ResolveAsync_WithNoGuidsAndAmbiguousTitleYearMatch_IsUnresolved()
    {
        var client = new FakeTautulliClient();

        client.SetMetadata(401,
            new()
            {
                RatingKey = 401,
                MediaType = "movie",
                Title = "Duplicate Title",
                Year = 2010,
                Guids = [],
            });

        var catalog = new FakeKnownMovieCatalog([
            new()
            {
                Identity = new()
                {
                    TmdbId = 1,
                },
                Title = "Duplicate Title",
                Year = 2010,
            },
            new()
            {
                Identity = new()
                {
                    TmdbId = 2,
                },
                Title = "duplicate title",
                Year = 2010,
            },
        ]);

        var cache = new FakeMovieIdentityMappingCache();
        var correlator = CreateCorrelator(client, cache, catalog);

        var result = await correlator.ResolveAsync(Reference(401));

        Assert.Equal(CorrelationConfidence.Unresolved, result.Confidence);
        Assert.Null(result.Identity);
        Assert.Equal(0, cache.SaveCallCount);
    }

    [Fact]
    public async Task ResolveAsync_WithNoGuidsAndNoTitleYearMatch_IsUnresolved()
    {
        var client = new FakeTautulliClient();

        client.SetMetadata(402,
            new()
            {
                RatingKey = 402,
                MediaType = "movie",
                Title = "Nothing Like It",
                Year = 2010,
                Guids = [],
            });

        var correlator = CreateCorrelator(client, new(), new([]));

        var result = await correlator.ResolveAsync(Reference(402));

        Assert.Equal(CorrelationConfidence.Unresolved, result.Confidence);
    }

    // --- Cache hits/misses/staleness ---------------------------------------

    [Fact]
    public async Task ResolveAsync_WithFreshCachedMapping_ReturnsCachedResultWithoutCallingTautulli()
    {
        var client = new FakeTautulliClient();
        var cache = new FakeMovieIdentityMappingCache();
        var reference = Reference(500);

        cache.Seed(new()
        {
            Source = reference,
            Identity = new()
            {
                TmdbId = 55,
            },
            Confidence = CorrelationConfidence.Confirmed,
            LastVerifiedUtc = NowUtc - TimeSpan.FromDays(1),
        });

        var correlator = CreateCorrelator(client, cache);

        var result = await correlator.ResolveAsync(reference);

        Assert.Equal(CorrelationConfidence.Confirmed, result.Confidence);
        Assert.Equal(55, result.Identity!.TmdbId);
        Assert.Equal(0, client.CallCount);
        Assert.Equal(0, cache.SaveCallCount);
    }

    [Fact]
    public async Task ResolveAsync_WithStaleCachedMapping_RevalidatesAgainstTautulli()
    {
        var client = new FakeTautulliClient();

        client.SetMetadata(501,
            new()
            {
                RatingKey = 501,
                MediaType = "movie",
                Title = "Refreshed",
                Year = 2019,
                Guids = ["tmdb://909"],
            });

        var cache = new FakeMovieIdentityMappingCache();
        var reference = Reference(501);

        cache.Seed(new()
        {
            Source = reference,
            Identity = new()
            {
                TmdbId = 55,
            },
            Confidence = CorrelationConfidence.Confirmed,
            LastVerifiedUtc = NowUtc - FreshnessThreshold - TimeSpan.FromDays(1),
        });

        var correlator = CreateCorrelator(client, cache);

        var result = await correlator.ResolveAsync(reference);

        Assert.Equal(1, client.CallCount);
        Assert.Equal(909, result.Identity!.TmdbId);
        Assert.Equal(1, cache.SaveCallCount);
    }

    [Fact]
    public async Task ResolveAsync_WithCachedMappingMissingLastVerifiedUtc_IsTreatedAsStale()
    {
        var client = new FakeTautulliClient();

        client.SetMetadata(502,
            new()
            {
                RatingKey = 502,
                MediaType = "movie",
                Title = "No Verification Timestamp",
                Year = 2019,
                Guids = ["tmdb://12"],
            });

        var cache = new FakeMovieIdentityMappingCache();
        var reference = Reference(502);

        cache.Seed(new()
        {
            Source = reference,
            Identity = new()
            {
                TmdbId = 55,
            },
            Confidence = CorrelationConfidence.Confirmed,
            LastVerifiedUtc = null,
        });

        var correlator = CreateCorrelator(client, cache);

        var result = await correlator.ResolveAsync(reference);

        Assert.Equal(1, client.CallCount);
        Assert.Equal(12, result.Identity!.TmdbId);
    }

    [Fact]
    public async Task ResolveAsync_WithNoCachedMapping_CallsTautulliAndSavesResult()
    {
        var client = new FakeTautulliClient();

        client.SetMetadata(503,
            new()
            {
                RatingKey = 503,
                MediaType = "movie",
                Title = "Brand New",
                Year = 2022,
                Guids = ["tmdb://5"],
            });

        var cache = new FakeMovieIdentityMappingCache();
        var correlator = CreateCorrelator(client, cache);

        await correlator.ResolveAsync(Reference(503));

        Assert.Equal(1, cache.TryGetCallCount);
        Assert.Equal(1, client.CallCount);
        Assert.Equal(1, cache.SaveCallCount);
    }

    // --- Duplicate rating keys ------------------------------------------

    [Fact]
    public async Task ResolveManyAsync_WithDuplicateReferences_CallsTautulliOnlyOnce()
    {
        var client = new FakeTautulliClient();

        client.SetMetadata(600,
            new()
            {
                RatingKey = 600,
                MediaType = "movie",
                Title = "Watched Many Times",
                Year = 2021,
                Guids = ["tmdb://77"],
            });

        var correlator = CreateCorrelator(client, new());

        var references = Enumerable
            .Range(0, 5)
            .Select(_ => Reference(600))
            .ToList();

        var results = await correlator.ResolveManyAsync(references);

        Assert.Equal(1, client.CallCount);
        Assert.Single(results);
        Assert.Equal(77, results[Reference(600)].Identity!.TmdbId);
    }

    [Fact]
    public async Task ResolveAsync_WithConcurrentDuplicateCalls_DeDuplicatesInFlightMetadataFetch()
    {
        var client = new FakeTautulliClient();
        var gate = new TaskCompletionSource();

        client.SetHandler(700,
            async ct =>
            {
                await gate
                    .Task
                    .WaitAsync(ct)
                    .ConfigureAwait(false);

                return new()
                {
                    RatingKey = 700,
                    MediaType = "movie",
                    Title = "Concurrent",
                    Year = 2023,
                    Guids = ["tmdb://88"],
                };
            });

        var correlator = CreateCorrelator(client, new());
        var reference = Reference(700);

        var tasks = Enumerable
            .Range(0, 5)
            .Select(_ => correlator.ResolveAsync(reference))
            .ToList();

        gate.SetResult();
        var results = await Task.WhenAll(tasks);

        Assert.Equal(1, client.CallCount);
        Assert.All(results, r => Assert.Equal(88, r.Identity!.TmdbId));
    }

    // --- Cancellation -----------------------------------------------------

    [Fact]
    public async Task ResolveAsync_WithCancelledToken_PropagatesCancellationInsteadOfUnresolved()
    {
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        var cache = new FakeMovieIdentityMappingCache
        {
            BeforeTryGet = ct => Task.FromCanceled(ct),
        };

        var correlator = CreateCorrelator(new(), cache);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            correlator.ResolveAsync(Reference(800), cts.Token));
    }

    [Fact]
    public async Task ResolveAsync_WithCancellationDuringMetadataFetch_PropagatesCancellation()
    {
        var client = new FakeTautulliClient();

        client.SetHandler(801,
            async ct =>
            {
                await Task
                    .Delay(Timeout.Infinite, ct)
                    .ConfigureAwait(false);

                throw new InvalidOperationException("Unreachable.");
            });

        var correlator = CreateCorrelator(client, new());
        using var cts = new CancellationTokenSource();

        var resolveTask = correlator.ResolveAsync(Reference(801), cts.Token);
        await cts.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => resolveTask);
    }

    // --- Independent lookup failures ---------------------------------------

    [Fact]
    public async Task ResolveManyAsync_WithOneFailingLookup_StillResolvesOthersIndependently()
    {
        var client = new FakeTautulliClient();
        client.SetFailure(900, new InvalidOperationException("Tautulli unreachable."));

        client.SetMetadata(901,
            new()
            {
                RatingKey = 901,
                MediaType = "movie",
                Title = "Healthy Lookup",
                Year = 2017,
                Guids = ["tmdb://33"],
            });

        var correlator = CreateCorrelator(client, new());

        var results = await correlator.ResolveManyAsync([Reference(900), Reference(901)]);

        Assert.Equal(CorrelationConfidence.Unresolved, results[Reference(900)].Confidence);
        Assert.Equal(CorrelationConfidence.Confirmed, results[Reference(901)].Confidence);
        Assert.Equal(33, results[Reference(901)].Identity!.TmdbId);
    }

    [Fact]
    public async Task ResolveAsync_WithFailingTautulliLookup_ReturnsUnresolvedConservatively()
    {
        var client = new FakeTautulliClient();
        client.SetFailure(902, new HttpRequestException("Tautulli is down."));
        var cache = new FakeMovieIdentityMappingCache();
        var correlator = CreateCorrelator(client, cache);

        var result = await correlator.ResolveAsync(Reference(902));

        Assert.Equal(CorrelationConfidence.Unresolved, result.Confidence);
        Assert.Equal(0, cache.SaveCallCount);
    }

    [Fact]
    public async Task ResolveAsync_WhenLookupTimesOutWithoutCallerCancellation_ReturnsUnresolved()
    {
        var client = new FakeTautulliClient();

        // What HttpClient throws when its own timeout elapses: a cancellation the caller did not ask for.
        client.SetFailure(903, new TaskCanceledException("The request was canceled due to the configured timeout."));
        var cache = new FakeMovieIdentityMappingCache();
        var correlator = CreateCorrelator(client, cache);

        var result = await correlator.ResolveAsync(Reference(903));

        Assert.Equal(CorrelationConfidence.Unresolved, result.Confidence);
        Assert.Equal(0, cache.SaveCallCount);
    }

    [Fact]
    public async Task ResolveManyAsync_WithOneTimedOutLookup_StillResolvesOthers()
    {
        var client = new FakeTautulliClient();
        client.SetFailure(904, new TaskCanceledException("Timed out."));

        client.SetMetadata(905,
            new()
            {
                RatingKey = 905,
                MediaType = "movie",
                Title = "Healthy Lookup",
                Year = 2018,
                Guids = ["tmdb://34"],
            });

        var correlator = CreateCorrelator(client, new());

        var results = await correlator.ResolveManyAsync([Reference(904), Reference(905)]);

        Assert.Equal(CorrelationConfidence.Unresolved, results[Reference(904)].Confidence);
        Assert.Equal(34, results[Reference(905)].Identity!.TmdbId);
    }

    [Fact]
    public async Task ResolveManyAsync_WithCancelledToken_PropagatesCancellation()
    {
        var client = new FakeTautulliClient();

        foreach (var ratingKey in Enumerable.Range(910, 10))
            client.SetHandler(ratingKey,
                async ct =>
                {
                    await Task
                        .Delay(Timeout.Infinite, ct)
                        .ConfigureAwait(false);

                    throw new InvalidOperationException("Unreachable.");
                });

        var correlator = CreateCorrelator(client, new());
        using var cts = new CancellationTokenSource();

        var resolveTask = correlator.ResolveManyAsync(Enumerable
                .Range(910, 10)
                .Select(ratingKey => Reference(ratingKey))
                .ToList(),
            cts.Token);

        await cts.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => resolveTask);
    }

    [Fact]
    public async Task ResolveManyAsync_WithManyReferences_NeverExceedsConcurrencyLimit()
    {
        var client = new FakeTautulliClient();
        var inFlight = 0;
        var maxInFlight = 0;
        var keys = Enumerable
            .Range(1000, 40)
            .ToList();

        foreach (var ratingKey in keys)
            client.SetHandler(ratingKey,
                async _ =>
                {
                    var current = Interlocked.Increment(ref inFlight);
                    InterlockedMax(ref maxInFlight, current);

                    await Task
                        .Delay(TimeSpan.FromMilliseconds(10))
                        .ConfigureAwait(false);

                    Interlocked.Decrement(ref inFlight);

                    return new()
                    {
                        RatingKey = ratingKey,
                        MediaType = "movie",
                        Title = $"Movie {ratingKey}",
                        Year = 2020,
                        Guids = [$"tmdb://{ratingKey}"],
                    };
                });

        var correlator = CreateCorrelator(client, new());

        var results = await correlator.ResolveManyAsync(keys
            .Select(ratingKey => Reference(ratingKey))
            .ToList());

        Assert.Equal(keys.Count, results.Count);
        Assert.Equal(keys.Count, client.CallCount);
        Assert.InRange(maxInFlight, 1, IMovieIdentityCorrelator.MaxConcurrentResolutions);
    }

    private static void InterlockedMax(ref int target, int value)
    {
        var current = Volatile.Read(ref target);

        while (value > current)
        {
            var observed = Interlocked.CompareExchange(ref target, value, current);

            if (observed == current)
                return;

            current = observed;
        }
    }

    // --- Constructor guards --------------------------------------------

    [Fact]
    public void Constructor_WithNonPositiveFreshnessThreshold_Throws() =>
        Assert.Throws<ArgumentOutOfRangeException>(() => new TautulliMovieIdentityCorrelator(new FakeTautulliClient(),
            new FakeMovieIdentityMappingCache(),
            new FakeKnownMovieCatalog([]),
            new FrozenClock(NowUtc),
            TimeSpan.Zero));

    [Fact]
    public async Task ResolveAsync_WithNullReference_Throws()
    {
        var correlator = CreateCorrelator(new(), new());

        await Assert.ThrowsAsync<ArgumentNullException>(() => correlator.ResolveAsync(null!));
    }
}
