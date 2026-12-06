using Cleanarr.Application.Automation;
using Cleanarr.Domain.Automation;

namespace Cleanarr.Persistence.Tests;

/// <summary>The insert-only movie and TV automation policy versions and the kill-switch event log.</summary>
public sealed class AutomationPolicyRepositoryTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 9, 0, 0, TimeSpan.Zero);
    private readonly SqliteDatabaseFixture _fixture = new();

    public void Dispose() =>
        _fixture.Dispose();

    public static TheoryData<AutomationLibrary> Libraries =>
        new()
        {
            AutomationLibrary.Movies,
            AutomationLibrary.Television,
        };

    [Theory]
    [MemberData(nameof(Libraries))]
    public async Task GetCurrentAsync_OnAnEmptyTable_SavesAndReturnsTheDefaultAsVersionOne(AutomationLibrary library)
    {
        var current = await Store(library).GetCurrentAsync();

        Assert.Equal(1, current.Version);
        Assert.Equal(Now, current.CreatedUtc);
        Assert.Equal(AutomationMode.Off, current.Mode);
        Assert.Equal(1, current.Limits.MaxItemsPerRun);
        Assert.Null(current.Limits.MaxBytesPerRun);
        Assert.Equal(TimeSpan.FromHours(24), current.Limits.MinimumGapBetweenRuns);
        Assert.Null(current.TargetFreeBytes);
        Assert.Equal(0, current.ApprovedRankingPolicyVersion);
        Assert.Equal(1, await CountAsync(library));

        // A second read returns the saved default rather than inserting another.
        Assert.Equal(current, await Store(library).GetCurrentAsync());
        Assert.Equal(1, await CountAsync(library));
    }

    [Theory]
    [MemberData(nameof(Libraries))]
    public async Task SaveNewVersionAsync_InsertsANewVersionEveryTimeAndKeepsTheOldOnes(AutomationLibrary library)
    {
        var store = Store(library);

        var first = await store.SaveNewVersionAsync(DryRun() with
        {
            TargetFreeBytes = 1_000,
        });

        var second = await store.SaveNewVersionAsync(DryRun() with
        {
            TargetFreeBytes = 2_000,
        });

        var third = await store.SaveNewVersionAsync(AutomationPolicySettings.Default);

        Assert.Equal([1, 2, 3], new[] { first.Version, second.Version, third.Version });
        Assert.Equal(3, await CountAsync(library));
        Assert.Equal(third, await store.GetCurrentAsync());

        var history = await store.GetHistoryAsync(10);
        Assert.Equal([third, second, first], history);

        Assert.Equal([3, 2], (await store.GetHistoryAsync(2)).Select(p => p.Version));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => store.GetHistoryAsync(0));
    }

    [Fact]
    public async Task VersionSequences_AreIndependentPerLibrary()
    {
        var movies = Store(AutomationLibrary.Movies);

        await movies.SaveNewVersionAsync(DryRun());
        await movies.SaveNewVersionAsync(DryRun());
        await movies.SaveNewVersionAsync(DryRun());

        var tv = await Store(AutomationLibrary.Television).GetCurrentAsync();

        Assert.Equal(1, tv.Version);
        Assert.Equal(AutomationMode.Off, tv.Mode);
        Assert.Single(await Store(AutomationLibrary.Television).GetHistoryAsync(10));
        Assert.Equal(3, (await movies.GetCurrentAsync()).Version);

        var nextTv = await Store(AutomationLibrary.Television).SaveNewVersionAsync(DryRun());

        Assert.Equal(2, nextTv.Version);
        Assert.Equal(3, (await movies.GetCurrentAsync()).Version);
    }

    [Theory]
    [MemberData(nameof(Libraries))]
    public async Task SaveNewVersionAsync_Execute_RoundTrips(AutomationLibrary library)
    {
        // Whether Execute may be chosen is the settings service's check (master switch, acknowledged dry-run); the
        // store keeps the mode by name like any other.
        var saved = await Store(library)
            .SaveNewVersionAsync(DryRun() with
            {
                Mode = AutomationMode.Execute,
            });

        Assert.Equal(AutomationMode.Execute, saved.Mode);
        Assert.Equal(AutomationMode.Execute, (await Store(library).GetCurrentAsync()).Mode);
        Assert.Equal(1, await CountAsync(library));
    }

    public static TheoryData<AutomationLibrary, string> InvalidDryRunCases =>
        new()
        {
            { AutomationLibrary.Movies, "no target" },
            { AutomationLibrary.Movies, "no byte limit" },
            { AutomationLibrary.Movies, "no approved version" },
            { AutomationLibrary.Television, "no target" },
            { AutomationLibrary.Television, "no byte limit" },
            { AutomationLibrary.Television, "no approved version" },
        };

    [Theory]
    [MemberData(nameof(InvalidDryRunCases))]
    public async Task SaveNewVersionAsync_IncompleteDryRun_ThrowsAndInsertsNothing(
        AutomationLibrary library,
        string missing)
    {
        var policy = missing switch
        {
            "no target" => DryRun() with
            {
                TargetFreeBytes = null,
            },
            "no byte limit" => DryRun() with
            {
                Limits = DryRun().Limits with
                {
                    MaxBytesPerRun = null,
                },
            },
            _ => DryRun() with
            {
                ApprovedRankingPolicyVersion = 0,
            },
        };

        await Assert.ThrowsAsync<ArgumentException>(() => Store(library).SaveNewVersionAsync(policy));

        Assert.Equal(0, await CountAsync(library));
    }

    [Theory]
    [MemberData(nameof(Libraries))]
    public async Task SaveNewVersionAsync_ValidDryRun_RoundTripsEveryField(AutomationLibrary library)
    {
        var policy = new AutomationPolicySettings
        {
            // Ignored on save: the store assigns both.
            Version = 99,
            CreatedUtc = Now.AddYears(-1),
            Mode = AutomationMode.DryRun,
            Limits = new()
            {
                MaxItemsPerRun = 7,
                MaxBytesPerRun = 123_456_789_012,
                MinimumGapBetweenRuns = TimeSpan.FromHours(36) + TimeSpan.FromTicks(1),
            },
            TargetFreeBytes = 987_654_321_098,
            ApprovedRankingPolicyVersion = 4,
        };

        var saved = await Store(library).SaveNewVersionAsync(policy);

        var expected = policy with
        {
            Version = 1,
            CreatedUtc = Now,
        };

        Assert.Equal(expected, saved);
        Assert.Equal(expected, await Store(library).GetCurrentAsync());
        Assert.Equal(expected, Assert.Single(await Store(library).GetHistoryAsync(5)));
    }

    [Fact]
    public async Task ControlStore_WithNoEvents_IsNotPaused()
    {
        var state = await Control.GetCurrentAsync();

        Assert.False(state.Paused);
        Assert.Null(state.ChangedUtc);
        Assert.Equal(AutomationControlState.NotPaused, state);
    }

    [Fact]
    public async Task ControlStore_AppendsEventsAndTheLatestWins()
    {
        await Control.SetPausedAsync(true, Now);
        Assert.Equal(new(true, Now), await Control.GetCurrentAsync());

        await Control.SetPausedAsync(false, Now.AddMinutes(5));
        Assert.Equal(new(false, Now.AddMinutes(5)), await Control.GetCurrentAsync());

        // The latest event wins even when its timestamp is earlier, so a clock step back cannot undo a pause.
        await Control.SetPausedAsync(true, Now.AddMinutes(1));
        Assert.Equal(new(true, Now.AddMinutes(1)), await Control.GetCurrentAsync());

        await using var db = _fixture.CreateContext();
        Assert.Equal(3, await db.Set<AutomationControlEventEntity>().CountAsync());
    }

    [Fact]
    public async Task GetEventsSinceAsync_ReturnsNothingWithNoEvents() =>
        Assert.Empty(await Control.GetEventsSinceAsync(Now));

    [Fact]
    public async Task GetEventsSinceAsync_ReturnsEventsAtOrAfterTheTimeWithThePreviousStateAcrossTheBoundary()
    {
        await Control.SetPausedAsync(true, Now.AddHours(-2));
        await Control.SetPausedAsync(false, Now.AddHours(-1));
        await Control.SetPausedAsync(true, Now);
        await Control.SetPausedAsync(true, Now.AddMinutes(1));

        var events = await Control.GetEventsSinceAsync(Now);

        Assert.Equal([(true, Now, (bool?)false), (true, Now.AddMinutes(1), true)],
            events.Select(e => (e.Paused, e.ChangedUtc, e.PreviousPaused)));

        Assert.True(events[0].IsChange);
        Assert.False(events[1].IsChange);
        Assert.True(events[0].Sequence < events[1].Sequence);

        // From before the first event ever, the first has no predecessor.
        var all = await Control.GetEventsSinceAsync(Now.AddHours(-3));

        Assert.Equal([null, true, false, true], all.Select(e => e.PreviousPaused));
        Assert.Empty(await Control.GetEventsSinceAsync(Now.AddMinutes(2)));
    }

    [Theory]
    [InlineData(150, 120)]
    [InlineData(150, 0)]
    [InlineData(101, 1)]
    [InlineData(100, 0)]
    [InlineData(201, 1)]
    public async Task GetEventsSinceAsync_PagesThroughMoreThanOnePage(int count, int firstInWindow)
    {
        for (var i = 0; i < count; i++)
            await Control.SetPausedAsync(i % 3 != 0, Now.AddMinutes(i));

        var events = await Control.GetEventsSinceAsync(Now.AddMinutes(firstInWindow));

        Assert.Equal(count - firstInWindow, events.Count);

        for (var index = 0; index < events.Count; index++)
        {
            var i = firstInWindow + index;

            Assert.Equal(Now.AddMinutes(i), events[index].ChangedUtc);
            Assert.Equal(i % 3 != 0, events[index].Paused);

            Assert.Equal(i == 0
                    ? (bool?)null
                    : (i - 1) % 3 != 0,
                events[index].PreviousPaused);
        }
    }

    private AutomationControlRepository Control => new(new TestDbContextFactory(_fixture.CreateContext));

    private PolicyStore Store(AutomationLibrary library) =>
        library == AutomationLibrary.Movies
            ? new(new MovieAutomationPolicyRepository(new TestDbContextFactory(_fixture.CreateContext),
                new FrozenClock(Now)))
            : new(new TvAutomationPolicyRepository(new TestDbContextFactory(_fixture.CreateContext),
                new FrozenClock(Now)));

    private async Task<int> CountAsync(AutomationLibrary library)
    {
        await using var db = _fixture.CreateContext();

        return library == AutomationLibrary.Movies
            ? await db.Set<MovieAutomationPolicyEntity>().CountAsync()
            : await db.Set<TvAutomationPolicyEntity>().CountAsync();
    }

    private static AutomationPolicySettings DryRun() =>
        new()
        {
            Mode = AutomationMode.DryRun,
            Limits = new()
            {
                MaxItemsPerRun = 3,
                MaxBytesPerRun = 10_000,
            },
            TargetFreeBytes = 5_000,
            ApprovedRankingPolicyVersion = 2,
        };

    /// <summary>One library's store behind the shape both interfaces share.</summary>
    private sealed class PolicyStore
    {
        private readonly Func<CancellationToken, Task<AutomationPolicySettings>> _getCurrent;
        private readonly Func<int, CancellationToken, Task<IReadOnlyList<AutomationPolicySettings>>> _getHistory;
        private readonly Func<AutomationPolicySettings, CancellationToken, Task<AutomationPolicySettings>> _save;

        public PolicyStore(IMovieAutomationPolicyStore store)
        {
            _getCurrent = store.GetCurrentAsync;
            _save = store.SaveNewVersionAsync;
            _getHistory = store.GetHistoryAsync;
        }

        public PolicyStore(ITvAutomationPolicyStore store)
        {
            _getCurrent = store.GetCurrentAsync;
            _save = store.SaveNewVersionAsync;
            _getHistory = store.GetHistoryAsync;
        }

        public Task<AutomationPolicySettings> GetCurrentAsync() =>
            _getCurrent(CancellationToken.None);

        public Task<AutomationPolicySettings> SaveNewVersionAsync(AutomationPolicySettings policy) =>
            _save(policy, CancellationToken.None);

        public Task<IReadOnlyList<AutomationPolicySettings>> GetHistoryAsync(int limit) =>
            _getHistory(limit, CancellationToken.None);
    }
}
