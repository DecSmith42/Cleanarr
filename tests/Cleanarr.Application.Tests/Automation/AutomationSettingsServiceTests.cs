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
    public async Task Save_Execute_IsRefusedWithFixedText()
    {
        var exception = await Assert.ThrowsAsync<AutomationSettingsException>(() => Service()
            .SaveAsync(AutomationLibrary.Movies,
                Input() with
                {
                    Mode = AutomationMode.Execute,
                }));

        Assert.Equal(AutomationText.ExecuteUnavailableReason, exception.Message);
        Assert.Empty(_movies.SavedPolicies);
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
                : [AutomationMode.Off, AutomationMode.DryRun],
            view.AvailableModes);
    }

    private AutomationSettingsService Service(bool volumeMode = false) =>
        new([_movies, _television], _control, _runControl, new FixedVolumeModeIndicator(volumeMode), new MutableClock(Now));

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
