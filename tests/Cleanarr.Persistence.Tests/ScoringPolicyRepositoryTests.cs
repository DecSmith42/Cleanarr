namespace Cleanarr.Persistence.Tests;

public sealed class ScoringPolicyRepositoryTests : IDisposable
{
    private readonly FrozenClock _clock = new(new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
    private readonly SqliteDatabaseFixture _fixture = new();

    public void Dispose() =>
        _fixture.Dispose();

    private ScoringPolicyRepository CreateRepository() =>
        new(_fixture.CreateContext(), _clock);

    [Fact]
    public async Task GetCurrentDefinitionAsync_WhenNoPolicyExists_SeedsDefaultVersionOne()
    {
        var repository = CreateRepository();

        var definition = await repository.GetCurrentDefinitionAsync();

        Assert.Equal(1, definition.Policy.PolicyVersion);
        Assert.True(definition.Policy.ProtectRadarrListMovies);

        Assert.Equal([
                ScoringRuleIds.AudienceRating,
                ScoringRuleIds.CriticRating,
                ScoringRuleIds.DistinctViewers,
                ScoringRuleIds.RequesterUnwatched,
                ScoringRuleIds.StorageImpact,
                ScoringRuleIds.TimeSinceAdded,
                ScoringRuleIds.TimeSinceLastWatched,
                ScoringRuleIds.TotalPlays,
            ],
            definition
                .RuleSettings
                .Select(static setting => setting.RuleId)
                .Order()
                .ToArray());

        // Every rule has weight 1; only the requester rule (design 09 D5) starts disabled.
        Assert.All(definition.RuleSettings,
            static setting =>
            {
                Assert.Equal(setting.RuleId != ScoringRuleIds.RequesterUnwatched, setting.IsEnabled);
                Assert.Equal(1d, setting.Weight);
            });

        Assert.Equal(TimeSpan.FromDays(30), definition.Policy.RequesterWatchMinimumRequestAge);
    }

    [Fact]
    public async Task SaveNewVersionAsync_AssignsIncrementingVersion_IgnoringSuppliedVersion()
    {
        var repository = CreateRepository();
        var policy = CreatePolicy(999);

        var first = await repository.SaveNewVersionAsync(policy, []);
        var second = await repository.SaveNewVersionAsync(policy, []);

        Assert.Equal(1, first.Policy.PolicyVersion);
        Assert.Equal(2, second.Policy.PolicyVersion);
    }

    [Fact]
    public async Task SaveNewVersionAsync_PersistsRuleWeights_AndRoundTripsThem()
    {
        var repository = CreateRepository();
        var policy = CreatePolicy();

        ScoringRuleSetting[] settings =
        [
            new()
            {
                RuleId = "critic-rating",
                Weight = 1.5,
                IsEnabled = true,
            },
            new()
            {
                RuleId = "audience-rating",
                Weight = 0.5,
                IsEnabled = false,
            },
        ];

        await repository.SaveNewVersionAsync(policy, settings);

        var freshRepository = CreateRepository();
        var definition = await freshRepository.GetCurrentDefinitionAsync();

        // The stored rows come first; every known rule with no stored row is appended disabled.
        Assert.Equal(ScoringRuleIds.All.Count, definition.RuleSettings.Count);

        Assert.Equal(["audience-rating", "critic-rating"],
            definition
                .RuleSettings
                .Take(2)
                .Select(s => s.RuleId)
                .Order());
        var critic = Assert.Single(definition.RuleSettings, s => s.RuleId == "critic-rating");
        Assert.Equal(1.5, critic.Weight);
        Assert.True(critic.IsEnabled);
        var audience = Assert.Single(definition.RuleSettings, s => s.RuleId == "audience-rating");
        Assert.False(audience.IsEnabled);

        Assert.All(definition.RuleSettings.Skip(2),
            static setting =>
            {
                Assert.False(setting.IsEnabled);
                Assert.Equal(1d, setting.Weight);
            });
    }

    [Fact]
    public async Task GetCurrentAsync_ReturnsLatestVersion_AfterMultipleSaves()
    {
        var repository = CreateRepository();
        await repository.SaveNewVersionAsync(CreatePolicy(freeSpaceBufferBytes: 100), []);
        await repository.SaveNewVersionAsync(CreatePolicy(freeSpaceBufferBytes: 200), []);

        var freshRepository = CreateRepository();
        var current = await freshRepository.GetCurrentAsync();

        Assert.Equal(200, current.FreeSpaceBufferBytes);
    }

    [Fact]
    public async Task SaveNewVersionAsync_RoundTripsDisabledRadarrListProtection()
    {
        var repository = CreateRepository();

        await repository.SaveNewVersionAsync(CreatePolicy(protectRadarrListMovies: false), []);

        var current = await CreateRepository()
            .GetCurrentAsync();

        Assert.False(current.ProtectRadarrListMovies);
    }

    private static ScoringPolicyContext CreatePolicy(
        int policyVersion = 1,
        long freeSpaceBufferBytes = 0,
        bool protectRadarrListMovies = true) =>
        new()
        {
            ProtectRadarrListMovies = protectRadarrListMovies,
            PolicyVersion = policyVersion,
            PostReleaseGracePeriod = TimeSpan.FromDays(21),
            WatchLookbackWindow = TimeSpan.FromDays(365),
            DataFreshnessThreshold = TimeSpan.FromDays(7),
            RecentlyAddedGracePeriod = TimeSpan.FromDays(14),
            FreeSpaceBufferBytes = freeSpaceBufferBytes,
        };
}
