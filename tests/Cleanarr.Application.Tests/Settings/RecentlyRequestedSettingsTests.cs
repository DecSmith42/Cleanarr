using Cleanarr.Application.Tests.Requests;
using Cleanarr.Application.Protection;
using Cleanarr.Application.Scoring;
using Cleanarr.Application.Settings;
using Cleanarr.Application.Television;
using Cleanarr.Application.Tests.Television;
using Cleanarr.Domain.Requests;
using Cleanarr.Domain.Scoring;
using Cleanarr.Domain.Television;
using Microsoft.Extensions.Logging.Abstractions;

namespace Cleanarr.Application.Tests.Settings;

public sealed class RecentlyRequestedSettingsTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 30, 0, 0, 0, TimeSpan.Zero);

    private static ScoringPolicyUpdate Update(bool? protect = null, TimeSpan? window = null) =>
        new()
        {
            ProtectRadarrListMovies = true,
            PostReleaseGracePeriod = TimeSpan.FromDays(30),
            WatchLookbackWindow = TimeSpan.FromDays(365),
            DataFreshnessThreshold = TimeSpan.FromDays(7),
            RecentlyAddedGracePeriod = TimeSpan.FromDays(30),
            FreeSpaceBufferBytes = 0,
            RuleSettings = [],
            ProtectRecentlyRequestedMovies = protect,
            RecentlyRequestedGracePeriod = window,
        };

    [Fact]
    public async Task MovieSave_WithoutRequestFields_CarriesTheCurrentValuesForward()
    {
        var store = new MemoryPolicyStore
        {
            Current = MemoryPolicyStore.Policy() with
            {
                ProtectRecentlyRequestedMovies = true,
                RecentlyRequestedGracePeriod = TimeSpan.FromDays(45),
            },
        };

        var overview = await Service(store)
            .SaveScoringPolicyAsync(Update());

        Assert.True(overview.Policy.ProtectRecentlyRequestedMovies);
        Assert.Equal(TimeSpan.FromDays(45), overview.Policy.RecentlyRequestedGracePeriod);
    }

    [Fact]
    public async Task MovieSave_WithRequestFields_StoresThem()
    {
        var store = new MemoryPolicyStore();

        var overview = await Service(store)
            .SaveScoringPolicyAsync(Update(true, TimeSpan.FromDays(3650)));

        Assert.True(overview.Policy.ProtectRecentlyRequestedMovies);
        Assert.Equal(TimeSpan.FromDays(3650), overview.Policy.RecentlyRequestedGracePeriod);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(3651)]
    public async Task MovieSave_WithWindowOutsideOneTo3650Days_IsRefused(int days)
    {
        var store = new MemoryPolicyStore();

        await Assert.ThrowsAnyAsync<ArgumentException>(() => Service(store)
            .SaveScoringPolicyAsync(Update(true, TimeSpan.FromDays(days))));

        Assert.Equal(0, store.Saves);
    }

    [Fact]
    public async Task MovieSave_WithASubDayWindow_IsRefused()
    {
        var store = new MemoryPolicyStore();

        await Assert.ThrowsAsync<ArgumentException>(() => Service(store)
            .SaveScoringPolicyAsync(Update(true, TimeSpan.FromHours(23))));

        Assert.Equal(0, store.Saves);
    }

    [Fact]
    public async Task MovieSave_EnablingTheRule_IsAllowed()
    {
        // Owner decision: the rule may be enabled while Seerr is unconfigured; deletion then fails closed.
        var overview = await Service(new())
            .SaveScoringPolicyAsync(Update(true));

        Assert.True(overview.Policy.ProtectRecentlyRequestedMovies);
        Assert.Equal(TimeSpan.FromDays(90), overview.Policy.RecentlyRequestedGracePeriod);
    }

    [Fact]
    public async Task TvSave_StoresTheRequestFields()
    {
        var stores = new TvMemoryStores();

        var saved = await new TvRankingSettingsService(stores, stores, new FakeSeerrRequestHistoryProvider(), NullLogger<TvRankingSettingsService>.Instance).SavePolicyAsync(new()
        {
            ProtectRecentlyRequestedSeries = true,
            RecentlyRequestedGracePeriod = TimeSpan.FromDays(1),
        });

        Assert.True(saved.ProtectRecentlyRequestedSeries);
        Assert.Equal(TimeSpan.FromDays(1), saved.RecentlyRequestedGracePeriod);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(3651)]
    public async Task TvSave_WithWindowOutsideOneTo3650Days_IsRefused(int days)
    {
        var stores = new TvMemoryStores();

        await Assert.ThrowsAsync<ArgumentException>(() => new TvRankingSettingsService(stores, stores, new FakeSeerrRequestHistoryProvider(), NullLogger<TvRankingSettingsService>.Instance).SavePolicyAsync(
            new()
            {
                RecentlyRequestedGracePeriod = TimeSpan.FromDays(days),
            }));

        Assert.Equal(1, stores.Policy.PolicyVersion);
    }

    [Fact]
    public void TvMapping_CopiesThePolicyFieldsToTheDomain()
    {
        var policy = TvMapping.ToDomain(new TvPolicySettings
        {
            ProtectRecentlyRequestedSeries = true,
            RecentlyRequestedGracePeriod = TimeSpan.FromDays(12),
        });

        Assert.True(policy.ProtectRecentlyRequestedSeries);
        Assert.Equal(TimeSpan.FromDays(12), policy.RecentlyRequestedGracePeriod);

        var defaults = TvMapping.ToDomain(new TvPolicySettings());
        Assert.False(defaults.ProtectRecentlyRequestedSeries);
        Assert.Equal(TimeSpan.FromDays(90), defaults.RecentlyRequestedGracePeriod);
    }

    [Fact]
    public void TvMapping_CopiesTheRequestSummaryToTheItem()
    {
        var input = SeriesInput(new(3, Now.AddDays(-2), Now.AddMinutes(-1)));
        var item = TvMapping.ToItem(new SeriesEvaluator().Evaluate(input, new(), [], Now));

        Assert.Equal(3, item.SeerrRequestCount);
        Assert.Equal(Now.AddDays(-2), item.SeerrLatestRequestedUtc);
        Assert.Equal(Now.AddMinutes(-1), item.SeerrAsOfUtc);
        Assert.Null(item.SeerrLatestRequesterId);

        var unavailable = TvMapping.ToItem(new SeriesEvaluator().Evaluate(SeriesInput(null), new(), [], Now));
        Assert.Null(unavailable.SeerrRequestCount);
        Assert.Null(unavailable.SeerrLatestRequestedUtc);
        Assert.Null(unavailable.SeerrAsOfUtc);
    }

    private static SeriesScoringInput SeriesInput(RequestHistorySummary? requests) =>
        new()
        {
            Identity = new(1, 100, 200, "tt123"),
            Title = "Synthetic series",
            InventoryAsOfUtc = Now,
            Requests = requests,
        };

    private static RankingSettingsService Service(MemoryPolicyStore store) =>
        new(store, new NoProtectionRuleStore(), [], new FakeSeerrRequestHistoryProvider(), NullLogger<RankingSettingsService>.Instance);

    private sealed class MemoryPolicyStore : IScoringPolicyStore
    {
        public ScoringPolicyContext Current { get; set; } = Policy();

        public int Saves { get; private set; }

        public static ScoringPolicyContext Policy() =>
            new()
            {
                PolicyVersion = 1,
                PostReleaseGracePeriod = TimeSpan.FromDays(30),
                WatchLookbackWindow = TimeSpan.FromDays(365),
                DataFreshnessThreshold = TimeSpan.FromDays(7),
                RecentlyAddedGracePeriod = TimeSpan.FromDays(30),
                FreeSpaceBufferBytes = 0,
            };

        public Task<ScoringPolicyDefinition> GetCurrentDefinitionAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new ScoringPolicyDefinition
            {
                Policy = Current,
                RuleSettings = [],
            });

        public Task<ScoringPolicyDefinition> SaveNewVersionAsync(
            ScoringPolicyContext policy,
            IReadOnlyList<ScoringRuleSetting> ruleSettings,
            CancellationToken cancellationToken = default)
        {
            Saves++;

            Current = policy with
            {
                PolicyVersion = Current.PolicyVersion + 1,
            };

            return GetCurrentDefinitionAsync(cancellationToken);
        }
    }

    private sealed class NoProtectionRuleStore : IProtectionRuleStore
    {
        public Task<IReadOnlyList<ProtectionRuleDefinition>> GetActiveRulesAsync(
            CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<ProtectionRuleDefinition>>([]);

        public Task<ProtectionRuleDefinition> AddOrUpdateAsync(
            ProtectionRuleDefinition rule,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task DeactivateAsync(Guid id, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }
}
