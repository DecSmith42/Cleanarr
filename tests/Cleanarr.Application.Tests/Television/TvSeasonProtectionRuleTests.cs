using Cleanarr.Application.Tests.Requests;
using Cleanarr.Application.Television;
using Cleanarr.Domain.Television;
using Microsoft.Extensions.Logging.Abstractions;

namespace Cleanarr.Application.Tests.Television;

/// <summary>Design 06 section 6.3: the Season protection kind in the application layer.</summary>
public sealed class TvSeasonProtectionRuleTests
{
    [Fact]
    public void ProtectionKindEnumsHaveTheSameNamesInTheSameOrder()
    {
        // TvMapping casts the application kind to the domain kind by ordinal.
        Assert.Equal(Enum.GetNames<SeriesProtectionKind>(), Enum.GetNames<TvProtectionKind>());

        Assert.Equal(Enum
                .GetValues<SeriesProtectionKind>()
                .Select(v => (int)v),
            Enum
                .GetValues<TvProtectionKind>()
                .Select(v => (int)v));
    }

    [Fact]
    public void MappingCarriesTheSeasonNumber()
    {
        var rule = TvMapping.ToDomain(new TvProtectionRule
        {
            Id = Guid.NewGuid(),
            Kind = TvProtectionKind.Season,
            ExternalId = 101,
            SeasonNumber = 3,
            DisplayLabel = "Season 3",
        });

        Assert.Equal(SeriesProtectionKind.Season, rule.Kind);
        Assert.Equal(101, rule.ExternalId);
        Assert.Equal(3, rule.SeasonNumber);
        Assert.Null(rule.Role);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(40)]
    public async Task SeasonRuleWithANonNegativeSeasonNumberIsSaved(int seasonNumber)
    {
        var stores = new TvMemoryStores();

        var saved = await Settings(stores)
            .SaveProtectionRuleAsync(new()
            {
                Kind = TvProtectionKind.Season,
                ExternalId = 101,
                SeasonNumber = seasonNumber,
                DisplayLabel = "  Season  ",
            });

        Assert.Equal(seasonNumber, saved.SeasonNumber);
        Assert.Equal("Season", saved.DisplayLabel);
        Assert.Single(stores.Protections);
    }

    public static TheoryData<TvProtectionKind, int?, TvCreditRole?> InvalidRules() =>
        new()
        {
            { TvProtectionKind.Season, null, null },
            { TvProtectionKind.Season, -1, null },
            { TvProtectionKind.Season, 1, TvCreditRole.Cast },
            { TvProtectionKind.Series, 1, null },
            { TvProtectionKind.Manual, 0, null },
            { TvProtectionKind.Person, 1, TvCreditRole.Cast },
            { TvProtectionKind.Company, 2, null },
            { TvProtectionKind.SonarrTag, 0, null },
        };

    [Theory]
    [MemberData(nameof(InvalidRules))]
    public async Task SeasonNumberIsRequiredForSeasonRulesAndOnlyForThem(
        TvProtectionKind kind,
        int? seasonNumber,
        TvCreditRole? role)
    {
        var stores = new TvMemoryStores();

        await Assert.ThrowsAsync<ArgumentException>(() => Settings(stores)
            .SaveProtectionRuleAsync(new()
            {
                Kind = kind,
                ExternalId = 101,
                SeasonNumber = seasonNumber,
                Role = role,
                DisplayLabel = "Rule",
            }));

        Assert.Empty(stores.Protections);
    }

    [Fact]
    public async Task SecondSeasonRuleForAnotherSeasonIsANewRule()
    {
        var stores = new TvMemoryStores();
        var settings = Settings(stores);

        await settings.SaveProtectionRuleAsync(new()
        {
            Kind = TvProtectionKind.Season,
            ExternalId = 101,
            SeasonNumber = 1,
            DisplayLabel = "Season 1",
        });

        await settings.SaveProtectionRuleAsync(new()
        {
            Kind = TvProtectionKind.Season,
            ExternalId = 101,
            SeasonNumber = 2,
            DisplayLabel = "Season 2",
        });

        Assert.Equal([1, 2],
            stores
                .Protections
                .Select(p => p.SeasonNumber ?? -1)
                .Order());
    }

    private static TvRankingSettingsService Settings(TvMemoryStores stores) =>
        new(stores, stores, new FakeSeerrRequestHistoryProvider(), NullLogger<TvRankingSettingsService>.Instance);
}
