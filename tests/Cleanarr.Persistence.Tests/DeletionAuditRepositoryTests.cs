using Cleanarr.Application.Automation;
using Cleanarr.Application.Deletion;
using Cleanarr.Persistence.DependencyInjection;
using Microsoft.Extensions.DependencyInjection;

namespace Cleanarr.Persistence.Tests;

public sealed class DeletionAuditRepositoryTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 10, 1, 9, 0, 0, TimeSpan.Zero);
    private readonly SqliteDatabaseFixture _fixture = new();

    private DeletionAuditRepository Repository => new(new TestFactory(_fixture.CreateContext));

    public void Dispose() =>
        _fixture.Dispose();

    [Fact]
    public async Task AddAsync_RoundTripsEveryField()
    {
        var entry = Entry() with
        {
            TvdbId = 101,
            Title = "Synthetic Series",
            MediaKind = DeletionMediaKind.Series,
            Trigger = DeletionTrigger.Bulk,

            // A non-UTC offset is stored as the same instant.
            AttemptedUtc = new(2026, 10, 1, 19, 0, 0, TimeSpan.FromHours(10)),
            CompletedUtc = Now.AddSeconds(2),
            Ranking = new()
            {
                RunId = Guid.NewGuid(),
                PolicyVersion = 3,
                TotalScore = 1.25,
                Contributions =
                [
                    new("audience-rating", "Audience rating", 0.5, 2, 1),
                    new("storage-impact", "Storage impact", 0.25, 1, 0.25),
                ],
            },
            RevalidationPolicyVersion = 4,
            Outcome = DeletionAuditOutcome.Refused,
            RefusalReasons = ["continuing-series: The series is continuing.", "watch-stale: Run TV ranking again."],
        };

        await Repository.AddAsync(entry);

        var stored = Assert.Single(await Repository.GetRecentAsync(10));
        Assert.Equal(Now, stored.AttemptedUtc);
        Assert.Equal(TimeSpan.Zero, stored.AttemptedUtc.Offset);

        Assert.Equivalent(entry with
            {
                AttemptedUtc = Now,
            },
            stored,
            strict: true);
    }

    [Fact]
    public async Task AddAsync_WithoutRankingContextOrReasons_RoundTripsEmpty()
    {
        await Repository.AddAsync(Entry() with
        {
            Outcome = DeletionAuditOutcome.Failed,
            FailureCategory = DeletionFailureCategory.ServiceUnavailable,
            DeleteRequestSent = true,
        });

        var stored = Assert.Single(await Repository.GetRecentAsync(10));
        Assert.Null(stored.Ranking);
        Assert.Null(stored.Title);
        Assert.Empty(stored.RefusalReasons);
        Assert.Equal(DeletionFailureCategory.ServiceUnavailable, stored.FailureCategory);
        Assert.True(stored.DeleteRequestSent);
    }

    [Fact]
    public async Task AddAsync_RejectsASecondEntryWithTheSameId()
    {
        var entry = Entry();
        await Repository.AddAsync(entry);

        await Assert.ThrowsAsync<DbUpdateException>(() => Repository.AddAsync(entry with
        {
            Outcome = DeletionAuditOutcome.Failed,
        }));

        Assert.Equal(DeletionAuditOutcome.Pending,
            Assert.Single(await Repository.GetRecentAsync(10))
                .Outcome);
    }

    [Fact]
    public async Task GetRecentAsync_ReturnsTheNewestAttemptsFirstUpToTheLimit()
    {
        await Repository.AddAsync(Entry() with
        {
            ManagerId = 2,
            AttemptedUtc = Now.AddMinutes(2),
        });

        await Repository.AddAsync(Entry() with
        {
            ManagerId = 1,
            AttemptedUtc = Now.AddMinutes(1),
        });

        await Repository.AddAsync(Entry() with
        {
            ManagerId = 3,
            AttemptedUtc = Now.AddMinutes(3),
        });

        var recent = await Repository.GetRecentAsync(2);

        Assert.Equal([3, 2], recent.Select(entry => entry.ManagerId));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => Repository.GetRecentAsync(0));
    }

    [Fact]
    public async Task CompleteAsync_RecordsThePendingEntrysOutcomeExactlyOnce()
    {
        var entry = Entry();
        await Repository.AddAsync(entry);

        await Repository.CompleteAsync(entry.Id,
            DeletionAuditOutcome.Failed,
            DeletionFailureCategory.Timeout,
            Now.AddSeconds(5));

        var completed = Assert.Single(await Repository.GetRecentAsync(10));
        Assert.Equal(DeletionAuditOutcome.Failed, completed.Outcome);
        Assert.Equal(DeletionFailureCategory.Timeout, completed.FailureCategory);
        Assert.Equal(Now.AddSeconds(5), completed.CompletedUtc);
        Assert.True(completed.DeleteRequestSent);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Repository.CompleteAsync(entry.Id, DeletionAuditOutcome.Deleted, null, Now.AddSeconds(6)));

        Assert.Equal(DeletionAuditOutcome.Failed,
            Assert.Single(await Repository.GetRecentAsync(10))
                .Outcome);
    }

    [Fact]
    public async Task CompleteAsync_RejectsUnknownEntriesAndPendingOutcomes()
    {
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Repository.CompleteAsync(Guid.NewGuid(), DeletionAuditOutcome.Deleted, null, Now));

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
            Repository.CompleteAsync(Guid.NewGuid(), DeletionAuditOutcome.Pending, null, Now));
    }

    [Fact]
    public void AddCleanarrPersistence_RegistersTheAuditStoreAndReadOnlyHistory()
    {
        var services = new ServiceCollection();
        services.AddCleanarrPersistence("Data Source=:memory:");
        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();

        var store = scope.ServiceProvider.GetRequiredService<IDeletionAuditStore>();

        Assert.IsType<DeletionAuditRepository>(store);
        Assert.Same(store, scope.ServiceProvider.GetRequiredService<IDeletionAuditHistory>());
    }

    [Fact]
    public void AddCleanarrPersistence_RegistersTheAutomationStores()
    {
        var services = new ServiceCollection();
        services.AddCleanarrPersistence("Data Source=:memory:");
        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();

        Assert.IsType<MovieAutomationPolicyRepository>(
            scope.ServiceProvider.GetRequiredService<IMovieAutomationPolicyStore>());

        Assert.IsType<TvAutomationPolicyRepository>(
            scope.ServiceProvider.GetRequiredService<ITvAutomationPolicyStore>());

        Assert.IsType<AutomationControlRepository>(scope.ServiceProvider.GetRequiredService<IAutomationControlStore>());
        Assert.IsType<AutomationRunRepository>(scope.ServiceProvider.GetRequiredService<IAutomationRunStore>());
    }

    private static DeletionAuditEntry Entry() =>
        new()
        {
            Id = Guid.NewGuid(),
            MediaKind = DeletionMediaKind.Movie,
            ManagerId = 42,
            TmdbId = 603,
            Trigger = DeletionTrigger.SingleRow,
            AttemptedUtc = Now,
            Outcome = DeletionAuditOutcome.Pending,
            DeleteRequestSent = true,
        };

    private sealed class TestFactory(Func<CleanarrDbContext> create) : IDbContextFactory<CleanarrDbContext>
    {
        public CleanarrDbContext CreateDbContext() =>
            create();

        public Task<CleanarrDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(create());
    }
}
