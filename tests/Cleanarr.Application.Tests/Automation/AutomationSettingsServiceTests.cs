using Cleanarr.Application.Automation;
using Cleanarr.Domain.Automation;
using static Cleanarr.Application.Tests.Automation.AutomationTestData;

namespace Cleanarr.Application.Tests.Automation;

public sealed class AutomationSettingsServiceTests
{
    private readonly FakeAutomationSource _movies = new();
    private readonly FakeAutomationSource _television = new(AutomationLibrary.Television);
    private readonly MemoryAutomationControlStore _control = new();
    private readonly AutomationRunControl _runControl = new();
    private readonly MemoryAutomationRunStore _runs = new();
    private readonly FixedMasterSwitch _masterSwitch = new(true);
    private readonly MutableClock _clock = new(Now);

    [Fact]
    public async Task Save_ApprovesAgainstTheCurrentRankingPolicyAndSavesOnlyThatLibrary()
    {
        _movies.RankingPolicy = _movies.RankingPolicy with
        {
            Version = 7,
        };

        var saved = await Service().SaveAsync(AutomationLibrary.Movies, Input());

        Assert.Equal(2, saved.Version);
        Assert.Equal(AutomationMode.DryRun, saved.Mode);
        Assert.Equal(7, saved.ApprovedRankingPolicyVersion);
        Assert.Equal(50 * GiB, saved.TargetFreeBytes);
        Assert.Equal(Input().Limits, saved.Limits);
        Assert.Equal(saved, Assert.Single(_movies.SavedPolicies));
        Assert.Empty(_television.SavedPolicies);
    }

    [Fact]
    public async Task Save_Execute_WhileTheMasterSwitchIsOff_IsRefusedWithFixedText()
    {
        _masterSwitch.AllowExecution = false;
        SeedDryRun(Input(), acknowledged: true);

        var exception = await Assert.ThrowsAsync<AutomationSettingsException>(() => Service()
            .SaveAsync(AutomationLibrary.Movies, ExecuteInput()));

        Assert.Equal(AutomationText.MasterSwitchOffReason, exception.Message);
        Assert.Empty(_movies.SavedPolicies);
    }

    [Theory]
    [InlineData("none")]
    [InlineData("unacknowledged")]
    [InlineData("old")]
    [InlineData("other-items")]
    [InlineData("other-bytes")]
    [InlineData("other-target")]
    [InlineData("other-library")]
    [InlineData("failed")]
    [InlineData("older-ranking-policy")]
    [InlineData("stopped-before-its-end")]
    public async Task Save_Execute_WithoutAMatchingAcknowledgedRecentDryRun_IsRefused(string seeded)
    {
        var input = Input();

        switch (seeded)
        {
            case "unacknowledged":
                SeedDryRun(input, acknowledged: false);

                break;
            case "old":
                SeedDryRun(input, acknowledged: true, startedUtc: Now.AddDays(-8));

                break;
            case "other-items":
                SeedDryRun(input with { Limits = input.Limits with { MaxItemsPerRun = 3 } }, acknowledged: true);

                break;
            case "other-bytes":
                SeedDryRun(input with { Limits = input.Limits with { MaxBytesPerRun = 11 * GiB } }, acknowledged: true);

                break;
            case "other-target":
                SeedDryRun(input with { TargetFreeBytes = 51 * GiB }, acknowledged: true);

                break;
            case "other-library":
                SeedDryRun(input, acknowledged: true, library: AutomationLibrary.Television);

                break;
            case "failed":
                SeedDryRun(input, acknowledged: true, status: AutomationRunStatus.Failed);

                break;
            case "older-ranking-policy":
                SeedDryRun(input, acknowledged: true, rankingPolicyVersion: 2);

                break;
            case "stopped-before-its-end":
                SeedDryRun(input,
                    acknowledged: true,
                    status: AutomationRunStatus.Stopped,
                    stopReason: AutomationStopReason.KillSwitch);

                break;
        }

        var exception = await Assert.ThrowsAsync<AutomationSettingsException>(() => Service()
            .SaveAsync(AutomationLibrary.Movies, ExecuteInput()));

        Assert.Equal(AutomationText.ExecuteNeedsAcknowledgedDryRunReason, exception.Message);
        Assert.Empty(_movies.SavedPolicies);
    }

    [Theory]
    [InlineData(AutomationRunStatus.Completed)]
    [InlineData(AutomationRunStatus.Stopped)]
    public async Task Save_Execute_WithAMatchingAcknowledgedDryRunFromTheLastWeek_SavesAndStopsTheRun(
        AutomationRunStatus status)
    {
        SeedDryRun(Input(), acknowledged: true, startedUtc: Now.AddDays(-6), status: status);

        using var stop = new CancellationTokenSource();
        using var registration = _runControl.Register(AutomationLibrary.Movies, Guid.NewGuid(), stop);

        var saved = await Service().SaveAsync(AutomationLibrary.Movies, ExecuteInput());

        Assert.Equal(AutomationMode.Execute, saved.Mode);
        Assert.True(stop.IsCancellationRequested);
        Assert.Equal(AutomationStopReason.PolicyChanged, _runControl.RequestedStopReason);
    }

    [Fact]
    public async Task Save_Execute_MatchesAnyQualifyingAcknowledgedDryRun_NotOnlyTheNewest()
    {
        // The older acknowledged dry-run matches; a newer one with other limits must not hide it.
        var older = SeedDryRun(Input(), acknowledged: true, startedUtc: Now.AddDays(-3));
        var newer = SeedDryRun(Input() with { TargetFreeBytes = 55 * GiB }, acknowledged: true, startedUtc: Now.AddDays(-1));

        var view = await Service().GetAsync(AutomationLibrary.Movies);

        Assert.Equal([newer.Id, older.Id], view.AcknowledgedDryRuns.Select(run => run.Id));

        var saved = await Service().SaveAsync(AutomationLibrary.Movies, ExecuteInput());

        Assert.Equal(AutomationMode.Execute, saved.Mode);

        view = await Service().GetAsync(AutomationLibrary.Movies);

        Assert.Null(view.ExecuteBlockedReason);
        Assert.Equal(older.Id, view.AcknowledgedDryRun?.Id);
    }

    [Fact]
    public async Task Get_ReportsWhyExecuteIsBlockedForTheSavedLimits()
    {
        var view = await Service().GetAsync(AutomationLibrary.Movies);

        Assert.True(view.AllowExecution);
        Assert.Equal(AutomationText.ExecuteNeedsAcknowledgedDryRunReason, view.ExecuteBlockedReason);
        Assert.Null(view.AcknowledgedDryRun);

        var run = SeedDryRun(new()
            {
                Mode = AutomationMode.DryRun,
                Limits = _movies.Policy.Limits,
                TargetFreeBytes = _movies.Policy.TargetFreeBytes,
            },
            acknowledged: true);

        view = await Service().GetAsync(AutomationLibrary.Movies);

        Assert.Null(view.ExecuteBlockedReason);
        Assert.Equal(run.Id, view.AcknowledgedDryRun?.Id);

        _masterSwitch.AllowExecution = false;
        view = await Service().GetAsync(AutomationLibrary.Movies);

        Assert.False(view.AllowExecution);
        Assert.Equal(AutomationText.MasterSwitchOffReason, view.ExecuteBlockedReason);
    }

    [Theory]
    [InlineData(AutomationMode.DryRun, AutomationRunStatus.Completed, AutomationStopReason.PlanExhausted, true)]
    [InlineData(AutomationMode.DryRun, AutomationRunStatus.Completed, AutomationStopReason.TargetProjected, true)]
    [InlineData(AutomationMode.DryRun, AutomationRunStatus.Stopped, AutomationStopReason.MaxItemsReached, true)]
    [InlineData(AutomationMode.DryRun, AutomationRunStatus.Stopped, AutomationStopReason.MaxBytesReached, true)]
    [InlineData(AutomationMode.DryRun, AutomationRunStatus.Stopped, AutomationStopReason.KillSwitch, false)]
    [InlineData(AutomationMode.DryRun, AutomationRunStatus.Stopped, AutomationStopReason.ConsecutiveRefusals, false)]
    [InlineData(AutomationMode.DryRun, AutomationRunStatus.Failed, null, false)]
    [InlineData(AutomationMode.DryRun, AutomationRunStatus.Skipped, null, false)]
    [InlineData(AutomationMode.Execute, AutomationRunStatus.Interrupted, null, true)]
    [InlineData(AutomationMode.Execute, AutomationRunStatus.Failed, null, true)]
    [InlineData(AutomationMode.Execute, AutomationRunStatus.Running, null, true)]
    [InlineData(AutomationMode.Execute, AutomationRunStatus.Stopped, AutomationStopReason.SpaceNotReclaimed, true)]
    [InlineData(AutomationMode.Execute, AutomationRunStatus.Stopped, AutomationStopReason.DeleteFailed, true)]
    [InlineData(AutomationMode.Execute, AutomationRunStatus.Stopped, AutomationStopReason.AuditUnavailable, true)]
    [InlineData(AutomationMode.Execute, AutomationRunStatus.Stopped, AutomationStopReason.KillSwitch, false)]
    [InlineData(AutomationMode.Execute, AutomationRunStatus.Completed, AutomationStopReason.TargetReached, false)]
    public async Task Acknowledge_AcceptsOnlyRunsThatNeedIt(
        AutomationMode mode,
        AutomationRunStatus status,
        AutomationStopReason? reason,
        bool accepted)
    {
        var run = _runs.Seed(Run(mode, status, reason));

        if (accepted)
        {
            await Service().AcknowledgeRunAsync(run.Id);

            Assert.Equal(Now, Assert.Single(_runs.Runs).AcknowledgedUtc);
            await Assert.ThrowsAsync<AutomationSettingsException>(() => Service().AcknowledgeRunAsync(run.Id));
        }
        else
        {
            await Assert.ThrowsAsync<AutomationSettingsException>(() => Service().AcknowledgeRunAsync(run.Id));

            Assert.Null(Assert.Single(_runs.Runs).AcknowledgedUtc);
        }
    }

    [Fact]
    public async Task Acknowledge_TheRunInProgress_IsRefused()
    {
        var run = _runs.Seed(Run(AutomationMode.Execute, AutomationRunStatus.Running, null));

        using var stop = new CancellationTokenSource();
        using var registration = _runControl.Register(AutomationLibrary.Movies, run.Id, stop);

        await Assert.ThrowsAsync<AutomationSettingsException>(() => Service().AcknowledgeRunAsync(run.Id));
        await Assert.ThrowsAsync<AutomationSettingsException>(() => Service().AcknowledgeRunAsync(Guid.NewGuid()));
        Assert.Null(Assert.Single(_runs.Runs).AcknowledgedUtc);
    }

    [Fact]
    public async Task Save_UnknownMode_IsRefused()
    {
        await Assert.ThrowsAsync<AutomationSettingsException>(() => Service()
            .SaveAsync(AutomationLibrary.Movies,
                Input() with
                {
                    Mode = (AutomationMode)99,
                }));

        Assert.Empty(_movies.SavedPolicies);
    }

    [Fact]
    public async Task Save_DryRunInVolumeMode_IsRefusedWithTheVolumeModeReason()
    {
        var exception = await Assert.ThrowsAsync<AutomationSettingsException>(() => Service(volumeMode: true)
            .SaveAsync(AutomationLibrary.Television, Input()));

        Assert.Equal(AutomationText.VolumeModeReason, exception.Message);
        Assert.Empty(_television.SavedPolicies);
    }

    [Fact]
    public async Task Save_OffInVolumeMode_IsAllowed()
    {
        var saved = await Service(volumeMode: true)
            .SaveAsync(AutomationLibrary.Movies,
                Input() with
                {
                    Mode = AutomationMode.Off,
                });

        Assert.Equal(AutomationMode.Off, saved.Mode);
    }

    [Fact]
    public async Task Save_TargetAboveTheRankingBuffer_IsRefused()
    {
        await Assert.ThrowsAsync<AutomationSettingsException>(() => Service()
            .SaveAsync(AutomationLibrary.Movies,
                Input() with
                {
                    TargetFreeBytes = 100 * GiB + 1,
                }));

        Assert.Empty(_movies.SavedPolicies);
    }

    [Fact]
    public async Task Save_Off_WithATargetAboveTheRankingBuffer_IsAllowed()
    {
        // The buffer can shrink below a saved target; turning the library off must still work.
        var saved = await Service()
            .SaveAsync(AutomationLibrary.Movies,
                Input() with
                {
                    Mode = AutomationMode.Off,
                    TargetFreeBytes = 100 * GiB + 1,
                });

        Assert.Equal(AutomationMode.Off, saved.Mode);
        Assert.Single(_movies.SavedPolicies);
    }

    [Fact]
    public async Task Save_TargetEqualToTheRankingBuffer_IsAllowed()
    {
        var saved = await Service()
            .SaveAsync(AutomationLibrary.Movies,
                Input() with
                {
                    TargetFreeBytes = 100 * GiB,
                });

        Assert.Equal(100 * GiB, saved.TargetFreeBytes);
    }

    public static TheoryData<AutomationPolicyInput> InvalidInputs =>
        new()
        {
            Input() with
            {
                TargetFreeBytes = null,
            },
            Input() with
            {
                TargetFreeBytes = 0,
            },
            Input() with
            {
                Limits = Input().Limits with
                {
                    MaxBytesPerRun = null,
                },
            },
            Input() with
            {
                Limits = Input().Limits with
                {
                    MaxItemsPerRun = 0,
                },
            },
            Input() with
            {
                Limits = Input().Limits with
                {
                    MinimumGapBetweenRuns = TimeSpan.FromHours(1),
                },
            },
        };

    [Theory]
    [MemberData(nameof(InvalidInputs))]
    public async Task Save_PolicyValidationErrors_BecomeSettingsExceptions(AutomationPolicyInput input)
    {
        var exception = await Assert.ThrowsAsync<AutomationSettingsException>(() => Service()
            .SaveAsync(AutomationLibrary.Movies, input));

        Assert.False(string.IsNullOrWhiteSpace(exception.Message));
        Assert.Empty(_movies.SavedPolicies);
    }

    [Fact]
    public async Task Save_StopsTheRunOfThatLibraryOnly()
    {
        using var stop = new CancellationTokenSource();
        using var registration = _runControl.Register(AutomationLibrary.Movies, Guid.NewGuid(), stop);

        await Service().SaveAsync(AutomationLibrary.Television, Input());
        Assert.False(stop.IsCancellationRequested);

        await Service().SaveAsync(AutomationLibrary.Movies, Input());
        Assert.True(stop.IsCancellationRequested);
        Assert.Equal(AutomationStopReason.PolicyChanged, _runControl.RequestedStopReason);
    }

    [Fact]
    public async Task Save_Refused_DoesNotStopTheRun()
    {
        using var stop = new CancellationTokenSource();
        using var registration = _runControl.Register(AutomationLibrary.Movies, Guid.NewGuid(), stop);

        await Assert.ThrowsAsync<AutomationSettingsException>(() => Service()
            .SaveAsync(AutomationLibrary.Movies,
                Input() with
                {
                    Mode = AutomationMode.Execute,
                }));

        Assert.False(stop.IsCancellationRequested);
    }

    [Fact]
    public async Task Pause_WritesTheEventThenStopsAnyRun()
    {
        using var stop = new CancellationTokenSource();
        var eventsWhenStopped = -1;
        stop.Token.Register(() => eventsWhenStopped = _control.Events.Count);
        using var registration = _runControl.Register(AutomationLibrary.Television, Guid.NewGuid(), stop);

        await Service().SetPausedAsync(true);

        Assert.Equal([(true, Now)], _control.Events);
        Assert.True(stop.IsCancellationRequested);
        Assert.Equal(1, eventsWhenStopped);
        Assert.Equal(AutomationStopReason.KillSwitch, _runControl.RequestedStopReason);
    }

    [Fact]
    public async Task Resume_WritesTheEventAndStopsNothing()
    {
        using var stop = new CancellationTokenSource();
        using var registration = _runControl.Register(AutomationLibrary.Movies, Guid.NewGuid(), stop);

        await Service().SetPausedAsync(false);

        Assert.Equal([(false, Now)], _control.Events);
        Assert.False(stop.IsCancellationRequested);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task PauseAndResume_NotifyOpenPagesWithNoRunInProgress(bool paused)
    {
        var notifications = 0;
        _runControl.Changed += () => notifications++;

        await Service().SetPausedAsync(paused);

        Assert.Equal(1, notifications);
    }

    [Fact]
    public async Task Save_NotifiesOpenPages()
    {
        var notifications = 0;
        _runControl.Changed += () => notifications++;

        await Service().SaveAsync(AutomationLibrary.Movies, Input());

        Assert.Equal(1, notifications);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Get_OffersDryRunOnlyOutsideVolumeMode(bool volumeMode)
    {
        await _movies.SavePolicyAsync(DryRunPolicy(), CancellationToken.None);

        var view = await Service(volumeMode).GetAsync(AutomationLibrary.Movies);

        Assert.Equal(AutomationLibrary.Movies, view.Library);
        Assert.Equal(_movies.Policy, view.Current);
        Assert.Equal(_movies.SavedPolicies, view.History);
        Assert.Equal(3, view.CurrentRankingPolicyVersion);
        Assert.Equal(100 * GiB, view.RankingFreeSpaceBufferBytes);
        Assert.Equal(volumeMode, view.VolumeModeConfigured);

        Assert.Equal(volumeMode
                ? [AutomationMode.Off]
                : [AutomationMode.Off, AutomationMode.DryRun, AutomationMode.Execute],
            view.AvailableModes);
    }

    private AutomationSettingsService Service(bool volumeMode = false) =>
        new([_movies, _television],
            _control,
            _runs,
            _runControl,
            _masterSwitch,
            new FixedVolumeModeIndicator(volumeMode),
            _clock);

    private static AutomationPolicyInput ExecuteInput() =>
        Input() with
        {
            Mode = AutomationMode.Execute,
        };

    private AutomationRunRecord SeedDryRun(
        AutomationPolicyInput input,
        bool acknowledged,
        DateTimeOffset? startedUtc = null,
        AutomationRunStatus status = AutomationRunStatus.Completed,
        AutomationLibrary library = AutomationLibrary.Movies,
        int rankingPolicyVersion = 3,
        AutomationStopReason? stopReason = null) =>
        _runs.Seed(Run(AutomationMode.DryRun,
                status,
                stopReason ?? (status == AutomationRunStatus.Stopped
                    ? AutomationStopReason.MaxItemsReached
                    : AutomationStopReason.PlanExhausted),
                library) with
        {
            RankingPolicyVersion = rankingPolicyVersion,
            MaxItemsPerRun = input.Limits.MaxItemsPerRun,
            MaxBytesPerRun = input.Limits.MaxBytesPerRun,
            TargetFreeBytes = input.TargetFreeBytes,
            StartedUtc = startedUtc ?? Now.AddHours(-2),
            AcknowledgedUtc = acknowledged
                ? Now.AddHours(-1)
                : null,
        });

    private static AutomationRunRecord Run(
        AutomationMode mode,
        AutomationRunStatus status,
        AutomationStopReason? reason,
        AutomationLibrary library = AutomationLibrary.Movies) =>
        new()
        {
            Id = Guid.NewGuid(),
            Library = library,
            Mode = mode,
            Trigger = mode == AutomationMode.Execute
                ? AutomationRunTrigger.Scheduled
                : AutomationRunTrigger.ManualDryRun,
            Status = status,
            StopReason = reason,
            AutomationPolicyVersion = 1,
            MaxItemsPerRun = 2,
            MaxBytesPerRun = 10 * GiB,
            TargetFreeBytes = 50 * GiB,
            StartedUtc = Now.AddHours(-2),
        };

    private static AutomationPolicyInput Input() =>
        new()
        {
            Mode = AutomationMode.DryRun,
            Limits = new()
            {
                MaxItemsPerRun = 2,
                MaxBytesPerRun = 10 * GiB,
            },
            TargetFreeBytes = 50 * GiB,
        };
}
