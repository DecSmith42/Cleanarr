namespace Cleanarr.Persistence.Tests;

public sealed class ProtectionRuleRepositoryTests : IDisposable
{
    private readonly FrozenClock _clock = new(new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
    private readonly SqliteDatabaseFixture _fixture = new();

    public void Dispose() =>
        _fixture.Dispose();

    private ProtectionRuleRepository CreateRepository() =>
        new(new TestDbContextFactory(_fixture.CreateContext), _clock);

    [Fact]
    public async Task AddOrUpdateAsync_WithEmptyId_CreatesNewRule_WithTimestampsFromClock()
    {
        var repository = CreateRepository();
        var rule = NewRule(Guid.Empty);

        var saved = await repository.AddOrUpdateAsync(rule);

        Assert.NotEqual(Guid.Empty, saved.Id);
        Assert.Equal(_clock.UtcNow, saved.CreatedUtc);
        Assert.Equal(_clock.UtcNow, saved.UpdatedUtc);
    }

    [Fact]
    public async Task AddOrUpdateAsync_WithExistingId_UpdatesRule_WithoutChangingCreatedUtc()
    {
        var repository = CreateRepository();
        var created = await repository.AddOrUpdateAsync(NewRule(Guid.Empty, displayLabel: "Original"));

        var laterClock = new FrozenClock(_clock.UtcNow.AddDays(1));
        var laterRepository = new ProtectionRuleRepository(new TestDbContextFactory(_fixture.CreateContext), laterClock);

        var updated = await laterRepository.AddOrUpdateAsync(created with
        {
            DisplayLabel = "Updated",
        });

        Assert.Equal(created.Id, updated.Id);
        Assert.Equal("Updated", updated.DisplayLabel);
        Assert.Equal(created.CreatedUtc, updated.CreatedUtc);
        Assert.Equal(laterClock.UtcNow, updated.UpdatedUtc);
    }

    [Fact]
    public async Task GetActiveRulesAsync_ExcludesInactiveRules()
    {
        var repository = CreateRepository();
        await repository.AddOrUpdateAsync(NewRule(Guid.Empty, "100", isActive: true));
        await repository.AddOrUpdateAsync(NewRule(Guid.Empty, "200", isActive: false));

        var active = await repository.GetActiveRulesAsync();

        var rule = Assert.Single(active);
        Assert.Equal("100", rule.ExternalId);
    }

    [Fact]
    public async Task AddOrUpdateAsync_WithExistingNaturalKey_ReactivatesInsteadOfDuplicating()
    {
        var repository = CreateRepository();
        var created = await repository.AddOrUpdateAsync(NewRule(Guid.Empty, isActive: false));

        var reactivated = await repository.AddOrUpdateAsync(NewRule(Guid.Empty, displayLabel: "Updated"));

        Assert.Equal(created.Id, reactivated.Id);
        Assert.True(reactivated.IsActive);
        Assert.Equal("Updated", reactivated.DisplayLabel);
        Assert.Single(await repository.GetActiveRulesAsync());
    }

    [Fact]
    public async Task DeactivateAsync_SetsRuleInactive_AndStampsUpdatedUtc()
    {
        var repository = CreateRepository();
        var created = await repository.AddOrUpdateAsync(NewRule(Guid.Empty));

        var laterClock = new FrozenClock(_clock.UtcNow.AddHours(3));
        var laterRepository = new ProtectionRuleRepository(new TestDbContextFactory(_fixture.CreateContext), laterClock);
        await laterRepository.DeactivateAsync(created.Id);

        var active = await laterRepository.GetActiveRulesAsync();
        Assert.Empty(active);
    }

    [Fact]
    public async Task DeactivateAsync_WhenRuleDoesNotExist_DoesNotThrow()
    {
        var repository = CreateRepository();

        var exception = await Record.ExceptionAsync(() => repository.DeactivateAsync(Guid.NewGuid()));

        Assert.Null(exception);
    }

    private static ProtectionRuleDefinition NewRule(
        Guid id,
        string externalId = "603",
        string displayLabel = "The Matrix",
        bool isActive = true) =>
        new()
        {
            Id = id,
            Reason = ProtectionReason.AllowlistedMovie,
            ExternalId = externalId,
            DisplayLabel = displayLabel,
            IsActive = isActive,
            CreatedUtc = default,
            UpdatedUtc = default,
        };
}
