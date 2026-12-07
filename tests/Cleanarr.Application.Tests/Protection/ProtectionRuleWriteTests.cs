using Cleanarr.Application.Protection;
using Cleanarr.Application.Scoring;
using Cleanarr.Application.Settings;
using Cleanarr.Application.Television;
using Cleanarr.Application.Tests.Automation;
using Cleanarr.Application.Tests.Requests;
using Cleanarr.Application.Tests.Television;
using Cleanarr.Domain.Protection;
using Cleanarr.Domain.Scoring;
using Microsoft.Extensions.Logging;

namespace Cleanarr.Application.Tests.Protection;

/// <summary>
///     A protection add or removal the admin started is a safety write: it must finish even when the page that started
///     it closes (its token is cancelled mid-write), and a failure must be logged and rethrown, never swallowed.
/// </summary>
public sealed class ProtectionRuleWriteTests
{
    private const string Title = "A Secret Show Title";

    [Fact]
    public async Task TvSave_CompletesWhenThePageTokenIsCancelledMidSave()
    {
        var store = new GatedTvStore();
        var logger = new CapturingLogger<TvRankingSettingsService>();
        var service = TvService(store, logger);
        using var page = new CancellationTokenSource();

        var save = service.SaveProtectionRuleAsync(SeasonRule(), page.Token);
        await store.Gate.Entered.Task;
        await page.CancelAsync();
        store.Gate.Release.SetResult();

        var saved = await save;

        Assert.False(store.Gate.CancelledWhenWritten);
        Assert.Equal(TvProtectionKind.Season, Assert.Single(store.Saved).Kind);
        Assert.NotEqual(Guid.Empty, saved.Id);
        Assert.Contains(logger.Entries,
            e => e.Level == LogLevel.Information && e.Message.Contains("completed after the page", StringComparison.Ordinal));
        AssertNoTitle(logger);
    }

    [Fact]
    public async Task TvSave_CompletesWhenThePageTokenWasCancelledBeforeTheCall()
    {
        var store = new GatedTvStore();
        var service = TvService(store, new());
        using var page = new CancellationTokenSource();
        await page.CancelAsync();
        store.Gate.Release.SetResult();

        await service.SaveProtectionRuleAsync(SeasonRule(), page.Token);

        Assert.Single(store.Saved);
    }

    [Fact]
    public async Task TvDeactivate_CompletesWhenThePageTokenIsCancelledMidWrite()
    {
        var store = new GatedTvStore();
        var service = TvService(store, new());
        using var page = new CancellationTokenSource();
        var id = Guid.NewGuid();

        var deactivate = service.DeactivateProtectionRuleAsync(id, page.Token);
        await store.Gate.Entered.Task;
        await page.CancelAsync();
        store.Gate.Release.SetResult();
        await deactivate;

        Assert.False(store.Gate.CancelledWhenWritten);
        Assert.Equal(id, Assert.Single(store.Deactivated));
    }

    [Fact]
    public async Task TvSave_FailureIsLoggedAndRethrown_WithoutTheTitleOrExceptionText()
    {
        var store = new GatedTvStore
        {
            Gate =
            {
                Failure = new InvalidOperationException($"database is locked while saving {Title}"),
            },
        };

        var logger = new CapturingLogger<TvRankingSettingsService>();
        var service = TvService(store, logger);
        using var page = new CancellationTokenSource();

        var save = service.SaveProtectionRuleAsync(SeasonRule(), page.Token);
        await store.Gate.Entered.Task;
        await page.CancelAsync();
        store.Gate.Release.SetResult();

        await Assert.ThrowsAsync<InvalidOperationException>(() => save);

        var error = Assert.Single(logger.Entries, e => e.Level == LogLevel.Error);
        Assert.Contains("TV protection save", error.Message, StringComparison.Ordinal);
        Assert.Contains("101", error.Message, StringComparison.Ordinal);
        Assert.Contains(nameof(InvalidOperationException), error.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("database is locked", error.Message, StringComparison.Ordinal);
        AssertNoTitle(logger);
        Assert.Empty(store.Saved);
    }

    [Fact]
    public async Task TvDeactivate_FailureIsLoggedAndRethrown()
    {
        var store = new GatedTvStore
        {
            Gate =
            {
                Failure = new InvalidOperationException("database is locked"),
            },
        };

        var logger = new CapturingLogger<TvRankingSettingsService>();
        store.Gate.Release.SetResult();

        await Assert.ThrowsAsync<InvalidOperationException>(() => TvService(store, logger)
            .DeactivateProtectionRuleAsync(Guid.NewGuid()));

        Assert.Contains(logger.Entries,
            e => e.Level == LogLevel.Error && e.Message.Contains("TV protection deactivation", StringComparison.Ordinal));
    }

    [Fact]
    public async Task TvSave_TimeoutIsLoggedAndSurfacesAsTimeout_NotAsCancellation()
    {
        // The pages swallow an OperationCanceledException once their own token is cancelled, so a timeout must not
        // look like one, or a lost save would vanish without a trace on a closed page.
        var store = new GatedTvStore();
        var logger = new CapturingLogger<TvRankingSettingsService>();

        var service = new TvRankingSettingsService(new TvMemoryStores(), store, new FakeSeerrRequestHistoryProvider(), logger)
        {
            ProtectionWriteTimeout = TimeSpan.FromMilliseconds(50),
        };

        using var page = new CancellationTokenSource();
        await page.CancelAsync();

        await Assert.ThrowsAsync<TimeoutException>(() => service.SaveProtectionRuleAsync(SeasonRule(), page.Token));

        Assert.Contains(logger.Entries,
            e => e.Level == LogLevel.Error && e.Message.Contains("did not finish within", StringComparison.Ordinal));
        Assert.Empty(store.Saved);
    }

    [Fact]
    public async Task MovieSave_CompletesWhenThePageTokenIsCancelledMidSave()
    {
        var store = new GatedMovieStore();
        var logger = new CapturingLogger<RankingSettingsService>();
        var service = MovieService(store, logger);
        using var page = new CancellationTokenSource();

        var save = service.AddOrUpdateProtectionRuleAsync(new()
            {
                Reason = ProtectionReason.AllowlistedMovie,
                ExternalId = "603",
                DisplayLabel = Title,
            },
            page.Token);

        await store.Gate.Entered.Task;
        await page.CancelAsync();
        store.Gate.Release.SetResult();
        await save;

        Assert.False(store.Gate.CancelledWhenWritten);
        Assert.Equal("603", Assert.Single(store.Saved).ExternalId);
        Assert.Contains(logger.Entries, e => e.Level == LogLevel.Information);
        AssertNoTitle(logger);
    }

    [Fact]
    public async Task MovieDeactivate_CompletesWhenThePageTokenIsCancelledMidWrite()
    {
        var store = new GatedMovieStore();
        var service = MovieService(store, new());
        using var page = new CancellationTokenSource();
        var id = Guid.NewGuid();

        var deactivate = service.DeactivateProtectionRuleAsync(id, page.Token);
        await store.Gate.Entered.Task;
        await page.CancelAsync();
        store.Gate.Release.SetResult();
        await deactivate;

        Assert.False(store.Gate.CancelledWhenWritten);
        Assert.Equal(id, Assert.Single(store.Deactivated));
    }

    [Fact]
    public async Task MovieSave_FailureIsLoggedAndRethrown_WithoutTheTitle()
    {
        var store = new GatedMovieStore
        {
            Gate =
            {
                Failure = new InvalidOperationException("database is locked"),
            },
        };

        var logger = new CapturingLogger<RankingSettingsService>();
        store.Gate.Release.SetResult();

        await Assert.ThrowsAsync<InvalidOperationException>(() => MovieService(store, logger)
            .AddOrUpdateProtectionRuleAsync(new()
            {
                Reason = ProtectionReason.AllowlistedMovie,
                ExternalId = "603",
                DisplayLabel = Title,
            }));

        var error = Assert.Single(logger.Entries, e => e.Level == LogLevel.Error);
        Assert.Contains("Movie protection save for AllowlistedMovie 603", error.Message, StringComparison.Ordinal);
        AssertNoTitle(logger);
    }

    [Fact]
    public async Task MovieDeactivate_TimeoutSurfacesAsTimeout()
    {
        var store = new GatedMovieStore();
        var logger = new CapturingLogger<RankingSettingsService>();

        var service = new RankingSettingsService(new UnusedPolicyStore(), store, [], new FakeSeerrRequestHistoryProvider(), logger)
        {
            ProtectionWriteTimeout = TimeSpan.FromMilliseconds(50),
        };

        await Assert.ThrowsAsync<TimeoutException>(() => service.DeactivateProtectionRuleAsync(Guid.NewGuid()));

        Assert.Contains(logger.Entries, e => e.Level == LogLevel.Error);
        Assert.Empty(store.Deactivated);
    }

    private static TvProtectionRule SeasonRule() =>
        new()
        {
            Kind = TvProtectionKind.Season,
            ExternalId = 101,
            SeasonNumber = 2,
            DisplayLabel = Title,
        };

    private static TvRankingSettingsService TvService(GatedTvStore store, CapturingLogger<TvRankingSettingsService> logger) =>
        new(new TvMemoryStores(), store, new FakeSeerrRequestHistoryProvider(), logger);

    private static RankingSettingsService MovieService(GatedMovieStore store, CapturingLogger<RankingSettingsService> logger) =>
        new(new UnusedPolicyStore(), store, [], new FakeSeerrRequestHistoryProvider(), logger);

    private static void AssertNoTitle<T>(CapturingLogger<T> logger) =>
        Assert.All(logger.Entries, e => Assert.DoesNotContain(Title, e.Message, StringComparison.Ordinal));

    /// <summary>
    ///     Holds a store write until <see cref="Release" /> completes, honouring the write's own token while it waits,
    ///     and records whether that token was cancelled when the write went ahead.
    /// </summary>
    private sealed class WriteGate
    {
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Exception? Failure { get; set; }

        public bool CancelledWhenWritten { get; private set; }

        public async Task PassAsync(CancellationToken cancellationToken)
        {
            Entered.TrySetResult();
            await Release.Task.WaitAsync(cancellationToken);
            CancelledWhenWritten = cancellationToken.IsCancellationRequested;

            if (Failure is not null)
                throw Failure;
        }
    }

    private sealed class GatedTvStore : ITvProtectionStore
    {
        public WriteGate Gate { get; init; } = new();

        public List<TvProtectionRule> Saved { get; } = [];

        public List<Guid> Deactivated { get; } = [];

        public Task<IReadOnlyList<TvProtectionRule>> GetActiveAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<TvProtectionRule>>(Saved);

        public async Task<TvProtectionRule> SaveAsync(TvProtectionRule rule, CancellationToken cancellationToken = default)
        {
            await Gate.PassAsync(cancellationToken);

            var saved = rule with
            {
                Id = Guid.NewGuid(),
            };

            Saved.Add(saved);

            return saved;
        }

        public async Task DeactivateAsync(Guid id, CancellationToken cancellationToken = default)
        {
            await Gate.PassAsync(cancellationToken);
            Deactivated.Add(id);
        }
    }

    private sealed class GatedMovieStore : IProtectionRuleStore
    {
        public WriteGate Gate { get; init; } = new();

        public List<ProtectionRuleDefinition> Saved { get; } = [];

        public List<Guid> Deactivated { get; } = [];

        public Task<IReadOnlyList<ProtectionRuleDefinition>> GetActiveRulesAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<ProtectionRuleDefinition>>(Saved);

        public async Task<ProtectionRuleDefinition> AddOrUpdateAsync(
            ProtectionRuleDefinition rule,
            CancellationToken cancellationToken = default)
        {
            await Gate.PassAsync(cancellationToken);
            Saved.Add(rule);

            return rule;
        }

        public async Task DeactivateAsync(Guid id, CancellationToken cancellationToken = default)
        {
            await Gate.PassAsync(cancellationToken);
            Deactivated.Add(id);
        }
    }

    private sealed class UnusedPolicyStore : IScoringPolicyStore
    {
        public Task<ScoringPolicyDefinition> GetCurrentDefinitionAsync(CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<ScoringPolicyDefinition> SaveNewVersionAsync(
            ScoringPolicyContext policy,
            IReadOnlyList<ScoringRuleSetting> ruleSettings,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }
}
