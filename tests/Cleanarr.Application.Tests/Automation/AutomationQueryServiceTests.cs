using Cleanarr.Application.Automation;
using Cleanarr.Application.Deletion;
using Cleanarr.Domain.Automation;
using Microsoft.Extensions.Logging.Abstractions;
using static Cleanarr.Application.Tests.Automation.AutomationTestData;

namespace Cleanarr.Application.Tests.Automation;

public sealed class AutomationQueryServiceTests
{
    private readonly FakeAutomationSource _movies = new();
    private readonly FakeAutomationSource _television = new(AutomationLibrary.Television);
    private readonly MemoryAutomationRunStore _runs = new();
    private readonly MemoryAutomationControlStore _control = new();
    private readonly AutomationRunControl _runControl = new();
    private readonly FakeReviewService _reviews = new();

    [Fact]
    public async Task Overview_NextEligibleTimeIsTheLastCountedStartPlusTheGap()
    {
        _runs.Seed(Run(AutomationLibrary.Movies, Now.AddHours(-2)));

        // A skipped run never counts toward the cool-down.
        _runs.Seed(Run(AutomationLibrary.Movies, Now.AddHours(-1), AutomationRunStatus.Skipped));

        var overview = await Service().GetOverviewAsync();

        Assert.Equal(Now.AddHours(22), Library(overview, AutomationLibrary.Movies).NextEligibleUtc);

        // No counted run yet: no cool-down to show.
        Assert.Null(Library(overview, AutomationLibrary.Television).NextEligibleUtc);
    }

    [Fact]
    public async Task Overview_ListsLatchedExecuteRunsButNotTheRunInProgress()
    {
        var latched = _runs.Seed(Run(AutomationLibrary.Movies, Now.AddDays(-1), AutomationRunStatus.Failed) with
        {
            Mode = AutomationMode.Execute,
        });

        var running = _runs.Seed(Run(AutomationLibrary.Movies, Now, AutomationRunStatus.Running) with
        {
            Mode = AutomationMode.Execute,
        });

        using var stop = new CancellationTokenSource();
        using var registration = _runControl.Register(AutomationLibrary.Movies, running.Id, stop);

        var overview = await Service().GetOverviewAsync();

        Assert.Equal([latched.Id], Library(overview, AutomationLibrary.Movies).LatchedRuns!.Select(run => run.Id));
        Assert.Empty(Library(overview, AutomationLibrary.Television).LatchedRuns!);
    }

    [Fact]
    public async Task Overview_NextEligibleTimeOfAnExecutePolicyCountsExecuteRunsOnly()
    {
        _movies.Policy = _movies.Policy with
        {
            Mode = AutomationMode.Execute,
        };

        _runs.Seed(Run(AutomationLibrary.Movies, Now.AddHours(-1)));
        _runs.Seed(Run(AutomationLibrary.Movies, Now.AddHours(-3)) with
        {
            Mode = AutomationMode.Execute,
        });

        var overview = await Service().GetOverviewAsync();

        Assert.Equal(Now.AddHours(21), Library(overview, AutomationLibrary.Movies).NextEligibleUtc);
    }

    [Fact]
    public async Task Overview_NextEligibleTimeIsNullWhenTheModeIsOff()
    {
        _movies.Policy = _movies.Policy with
        {
            Mode = AutomationMode.Off,
        };

        _runs.Seed(Run(AutomationLibrary.Movies, Now.AddHours(-2)));

        var overview = await Service().GetOverviewAsync();

        Assert.Null(Library(overview, AutomationLibrary.Movies).NextEligibleUtc);
    }

    [Fact]
    public async Task Overview_LastRunIncludesSkippedRunsAndLastDryRunDoesNot()
    {
        var dryRun = _runs.Seed(Run(AutomationLibrary.Movies, Now.AddHours(-3)));
        var skipped = _runs.Seed(Run(AutomationLibrary.Movies, Now.AddHours(-1), AutomationRunStatus.Skipped));
        var television = _runs.Seed(Run(AutomationLibrary.Television, Now));

        var overview = await Service().GetOverviewAsync();

        var movies = Library(overview, AutomationLibrary.Movies);
        Assert.Equal(skipped, movies.LastRun);
        Assert.Equal(dryRun, movies.LastDryRun);
        Assert.Equal(television, Library(overview, AutomationLibrary.Television).LastDryRun);
        Assert.Equal([television.Id, skipped.Id, dryRun.Id], overview.RecentRuns.Select(run => run.Id));
        Assert.Equal([AutomationLibrary.Movies, AutomationLibrary.Television], overview.Libraries.Select(l => l.Library));
    }

    [Fact]
    public async Task LastDryRun_SurvivesMoreThanAHistoryPageOfNewerSkippedAndOtherLibraryRuns()
    {
        var dryRun = _runs.Seed(Run(AutomationLibrary.Movies, Now.AddDays(-60)));

        for (var index = 0; index < 120; index++)
        {
            _runs.Seed(Run(AutomationLibrary.Movies, Now.AddHours(-index - 1), AutomationRunStatus.Skipped));
            _runs.Seed(Run(AutomationLibrary.Television, Now.AddHours(-index - 1)));
        }

        var overview = await Service().GetOverviewAsync();
        var notice = await Service().GetNoticeAsync(AutomationLibrary.Movies);

        Assert.DoesNotContain(overview.RecentRuns, run => run.Id == dryRun.Id);
        Assert.Equal(dryRun, Library(overview, AutomationLibrary.Movies).LastDryRun);
        Assert.Equal(AutomationRunStatus.Skipped, Library(overview, AutomationLibrary.Movies).LastRun?.Status);
        Assert.Equal(dryRun.Id, notice.LastDryRunId);
    }

    [Fact]
    public async Task Overview_ReportsControlStateVolumeModeAndTheActiveRun()
    {
        await _control.SetPausedAsync(true, Now.AddMinutes(-5));
        using var stop = new CancellationTokenSource();
        using var registration = _runControl.Register(AutomationLibrary.Television, Guid.NewGuid(), stop);

        var overview = await Service(volumeMode: true).GetOverviewAsync();

        Assert.True(overview.Control.Paused);
        Assert.True(overview.VolumeModeConfigured);
        Assert.Equal(AutomationLibrary.Television, overview.ActiveLibrary);
        Assert.Equal(3, Library(overview, AutomationLibrary.Movies).CurrentRankingPolicyVersion);
        Assert.Equal(100 * GiB, Library(overview, AutomationLibrary.Movies).RankingFreeSpaceBufferBytes);
    }

    [Fact]
    public async Task Overview_CountsUnresolvedAttemptsPerLibrary()
    {
        _reviews.Unresolved[AutomationLibrary.Movies] = [Entry(), Entry()];
        _reviews.Unresolved[AutomationLibrary.Television] = [];

        var overview = await Service().GetOverviewAsync();

        Assert.Equal(2, Library(overview, AutomationLibrary.Movies).UnresolvedAttempts);
        Assert.Equal(0, Library(overview, AutomationLibrary.Television).UnresolvedAttempts);
    }

    [Fact]
    public async Task Overview_UnresolvedAttemptsAreNullWhenTheyCannotBeRead()
    {
        _reviews.Failure = new InvalidOperationException("Synthetic database failure.");
        _runs.Seed(Run(AutomationLibrary.Movies, Now.AddHours(-2)));

        var overview = await Service().GetOverviewAsync();

        var movies = Library(overview, AutomationLibrary.Movies);
        Assert.Null(movies.UnresolvedAttempts);
        Assert.NotNull(movies.LastDryRun);
        Assert.Null(Library(overview, AutomationLibrary.Television).UnresolvedAttempts);
    }

    [Fact]
    public async Task Overview_CountsTheSameFirstCandidateRefusedInConsecutiveDryRuns()
    {
        // Oldest first: a run whose first item would delete ends the streak.
        _runs.Seed(Run(AutomationLibrary.Movies, Now.AddHours(-5)), Item(0, 1, AutomationItemOutcome.WouldDelete));
        _runs.Seed(Run(AutomationLibrary.Movies, Now.AddHours(-4)), Item(0, 1, AutomationItemOutcome.WouldRefuse, "old"));
        _runs.Seed(Run(AutomationLibrary.Movies, Now.AddHours(-3)), Item(0, 1, AutomationItemOutcome.WouldRefuse, "older"));

        // Skipped runs have no items and are passed over.
        _runs.Seed(Run(AutomationLibrary.Movies, Now.AddHours(-2), AutomationRunStatus.Skipped));

        _runs.Seed(Run(AutomationLibrary.Movies, Now.AddHours(-1)),
            Item(0, 1, AutomationItemOutcome.WouldRefuse, "latest-a", "latest-b"),
            Item(1, 2, AutomationItemOutcome.WouldDelete));

        var movies = Library(await Service().GetOverviewAsync(), AutomationLibrary.Movies);

        Assert.Equal(3, movies.FirstCandidateRefusedRuns);
        Assert.Equal(["latest-a", "latest-b"], movies.FirstCandidateRefusalReasons);
    }

    [Fact]
    public async Task Overview_ADifferentFirstCandidateEndsTheStreak()
    {
        _runs.Seed(Run(AutomationLibrary.Movies, Now.AddHours(-2)), Item(0, 9, AutomationItemOutcome.WouldRefuse, "other"));
        _runs.Seed(Run(AutomationLibrary.Movies, Now.AddHours(-1)), Item(0, 1, AutomationItemOutcome.WouldRefuse, "latest"));

        var movies = Library(await Service().GetOverviewAsync(), AutomationLibrary.Movies);

        Assert.Equal(1, movies.FirstCandidateRefusedRuns);
        Assert.Equal(["latest"], movies.FirstCandidateRefusalReasons);
    }

    [Fact]
    public async Task Overview_NoRefusedFirstCandidate_IsZero()
    {
        _runs.Seed(Run(AutomationLibrary.Movies, Now.AddHours(-1)), Item(0, 1, AutomationItemOutcome.WouldDelete));

        var movies = Library(await Service().GetOverviewAsync(), AutomationLibrary.Movies);

        Assert.Equal(0, movies.FirstCandidateRefusedRuns);
        Assert.Empty(movies.FirstCandidateRefusalReasons);
    }

    [Fact]
    public async Task Notice_ReportsPauseModeActiveLibraryAndTheLastDryRun()
    {
        var dryRun = _runs.Seed(Run(AutomationLibrary.Television, Now.AddHours(-2)));
        _runs.Seed(Run(AutomationLibrary.Television, Now.AddHours(-1), AutomationRunStatus.Skipped));
        _runs.Seed(Run(AutomationLibrary.Movies, Now));
        await _control.SetPausedAsync(true, Now);
        using var stop = new CancellationTokenSource();
        using var registration = _runControl.Register(AutomationLibrary.Movies, Guid.NewGuid(), stop);

        var notice = await Service().GetNoticeAsync(AutomationLibrary.Television);

        Assert.True(notice.Paused);
        Assert.Equal(AutomationMode.DryRun, notice.Mode);
        Assert.Equal(AutomationLibrary.Movies, notice.ActiveLibrary);
        Assert.Equal(dryRun.Id, notice.LastDryRunId);
    }

    [Fact]
    public async Task GetRun_ReturnsTheRunWithItsItems()
    {
        var run = _runs.Seed(Run(AutomationLibrary.Movies, Now), Item(0, 1, AutomationItemOutcome.WouldDelete));

        var detail = await Service().GetRunAsync(run.Id);

        Assert.NotNull(detail);
        Assert.Equal(run, detail.Run);
        Assert.Single(detail.Items);
        Assert.Null(await Service().GetRunAsync(Guid.NewGuid()));
    }

    private AutomationQueryService Service(bool volumeMode = false) =>
        new([_television, _movies],
            _runs,
            _control,
            _runControl,
            _reviews,
            new FixedMasterSwitch(false),
            new FixedVolumeModeIndicator(volumeMode),
            NullLogger<AutomationQueryService>.Instance);

    private static AutomationLibraryStatus Library(AutomationOverview overview, AutomationLibrary library) =>
        Assert.Single(overview.Libraries, status => status.Library == library);

    private static AutomationRunRecord Run(
        AutomationLibrary library,
        DateTimeOffset startedUtc,
        AutomationRunStatus status = AutomationRunStatus.Completed) =>
        new()
        {
            Id = Guid.NewGuid(),
            Library = library,
            Mode = AutomationMode.DryRun,
            Trigger = AutomationRunTrigger.Scheduled,
            Status = status,
            SkipReason = status == AutomationRunStatus.Skipped
                ? AutomationSkipReason.KillSwitch
                : null,
            AutomationPolicyVersion = 1,
            MaxItemsPerRun = 5,
            StartedUtc = startedUtc,
        };

    private static AutomationRunItemRecord Item(
        int position,
        int managerId,
        AutomationItemOutcome outcome,
        params string[] reasons) =>
        new()
        {
            Position = position,
            MediaKind = DeletionMediaKind.Movie,
            ManagerId = managerId,
            TmdbId = 600 + managerId,
            ExpectedBytes = GiB,
            CumulativeExpectedBytes = GiB,
            RankingScore = 1,
            Outcome = outcome,
            RecordedUtc = Now,
            Reasons = reasons,
        };

    private static DeletionAuditEntry Entry() =>
        new()
        {
            Id = Guid.NewGuid(),
            MediaKind = DeletionMediaKind.Movie,
            ManagerId = 1,
            Trigger = DeletionTrigger.SingleRow,
            AttemptedUtc = Now,
            Outcome = DeletionAuditOutcome.Pending,
        };

    private sealed class FakeReviewService : IDeletionReviewService
    {
        public Dictionary<AutomationLibrary, IReadOnlyList<DeletionAuditEntry>> Unresolved { get; } = [];

        public Exception? Failure { get; set; }

        public Task<IReadOnlyList<DeletionAuditEntry>> GetUnresolvedAsync(
            AutomationLibrary? library = null,
            CancellationToken cancellationToken = default) =>
            Failure is not null
                ? Task.FromException<IReadOnlyList<DeletionAuditEntry>>(Failure)
                : Task.FromResult(Unresolved.GetValueOrDefault(library!.Value) ?? []);

        public Task<IReadOnlyDictionary<Guid, DeletionReviewHint>> GetHintsAsync(
            IReadOnlyList<DeletionAuditEntry> entries,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("The overview never reads Radarr or Sonarr.");

        public Task ReviewAsync(
            Guid auditId,
            DeletionAuditResolution resolution,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }
}
