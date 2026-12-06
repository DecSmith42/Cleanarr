using System.Globalization;
using Cleanarr.Application.Television;
using Cleanarr.Domain.Television;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Cleanarr.Persistence.Tests;

/// <summary>
///     Design 09 §7 and §12.4: the <c>AddRequesterWatchSignal</c> migration and the load-time normalisation of movie and
///     series rule rows (README X7).
/// </summary>
public sealed class RequesterWatchPersistenceTests : IAsyncDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 12, 6, 10, 0, 0, TimeSpan.Zero);
    private static readonly long ThirtyDaysTicks = TimeSpan.FromDays(30).Ticks;

    /// <summary>The movie rule IDs every policy stored before design 09 holds.</summary>
    private static readonly string[] OldMovieRuleIds =
    [
        "critic-rating", "audience-rating", "time-since-last-watched", "total-plays", "distinct-viewers",
        "time-since-added", "storage-impact",
    ];

    /// <summary>The series rule IDs every policy stored before design 09 holds, in stored order.</summary>
    private static readonly string[] OldSeriesRuleIds =
    [
        "tv-audience-rating", "tv-episode-plays", "tv-distinct-viewers", "tv-watch-recency", "tv-time-since-added",
        "tv-storage-impact",
    ];

    private readonly FrozenClock _clock = new(Now);
    private readonly SqliteConnection _connection = new("Data Source=:memory:");
    private DbContextOptions<CleanarrDbContext>? _options;

    private DbContextOptions<CleanarrDbContext> Options =>
        _options ?? throw new InvalidOperationException("The database is not set up.");

    public async ValueTask DisposeAsync() =>
        await _connection.DisposeAsync();

    [Fact]
    public async Task Upgrade_FillsBothAgesWithThirtyDays_AndChangesNoRuleRow()
    {
        await StoreBeforeThisChangeAsync();

        await using var db = new CleanarrDbContext(Options);

        var movie = await db.ScoringPolicies.Include(p => p.RuleWeights).SingleAsync();
        Assert.Equal(ThirtyDaysTicks, movie.RequesterWatchMinimumRequestAgeTicks);
        Assert.Equal(OldMovieRuleIds.Order(), movie.RuleWeights.Select(w => w.RuleId).Order());

        var tv = await db.Set<TvPolicyEntity>().SingleAsync();
        Assert.Equal(ThirtyDaysTicks, tv.RequesterWatchMinimumRequestAgeTicks);
        Assert.Equal(OldSeriesRuleIds.Length, await db.Set<TvRuleWeightEntity>().CountAsync());
    }

    [Fact]
    public async Task MoviePolicyStoredBeforeThisChange_LoadsWithTheRuleDisabled_AndScoresAsBefore()
    {
        await StoreBeforeThisChangeAsync();

        await using var db = new CleanarrDbContext(Options);
        var definition = await new ScoringPolicyRepository(db, _clock).GetCurrentDefinitionAsync();

        Assert.Equal(1, definition.Policy.PolicyVersion);
        Assert.Equal(TimeSpan.FromDays(30), definition.Policy.RequesterWatchMinimumRequestAge);
        Assert.Equal(ScoringRuleIds.All.Order(), definition.RuleSettings.Select(s => s.RuleId).Order());
        ScoringPolicyDefinition.ValidateRuleSettings(definition.RuleSettings);

        var requester = Assert.Single(definition.RuleSettings, s => s.RuleId == ScoringRuleIds.RequesterUnwatched);
        Assert.False(requester.IsEnabled);
        Assert.Equal(1d, requester.Weight);

        // The same enabled weights as before, so the same score, and the requester rule is never evaluated.
        var enabled = definition
            .RuleSettings
            .Where(s => s.IsEnabled)
            .Select(s => new ScoringRuleWeight { RuleId = s.RuleId, Weight = s.Weight })
            .ToList();

        Assert.Equal(OldMovieRuleIds.Order(), enabled.Select(w => w.RuleId).Order());

        var aggregator = new ScoreAggregator([
            new CriticRatingScoringRule(), new AudienceRatingScoringRule(), new TimeSinceLastWatchedScoringRule(),
            new TotalPlaysScoringRule(), new DistinctViewersScoringRule(), new TimeSinceAddedScoringRule(),
            new StorageImpactScoringRule(), new RequesterUnwatchedScoringRule(),
        ]);

        var result = aggregator.Aggregate(MovieInput(), definition.Policy, enabled, Now);
        Assert.NotNull(result.Breakdown);
        Assert.DoesNotContain(result.Breakdown.Contributions, c => c.RuleId == ScoringRuleIds.RequesterUnwatched);

        var before = aggregator.Aggregate(MovieInput(),
            definition.Policy,
            OldMovieRuleIds.Select(id => new ScoringRuleWeight { RuleId = id, Weight = 1 }).ToList(),
            Now);

        Assert.Equal(before.Breakdown!.TotalScore, result.Breakdown.TotalScore);

        // Nothing is written back: the version and its rows are unchanged.
        Assert.Equal(1, await db.ScoringPolicies.CountAsync());
        Assert.Equal(OldMovieRuleIds.Length, await db.Set<ScoringRuleWeightEntity>().CountAsync());
    }

    [Fact]
    public async Task TvPolicyStoredBeforeThisChange_LoadsWithTheRuleDisabled_ValidatesAndScoresAsBefore()
    {
        await StoreBeforeThisChangeAsync();

        var policy = await new TvPolicyRepository(new TestDbContextFactory(() => new(Options)), _clock)
            .GetCurrentAsync();

        Assert.Equal(1, policy.PolicyVersion);
        Assert.Equal(TimeSpan.FromDays(30), policy.RequesterWatchMinimumRequestAge);

        // The stored rows in stored order, then the requester rule appended disabled with its default display name.
        Assert.Equal([.. OldSeriesRuleIds, SeriesRuleIds.RequesterUnwatched], policy.RuleSettings.Select(r => r.RuleId));
        Assert.Equal(new TvRuleSetting(SeriesRuleIds.RequesterUnwatched, "Requester has not watched", 1, false),
            policy.RuleSettings[^1]);

        var domain = TvMapping.ToDomain(policy);
        domain.Validate();

        // No requester summary was gathered, yet the disabled rule leaves no finding and no contribution.
        var evaluation = new SeriesEvaluator().Evaluate(SeriesInput(), domain, [], Now);
        Assert.NotNull(evaluation.TotalScore);
        Assert.Empty(evaluation.ScoringFindings);
        Assert.Equal(OldSeriesRuleIds, evaluation.Contributions.Select(c => c.RuleId));

        await using var db = new CleanarrDbContext(Options);
        Assert.Equal(OldSeriesRuleIds.Length, await db.Set<TvRuleWeightEntity>().CountAsync());
    }

    [Fact]
    public async Task MoviePolicyNamingAnUnknownRule_FailsToLoad_EvenWhenDisabled()
    {
        await StoreBeforeThisChangeAsync();

        await using (var db = new CleanarrDbContext(Options))
            await db.Database.ExecuteSqlRawAsync(
                "INSERT INTO ScoringRuleWeights (PolicyVersion, RuleId, Weight, IsEnabled) " +
                "VALUES (1, 'rule-from-a-newer-version', 1, 0)");

        await using var context = new CleanarrDbContext(Options);

        await Assert.ThrowsAsync<InvalidDataException>(() =>
            new ScoringPolicyRepository(context, _clock).GetCurrentDefinitionAsync());
    }

    [Fact]
    public async Task TvPolicyNamingAnUnknownRule_LoadsTheRowButFailsValidation()
    {
        await StoreBeforeThisChangeAsync();

        await using (var db = new CleanarrDbContext(Options))
            await db.Database.ExecuteSqlRawAsync(
                "INSERT INTO TvRuleWeights (PolicyVersion, RuleId, DisplayName, Position, Weight, IsEnabled) " +
                "VALUES (1, 'tv-rule-from-a-newer-version', 'Newer rule', 6, 1, 0)");

        var policy = await new TvPolicyRepository(new TestDbContextFactory(() => new(Options)), _clock)
            .GetCurrentAsync();

        Assert.Contains(policy.RuleSettings, r => r.RuleId == "tv-rule-from-a-newer-version");
        Assert.Throws<ArgumentException>(() => TvMapping.ToDomain(policy).Validate());
    }

    [Fact]
    public async Task NewDatabase_SeedsBothRulesDisabled_AndRoundTripsTheAges()
    {
        _options = new DbContextOptionsBuilder<CleanarrDbContext>().UseSqlite(_connection).Options;
        await _connection.OpenAsync();

        await using (var db = new CleanarrDbContext(Options))
            await db.Database.MigrateAsync();

        await using (var db = new CleanarrDbContext(Options))
        {
            var movies = new ScoringPolicyRepository(db, _clock);
            var seeded = await movies.GetCurrentDefinitionAsync();
            Assert.False(seeded.RuleSettings.Single(s => s.RuleId == ScoringRuleIds.RequesterUnwatched).IsEnabled);

            var saved = await movies.SaveNewVersionAsync(seeded.Policy with
                {
                    RequesterWatchMinimumRequestAge = TimeSpan.FromDays(7),
                },
                seeded.RuleSettings);

            Assert.Equal(TimeSpan.FromDays(7), saved.Policy.RequesterWatchMinimumRequestAge);

            await Assert.ThrowsAsync<InvalidDataException>(() => movies.SaveNewVersionAsync(seeded.Policy,
                [new() { RuleId = "rule-from-a-newer-version", Weight = 1, IsEnabled = false }]));
        }

        await using (var db = new CleanarrDbContext(Options))
            Assert.Equal(TimeSpan.FromDays(7),
                (await new ScoringPolicyRepository(db, _clock).GetCurrentAsync()).RequesterWatchMinimumRequestAge);

        var tv = await new TvPolicyRepository(new TestDbContextFactory(() => new(Options)), _clock).GetCurrentAsync();
        Assert.False(tv.RuleSettings.Single(r => r.RuleId == SeriesRuleIds.RequesterUnwatched).IsEnabled);
    }

    /// <summary>
    ///     Migrates to the schema before this change, stores one movie and one TV policy with SQL as the code before it
    ///     wrote them (no requester rule rows), then migrates to the latest schema.
    /// </summary>
    private async Task StoreBeforeThisChangeAsync()
    {
        await _connection.OpenAsync();
        _options = new DbContextOptionsBuilder<CleanarrDbContext>().UseSqlite(_connection).Options;

        await using (var db = new CleanarrDbContext(Options))
        {
            await db
                .GetService<IMigrator>()
                .MigrateAsync("20261205132943_AddSeasonCandidatesInActiveSeries");

            await db.Database.ExecuteSqlRawAsync(
                "INSERT INTO ScoringPolicies (Version, PostReleaseGracePeriodTicks, WatchLookbackWindowTicks, " +
                "DataFreshnessThresholdTicks, RecentlyAddedGracePeriodTicks, FreeSpaceBufferBytes, " +
                "ProtectRadarrListMovies, CreatedUtc, ProtectRecentlyRequestedMovies, " +
                "RecentlyRequestedGracePeriodTicks) VALUES (1, 25920000000000, 315360000000000, 6048000000000, " +
                "25920000000000, 0, 0, {0}, 0, 77760000000000)",
                SqliteText(Now));

            foreach (var ruleId in OldMovieRuleIds)
                await db.Database.ExecuteSqlRawAsync(
                    "INSERT INTO ScoringRuleWeights (PolicyVersion, RuleId, Weight, IsEnabled) VALUES (1, {0}, 1, 1)",
                    ruleId);

            await db.Database.ExecuteSqlRawAsync(
                "INSERT INTO TvPolicies (Version, CreatedUtc, ProtectContinuingSeries, LatestAiringGracePeriodTicks, " +
                "RecentlyAddedGracePeriodTicks, WatchLookbackWindowTicks, DataFreshnessThresholdTicks, " +
                "StorageMeasurementFreshnessThresholdTicks, FreeSpaceBufferBytes, " +
                "MinimumVoteCountForRatingConfidence, EpisodePlaysNormalizationCap, DistinctViewersNormalizationCap, " +
                "NoPlaysNormalizedValue, MaxTimeSinceLastWatchedForNormalizationTicks, " +
                "MaxTimeSinceAddedForNormalizationTicks, StorageImpactNormalizationCapBytes) VALUES (1, {0}, 0, " +
                "25920000000000, 25920000000000, 315360000000000, 6048000000000, 36000000000, 0, 100, 20, 5, 1, " +
                "315360000000000, 630720000000000, 50000000000)",
                SqliteText(Now));

            for (var position = 0; position < OldSeriesRuleIds.Length; position++)
                await db.Database.ExecuteSqlRawAsync(
                    "INSERT INTO TvRuleWeights (PolicyVersion, RuleId, DisplayName, Position, Weight, IsEnabled) " +
                    "VALUES (1, {0}, {1}, {2}, 1, 1)",
                    OldSeriesRuleIds[position],
                    $"Series rule {position}",
                    position);
        }

        await using (var db = new CleanarrDbContext(Options))
            await db.Database.MigrateAsync();
    }

    private static MovieScoringInput MovieInput() =>
        new()
        {
            Identity = new()
            {
                TmdbId = 1,
            },
            Release = new()
            {
                DigitalReleaseUtc = Now.AddYears(-1),
            },
            File = new()
            {
                HasFile = true,
                FileSizeBytes = 1_000_000,
                AddedUtc = Now.AddYears(-1),
            },
            Watch = new(3, 2, Now.AddDays(-10), Now.AddDays(-365), Now, Now),
            Ratings = new()
            {
                Critic = new(4, RatingScale.ZeroToTen),
                Audience = new(4, RatingScale.ZeroToTen, 200),
            },
        };

    private static SeriesScoringInput SeriesInput() =>
        new()
        {
            Identity = new(1, 101, 201, null),
            Title = "Synthetic series",
            Lifecycle = SeriesLifecycle.Ended,
            SeriesAddedUtc = Now.AddYears(-2),
            Episodes = [new(1, 1, 1, Now.AddYears(-1), 10)],
            Files = [new(10, 1000, Now.AddYears(-1))],
            InventoryComplete = true,
            IdentityResolved = true,
            InventoryAsOfUtc = Now,
            MetadataComplete = true,
            MetadataAsOfUtc = Now,
            AudienceRating = 3,
            AudienceVotes = 500,
            Watch = new(0, 0, null, Now.AddDays(-365), Now),
        };

    private static string SqliteText(DateTimeOffset value) =>
        value.ToString("yyyy-MM-dd HH:mm:ss.FFFFFFFzzz", CultureInfo.InvariantCulture);
}
