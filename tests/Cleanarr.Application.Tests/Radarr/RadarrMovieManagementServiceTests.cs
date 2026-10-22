using Cleanarr.Application.Protection;
using Cleanarr.Application.Radarr;
using Cleanarr.Application.Ranking;
using Cleanarr.Application.Scoring;
using Cleanarr.Application.Tmdb;
using Cleanarr.Domain.Eligibility;
using Cleanarr.Domain.Movies;
using Cleanarr.Domain.Protection;
using Cleanarr.Domain.Ranking;
using Cleanarr.Domain.Scoring;
using Cleanarr.Domain.Time;
using Cleanarr.Radarr;

namespace Cleanarr.Application.Tests.Radarr;

public sealed class RadarrMovieManagementServiceTests
{
    private static readonly DateTimeOffset Now = new(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task DeleteMovieAsync_WhenStillEligibleAndUnprotected_Deletes()
    {
        var harness = new Harness();

        await harness
            .CreateService()
            .DeleteMovieAsync(42, 603);

        Assert.Equal([42], harness.Client.DeletedMovieIds);
    }

    [Fact]
    public async Task DeleteMovieAsync_WhenRadarrIdNowBelongsToAnotherMovie_DoesNotDelete()
    {
        var harness = new Harness();
        harness.Client.Movies = [Movie(tmdbId: 604)];

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => harness
            .CreateService()
            .DeleteMovieAsync(42, 603));

        Assert.Contains("no longer matches", exception.Message);
        Assert.Empty(harness.Client.DeletedMovieIds);
    }

    [Fact]
    public async Task DeleteMovieAsync_WhenMovieNoLongerExists_DoesNotDelete()
    {
        var harness = new Harness();
        harness.Client.Movies = [];

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => harness
            .CreateService()
            .DeleteMovieAsync(42, 603));

        Assert.Contains("no longer exists", exception.Message);
        Assert.Empty(harness.Client.DeletedMovieIds);
    }

    [Theory]
    [InlineData(ProtectionReason.AllowlistedMovie)]
    [InlineData(ProtectionReason.Manual)]
    public async Task DeleteMovieAsync_WhenMovieWasProtectedAfterTheRankingRun_RefusesWithoutDeleting(
        ProtectionReason reason)
    {
        var harness = new Harness();
        harness.Rules.Add(Rule(reason, "603"));

        var exception = await AssertRefusedAsync(harness);

        Assert.Contains($"{reason}: TMDb movie ID 603", exception.Message);
        Assert.DoesNotContain("cannot be interpreted", exception.Message);
    }

    [Fact]
    public async Task DeleteMovieAsync_WhenCurrentCreditsMatchAProtectedPerson_Refuses()
    {
        var harness = new Harness();
        harness.Rules.Add(Rule(ProtectionReason.AllowlistedPerson, "31", nameof(CreditRole.Director)));

        var exception = await AssertRefusedAsync(harness);

        Assert.Contains("Matches allowlisted TMDb person 31 in the Director role", exception.Message);
    }

    [Fact]
    public async Task DeleteMovieAsync_WhenActiveRulesDoNotMatchTheMovie_Deletes()
    {
        var harness = new Harness();
        harness.Rules.Add(Rule(ProtectionReason.AllowlistedMovie, "604"));
        harness.Rules.Add(Rule(ProtectionReason.Manual, "605"));
        harness.Rules.Add(Rule(ProtectionReason.AllowlistedPerson, "31", nameof(CreditRole.Cast)));
        harness.Rules.Add(Rule(ProtectionReason.AllowlistedCompany, "10"));
        harness.Rules.Add(Rule(ProtectionReason.RadarrTag, "5"));
        harness.Client.Movies = [Movie(tags: [4])];

        await harness
            .CreateService()
            .DeleteMovieAsync(42, 603);

        Assert.Equal([42], harness.Client.DeletedMovieIds);
    }

    [Fact]
    public async Task DeleteMovieAsync_WhenPersonRulesExistAndCreditsAreUnavailable_Refuses()
    {
        var harness = new Harness();
        harness.Rules.Add(Rule(ProtectionReason.AllowlistedPerson, "77", nameof(CreditRole.Cast)));
        harness.Metadata.Failure = new HttpRequestException("TMDb is unavailable.");

        var exception = await AssertRefusedAsync(harness);

        Assert.Contains(nameof(ProtectionReason.MissingRequiredData), exception.Message);
    }

    [Fact]
    public async Task DeleteMovieAsync_WhenNoPersonOrCompanyRulesExist_DoesNotRequireCredits()
    {
        var harness = new Harness();
        harness.Metadata.Failure = new HttpRequestException("TMDb is unavailable.");

        await harness
            .CreateService()
            .DeleteMovieAsync(42, 603);

        Assert.Equal([42], harness.Client.DeletedMovieIds);
        Assert.Equal(0, harness.Metadata.Calls);
    }

    [Fact]
    public async Task DeleteMovieAsync_WhenOnlyACompanyRuleExists_FetchesCreditsAndRefusesAMatch()
    {
        var harness = new Harness();
        harness.Rules.Add(Rule(ProtectionReason.AllowlistedCompany, "9"));

        var exception = await AssertRefusedAsync(harness);

        Assert.Contains(nameof(ProtectionReason.AllowlistedCompany), exception.Message);
        Assert.Equal(1, harness.Metadata.Calls);
    }

    [Fact]
    public async Task DeleteMovieAsync_WhenAnActiveRuleCannotBeInterpreted_Refuses()
    {
        var harness = new Harness();
        harness.Rules.Add(Rule(ProtectionReason.AllowlistedPerson, "31", "Producer"));

        var exception = await AssertRefusedAsync(harness);

        Assert.Contains("cannot be interpreted", exception.Message);
    }

    [Fact]
    public async Task DeleteMovieAsync_WhenAnImportListLookupTimesOut_RefusesInsteadOfPropagating()
    {
        var harness = new Harness();
        harness.Client.ImportListFailure = new TaskCanceledException("The request timed out.");

        var exception = await AssertRefusedAsync(harness);

        Assert.Contains("import-list membership is unavailable", exception.Message);
    }

    [Fact]
    public async Task DeleteMovieAsync_WhenTheCallerCancels_PropagatesCancellationWithoutDeleting()
    {
        var harness = new Harness();
        using var cancellation = new CancellationTokenSource();
        await cancellation.CancelAsync();
        harness.Client.ImportListFailure = new OperationCanceledException(cancellation.Token);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => harness
            .CreateService()
            .DeleteMovieAsync(42, 603, cancellation.Token));

        Assert.Empty(harness.Client.DeletedMovieIds);
    }

    [Fact]
    public async Task DeleteMovieAsync_WhenRadarrNowTagsTheMovieWithAProtectionTag_Refuses()
    {
        var harness = new Harness();
        harness.Rules.Add(Rule(ProtectionReason.RadarrTag, "4"));
        harness.Client.Movies = [Movie(tags: [4])];

        var exception = await AssertRefusedAsync(harness);

        Assert.Contains("Carries configured Radarr protection tag 4", exception.Message);
    }

    [Fact]
    public async Task DeleteMovieAsync_WhenMovieIsNowOnAnImportList_Refuses()
    {
        var harness = new Harness();
        harness.Client.ImportListTmdbIds = [603];

        var exception = await AssertRefusedAsync(harness);

        Assert.Contains(nameof(ProtectionReason.RadarrList), exception.Message);
    }

    [Fact]
    public async Task DeleteMovieAsync_WhenImportListMembershipIsUnavailable_Refuses()
    {
        var harness = new Harness();
        harness.Client.ImportListFailure = new HttpRequestException("Import lists are unavailable.");

        var exception = await AssertRefusedAsync(harness);

        Assert.Contains("import-list membership is unavailable", exception.Message);
    }

    [Fact]
    public async Task DeleteMovieAsync_WhenListProtectionIsDisabled_DoesNotRequireImportLists()
    {
        var harness = new Harness();
        harness.Policy = Policy() with
        {
            ProtectRadarrListMovies = false,
        };

        harness.Client.ImportListFailure = new HttpRequestException("Import lists are unavailable.");

        await harness
            .CreateService()
            .DeleteMovieAsync(42, 603);

        Assert.Equal([42], harness.Client.DeletedMovieIds);
    }

    [Fact]
    public async Task DeleteMovieAsync_WhenMovieNoLongerHasAFile_RefusesAsIneligible()
    {
        var harness = new Harness();
        harness.Client.Movies = [Movie(hasFile: false)];

        var exception = await AssertRefusedAsync(harness);

        Assert.Contains(nameof(EligibilityReason.NoFile), exception.Message);
    }

    [Fact]
    public async Task DeleteMovieAsync_WhenRadarrNowReportsARecentAddition_Refuses()
    {
        var harness = new Harness();
        harness.Client.Movies = [Movie(added: Now.AddDays(-2))];

        var exception = await AssertRefusedAsync(harness);

        Assert.Contains(nameof(ProtectionReason.RecentlyAddedGracePeriod), exception.Message);
    }

    [Fact]
    public async Task DeleteMovieAsync_WhenAnOldRadarrRecordHasARecentlyImportedFile_Refuses()
    {
        var harness = new Harness();
        harness.Client.Movies = [Movie(added: Now.AddYears(-3), fileImported: Now.AddDays(-2))];

        var exception = await AssertRefusedAsync(harness);

        Assert.Contains(nameof(ProtectionReason.RecentlyAddedGracePeriod), exception.Message);
    }

    [Fact]
    public async Task DeleteMovieAsync_WhenRadarrDoesNotReportTheFileImportDate_Refuses()
    {
        var harness = new Harness();
        harness.Client.Movies = [Movie(fileImportDateKnown: false)];

        var exception = await AssertRefusedAsync(harness);

        Assert.Contains($"{ProtectionReason.MissingRequiredData}: The date the movie was added", exception.Message);
    }

    [Fact]
    public async Task DeleteMovieAsync_WhenRankingWatchDataIsStale_Refuses()
    {
        var harness = new Harness();
        harness.Snapshots[603] = Snapshot(calculatedAtUtc: Now.AddDays(-8));

        var exception = await AssertRefusedAsync(harness);

        Assert.Contains("stale", exception.Message);
    }

    [Fact]
    public async Task DeleteMovieAsync_WhenRankingWatchDataIsFutureDated_Refuses()
    {
        var harness = new Harness();
        harness.Snapshots[603] = Snapshot(calculatedAtUtc: Now.AddDays(1));

        var exception = await AssertRefusedAsync(harness);

        Assert.Contains("dated in the future", exception.Message);
    }

    [Fact]
    public async Task DeleteMovieAsync_WhenRankingWatchDataWasUnavailable_Refuses()
    {
        var harness = new Harness();
        harness.Snapshots[603] = Snapshot() with
        {
            DistinctViewersInLookback = null,
        };

        var exception = await AssertRefusedAsync(harness);

        Assert.Contains("Watch activity data is unavailable", exception.Message);
    }

    [Fact]
    public async Task DeleteMovieAsync_WhenMovieIsMissingFromTheLatestRanking_Refuses()
    {
        var harness = new Harness();
        harness.Snapshots.Clear();

        var exception = await AssertRefusedAsync(harness);

        Assert.Contains("latest completed ranking", exception.Message);
    }

    [Fact]
    public async Task DeleteMovieAsync_WhenTheRankingRecordedADifferentRadarrRecord_Refuses()
    {
        var harness = new Harness();
        harness.Snapshots[603] = Snapshot(radarrId: 41);

        var exception = await AssertRefusedAsync(harness);

        Assert.Contains("different Radarr record", exception.Message);
    }

    private static async Task<DeletionRefusedException> AssertRefusedAsync(Harness harness)
    {
        var exception = await Assert.ThrowsAsync<DeletionRefusedException>(() => harness
            .CreateService()
            .DeleteMovieAsync(42, 603));

        Assert.Empty(harness.Client.DeletedMovieIds);
        Assert.NotEmpty(exception.Reasons);

        return exception;
    }

    private static RadarrMovie Movie(
        int tmdbId = 603,
        bool hasFile = true,
        DateTimeOffset? added = null,
        IReadOnlyList<int>? tags = null,
        DateTimeOffset? fileImported = null,
        bool fileImportDateKnown = true) =>
        new()
        {
            Id = 42,
            TmdbId = tmdbId,
            Title = "The Matrix",
            Year = 1999,
            HasFile = hasFile,
            SizeOnDisk = hasFile
                ? 1_000
                : 0,
            MovieFile = hasFile
                ? new()
                {
                    Size = 1_000,
                    DateAdded = fileImportDateKnown
                        ? fileImported ?? Now.AddYears(-2)
                        : null,
                }
                : null,
            ReleaseDate = Now.AddYears(-5),
            Added = added ?? Now.AddYears(-2),
            Tags = tags ?? [],
        };

    private static RankingSnapshot Snapshot(DateTimeOffset? calculatedAtUtc = null, int radarrId = 42)
    {
        var asOfUtc = calculatedAtUtc ?? Now.AddHours(-1);

        return new()
        {
            RunId = Guid.NewGuid(),
            Movie = new()
            {
                TmdbId = 603,
                RadarrId = radarrId,
            },
            Eligibility = EligibilityResult.Eligible(),
            Protection = ProtectionResult.NotProtected(),
            Score = new()
            {
                Contributions = [],
                PolicyVersion = 1,
                CalculatedAtUtc = asOfUtc,
            },
            ReclaimableBytes = 1_000,
            DistinctViewersInLookback = 0,
            SourceDataTimestamps = new Dictionary<string, DateTimeOffset?>
            {
                [RankingInputGatherer.SourceNames.Radarr] = asOfUtc,
                [RankingInputGatherer.SourceNames.Tautulli] = asOfUtc,
                [RankingInputGatherer.SourceNames.Tmdb] = asOfUtc,
            },
            PolicyVersion = 1,
            CalculatedAtUtc = asOfUtc,
        };
    }

    private static ScoringPolicyContext Policy() =>
        new()
        {
            PolicyVersion = 1,
            PostReleaseGracePeriod = TimeSpan.FromDays(30),
            WatchLookbackWindow = TimeSpan.FromDays(365),
            DataFreshnessThreshold = TimeSpan.FromDays(7),
            RecentlyAddedGracePeriod = TimeSpan.FromDays(30),
            FreeSpaceBufferBytes = 0,
        };

    private static ProtectionRuleDefinition Rule(ProtectionReason reason, string externalId, string? role = null) =>
        new()
        {
            Id = Guid.NewGuid(),
            Reason = reason,
            ExternalId = externalId,
            DisplayLabel = $"{reason} {externalId}",
            Role = role,
            IsActive = true,
            CreatedUtc = Now,
            UpdatedUtc = Now,
        };

    private sealed class Harness
    {
        public FakeClient Client { get; } = new();

        public Dictionary<int, RankingSnapshot> Snapshots { get; } = new()
        {
            [603] = Snapshot(),
        };

        public ScoringPolicyContext Policy { get; set; } = RadarrMovieManagementServiceTests.Policy();

        public List<ProtectionRuleDefinition> Rules { get; } = [];

        public FakeMetadataProvider Metadata { get; } = new();

        public RadarrMovieManagementService CreateService() =>
            new(Client,
                new FakeSnapshotStore(Snapshots),
                new FakePolicyStore(Policy),
                new FakeProtectionRuleStore(Rules),
                new RadarrImportListProvider(Client),
                Metadata,
                new EligibilityEvaluator(),
                new MovieProtectionEvaluator(new ProtectionEvaluator()),
                new FrozenClock(Now));
    }

    private sealed class FakeClient : IRadarrClient
    {
        public IReadOnlyList<RadarrMovie> Movies { get; set; } = [Movie()];

        public IReadOnlyList<int> ImportListTmdbIds { get; set; } = [];

        public Exception? ImportListFailure { get; set; }

        public List<int> DeletedMovieIds { get; } = [];

        public Task<RadarrSystemStatus> GetSystemStatusAsync(CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<RadarrMovie[]> GetMoviesAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(Movies.ToArray());

        public Task<RadarrImportListMovie[]> GetImportListMoviesAsync(CancellationToken cancellationToken = default) =>
            ImportListFailure is null
                ? Task.FromResult(ImportListTmdbIds
                    .Select(tmdbId => new RadarrImportListMovie
                    {
                        TmdbId = tmdbId,
                    })
                    .ToArray())
                : Task.FromException<RadarrImportListMovie[]>(ImportListFailure);

        public Task DeleteMovieAsync(int movieId, CancellationToken cancellationToken = default)
        {
            DeletedMovieIds.Add(movieId);

            return Task.CompletedTask;
        }
    }

    private sealed class FakeSnapshotStore(IReadOnlyDictionary<int, RankingSnapshot> snapshots) : IRankingSnapshotStore
    {
        public Task SaveAsync(
            Guid runId,
            IReadOnlyList<RankingSnapshot> snapshotsToSave,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<RankingSnapshot>> GetLatestAsync(CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Deletion must look up only the target movie's snapshot.");

        public Task<RankingSnapshot?> GetLatestForMovieAsync(
            int tmdbId,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(snapshots.GetValueOrDefault(tmdbId));
    }

    private sealed class FakePolicyStore(ScoringPolicyContext policy) : IScoringPolicyStore
    {
        public Task<ScoringPolicyDefinition> GetCurrentDefinitionAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new ScoringPolicyDefinition
            {
                Policy = policy,
                RuleSettings = [],
            });

        public Task<ScoringPolicyDefinition> SaveNewVersionAsync(
            ScoringPolicyContext newPolicy,
            IReadOnlyList<ScoringRuleSetting> ruleSettings,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }

    private sealed class FakeProtectionRuleStore(IReadOnlyList<ProtectionRuleDefinition> rules) : IProtectionRuleStore
    {
        public Task<IReadOnlyList<ProtectionRuleDefinition>> GetActiveRulesAsync(
            CancellationToken cancellationToken = default) =>
            Task.FromResult(rules);

        public Task<ProtectionRuleDefinition> AddOrUpdateAsync(
            ProtectionRuleDefinition rule,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task DeactivateAsync(Guid id, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }

    private sealed class FakeMetadataProvider : ITmdbMovieMetadataProvider
    {
        public Exception? Failure { get; set; }

        public int Calls { get; private set; }

        public Task<MovieCredits> GetCreditsAsync(int tmdbMovieId, CancellationToken cancellationToken = default)
        {
            Calls++;

            return Failure is null
                ? Task.FromResult(new MovieCredits
                {
                    People =
                    [
                        new()
                        {
                            TmdbPersonId = 31,
                            DisplayName = "Synthetic Director",
                            Role = CreditRole.Director,
                        },
                    ],
                    ProductionCompanyTmdbIds = [9],
                })
                : Task.FromException<MovieCredits>(Failure);
        }
    }
}
