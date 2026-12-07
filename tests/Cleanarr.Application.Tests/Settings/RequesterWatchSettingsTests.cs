using Cleanarr.Application.DependencyInjection;
using Cleanarr.Application.Protection;
using Cleanarr.Application.Requests;
using Cleanarr.Application.Scoring;
using Cleanarr.Application.Settings;
using Cleanarr.Application.Television;
using Cleanarr.Application.Tests.Requests;
using Cleanarr.Application.Tests.Television;
using Cleanarr.Domain.Scoring;
using Cleanarr.Domain.Scoring.Rules;
using Cleanarr.Domain.Television;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace Cleanarr.Application.Tests.Settings;

/// <summary>Design 09 §7: the requester rules and minimum request age through both settings services.</summary>
public sealed class RequesterWatchSettingsTests
{
    [Fact]
    public void Registration_RegistersExactlyTheKnownMovieRules()
    {
        var services = new ServiceCollection().AddCleanarrApplication();
        using var provider = services.BuildServiceProvider();

        Assert.Equal(ScoringRuleIds.All.Order(),
            provider
                .GetServices<IScoringRule>()
                .Select(rule => rule.RuleId)
                .Order());

        var accounts = Assert.Single(services, d => d.ServiceType == typeof(IRequesterAccountSource));
        Assert.Equal(typeof(RequesterAccountSource), accounts.ImplementationType);
        Assert.Equal(ServiceLifetime.Scoped, accounts.Lifetime);
    }

    [Fact]
    public async Task MovieOverview_DefaultsARuleWithNoStoredSettingToDisabled()
    {
        var service = Service(new MemoryPolicyStore());

        var overview = await service.GetScoringPolicyAsync();

        var requester = Assert.Single(overview.RuleSettings, s => s.RuleId == ScoringRuleIds.RequesterUnwatched);
        Assert.False(requester.IsEnabled);
        Assert.Equal(1d, requester.Weight);
        Assert.Contains(overview.RuleCatalog,
            entry => entry is { RuleId: ScoringRuleIds.RequesterUnwatched, DisplayName: "Requester has not watched" });
    }

    [Fact]
    public async Task MovieSave_StoresTheMinimumRequestAge_AndCarriesItForwardWhenOmitted()
    {
        var store = new MemoryPolicyStore();
        var service = Service(store);

        var saved = await service.SaveScoringPolicyAsync(Update(TimeSpan.Zero));
        Assert.Equal(TimeSpan.Zero, saved.Policy.RequesterWatchMinimumRequestAge);

        var carried = await service.SaveScoringPolicyAsync(Update(null));
        Assert.Equal(TimeSpan.Zero, carried.Policy.RequesterWatchMinimumRequestAge);

        var maximum = await service.SaveScoringPolicyAsync(Update(TimeSpan.FromDays(3650)));
        Assert.Equal(TimeSpan.FromDays(3650), maximum.Policy.RequesterWatchMinimumRequestAge);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(3651)]
    public async Task MovieSave_WithAnAgeOutsideZeroTo3650Days_IsRefused(int days)
    {
        var store = new MemoryPolicyStore();

        await Assert.ThrowsAsync<ArgumentException>(() => Service(store)
            .SaveScoringPolicyAsync(Update(TimeSpan.FromDays(days))));

        Assert.Equal(0, store.Saves);
    }

    [Fact]
    public async Task TvSave_StoresTheMinimumRequestAge()
    {
        var stores = new TvMemoryStores();
        var service = new TvRankingSettingsService(stores, stores, new FakeSeerrRequestHistoryProvider(), NullLogger<TvRankingSettingsService>.Instance);

        var saved = await service.SavePolicyAsync(new()
        {
            RequesterWatchMinimumRequestAge = TimeSpan.FromDays(45),
        });

        Assert.Equal(TimeSpan.FromDays(45), saved.RequesterWatchMinimumRequestAge);
        Assert.Equal(TimeSpan.FromDays(45), TvMapping.ToDomain(saved).RequesterWatchMinimumRequestAge);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(3651)]
    public async Task TvSave_WithAnAgeOutsideZeroTo3650Days_IsRefused(int days)
    {
        var stores = new TvMemoryStores();
        var service = new TvRankingSettingsService(stores, stores, new FakeSeerrRequestHistoryProvider(), NullLogger<TvRankingSettingsService>.Instance);

        await Assert.ThrowsAnyAsync<ArgumentException>(() => service.SavePolicyAsync(new()
        {
            RequesterWatchMinimumRequestAge = TimeSpan.FromDays(days),
        }));
    }

    [Fact]
    public void TvDefaults_IncludeTheRequesterRuleDisabled_WithItsDisplayName()
    {
        var defaults = new TvPolicySettings();

        Assert.Equal(SeriesRuleIds.All, defaults.RuleSettings.Select(r => r.RuleId));
        var requester = Assert.Single(defaults.RuleSettings, r => r.RuleId == SeriesRuleIds.RequesterUnwatched);
        Assert.False(requester.IsEnabled);
        Assert.Equal("Requester has not watched", requester.DisplayName);
        Assert.Equal(TimeSpan.FromDays(30), defaults.RequesterWatchMinimumRequestAge);
        TvMapping.ToDomain(defaults).Validate();
    }

    [Fact]
    public void Definition_RefusesAnUnknownOrRepeatedRuleId_EnabledOrNot()
    {
        ScoringPolicyDefinition.ValidateRuleSettings(
            ScoringRuleIds.All.Select(id => new ScoringRuleSetting { RuleId = id, Weight = 1, IsEnabled = false }));

        Assert.Throws<InvalidDataException>(() => ScoringPolicyDefinition.ValidateRuleSettings(
            [new() { RuleId = "rule-from-a-newer-version", Weight = 1, IsEnabled = false }]));

        Assert.Throws<InvalidDataException>(() => ScoringPolicyDefinition.ValidateRuleSettings([
            new() { RuleId = ScoringRuleIds.TotalPlays, Weight = 1, IsEnabled = true },
            new() { RuleId = ScoringRuleIds.TotalPlays, Weight = 2, IsEnabled = false },
        ]));
    }

    // Design 09: the clear flag is a versioned policy field, off by default.

    [Fact]
    public async Task MovieSave_TurnsTheSeerrClearOn_AndAnUnsetUpdateKeepsIt()
    {
        var store = new MemoryPolicyStore();
        var service = Service(store);

        var saved = await service.SaveScoringPolicyAsync(Update(null) with
        {
            ClearSeerrRecordAfterDeletion = true,
        });

        Assert.True(saved.Policy.ClearSeerrRecordAfterDeletion);
        Assert.Equal(1, store.Saves);

        // Null keeps the current version's value.
        Assert.True((await service.SaveScoringPolicyAsync(Update(null))).Policy.ClearSeerrRecordAfterDeletion);
        Assert.True((await service.GetScoringPolicyAsync()).Policy.ClearSeerrRecordAfterDeletion);
    }

    [Fact]
    public async Task MovieSave_KeepsTheSeerrClearOff()
    {
        var service = Service(new MemoryPolicyStore());

        Assert.False((await service.GetScoringPolicyAsync()).Policy.ClearSeerrRecordAfterDeletion);
        Assert.False((await service.SaveScoringPolicyAsync(Update(null))).Policy.ClearSeerrRecordAfterDeletion);

        Assert.False((await service.SaveScoringPolicyAsync(Update(null) with
            {
                ClearSeerrRecordAfterDeletion = false,
            }))
            .Policy
            .ClearSeerrRecordAfterDeletion);
    }

    [Fact]
    public async Task TvSave_TurnsTheSeerrClearOn()
    {
        var stores = new TvMemoryStores();
        var service = new TvRankingSettingsService(stores, stores, new FakeSeerrRequestHistoryProvider(), NullLogger<TvRankingSettingsService>.Instance);

        var saved = await service.SavePolicyAsync(new()
        {
            ClearSeerrRecordAfterDeletion = true,
        });

        Assert.True(saved.ClearSeerrRecordAfterDeletion);
        Assert.True((await service.GetPolicyAsync()).ClearSeerrRecordAfterDeletion);
    }

    [Fact]
    public void TheSeerrClear_IsOffByDefault_AndMapsToTheDomain()
    {
        Assert.False(new TvPolicySettings().ClearSeerrRecordAfterDeletion);
        Assert.False(new SeriesPolicy().ClearSeerrRecordAfterDeletion);

        Assert.True(TvMapping.ToDomain(new TvPolicySettings
            {
                ClearSeerrRecordAfterDeletion = true,
            })
            .ClearSeerrRecordAfterDeletion);
    }

    private static ScoringPolicyUpdate Update(TimeSpan? minimumAge) =>
        new()
        {
            ProtectRadarrListMovies = true,
            PostReleaseGracePeriod = TimeSpan.FromDays(30),
            WatchLookbackWindow = TimeSpan.FromDays(365),
            DataFreshnessThreshold = TimeSpan.FromDays(7),
            RecentlyAddedGracePeriod = TimeSpan.FromDays(30),
            FreeSpaceBufferBytes = 0,
            RuleSettings = [],
            RequesterWatchMinimumRequestAge = minimumAge,
        };

    private static RankingSettingsService Service(MemoryPolicyStore store) =>
        new(store,
            new NoProtectionRuleStore(),
            [new RequesterUnwatchedScoringRule(), new TotalPlaysScoringRule()],
            new FakeSeerrRequestHistoryProvider(),
            NullLogger<RankingSettingsService>.Instance);

    private sealed class MemoryPolicyStore : IScoringPolicyStore
    {
        private ScoringPolicyContext _current = new()
        {
            PolicyVersion = 1,
            PostReleaseGracePeriod = TimeSpan.FromDays(30),
            WatchLookbackWindow = TimeSpan.FromDays(365),
            DataFreshnessThreshold = TimeSpan.FromDays(7),
            RecentlyAddedGracePeriod = TimeSpan.FromDays(30),
            FreeSpaceBufferBytes = 0,
        };

        public int Saves { get; private set; }

        public Task<ScoringPolicyDefinition> GetCurrentDefinitionAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new ScoringPolicyDefinition
            {
                Policy = _current,
                RuleSettings = [],
            });

        public Task<ScoringPolicyDefinition> SaveNewVersionAsync(
            ScoringPolicyContext policy,
            IReadOnlyList<ScoringRuleSetting> ruleSettings,
            CancellationToken cancellationToken = default)
        {
            Saves++;

            _current = policy with
            {
                PolicyVersion = _current.PolicyVersion + 1,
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
