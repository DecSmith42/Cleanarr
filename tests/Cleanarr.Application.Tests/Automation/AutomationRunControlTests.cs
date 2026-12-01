using Cleanarr.Application.Automation;
using Cleanarr.Domain.Automation;

namespace Cleanarr.Application.Tests.Automation;

public sealed class AutomationRunControlTests
{
    [Fact]
    public void Register_ExposesTheRunUntilDisposed()
    {
        var control = new AutomationRunControl();
        var runId = Guid.NewGuid();
        using var stop = new CancellationTokenSource();

        var registration = control.Register(AutomationLibrary.Television, runId, stop);

        Assert.Equal(AutomationLibrary.Television, control.ActiveLibrary);
        Assert.Equal(runId, control.ActiveRunId);
        Assert.Null(control.RequestedStopReason);

        registration.Dispose();

        Assert.Null(control.ActiveLibrary);
        Assert.Null(control.ActiveRunId);
    }

    [Fact]
    public void SecondRegistration_ThrowsAndKeepsTheFirst()
    {
        var control = new AutomationRunControl();
        var first = Guid.NewGuid();
        using var stop = new CancellationTokenSource();
        using var other = new CancellationTokenSource();
        using var registration = control.Register(AutomationLibrary.Movies, first, stop);

        Assert.Throws<InvalidOperationException>(() =>
            control.Register(AutomationLibrary.Television, Guid.NewGuid(), other));

        Assert.Equal(AutomationLibrary.Movies, control.ActiveLibrary);
        Assert.Equal(first, control.ActiveRunId);
    }

    [Fact]
    public void RequestStop_CancelsOnlyTheMatchingLibrary()
    {
        var control = new AutomationRunControl();
        using var stop = new CancellationTokenSource();
        using var registration = control.Register(AutomationLibrary.Movies, Guid.NewGuid(), stop);

        control.RequestStop(AutomationLibrary.Television, AutomationStopReason.PolicyChanged);

        Assert.False(stop.IsCancellationRequested);
        Assert.Null(control.RequestedStopReason);

        control.RequestStop(AutomationLibrary.Movies, AutomationStopReason.PolicyChanged);

        Assert.True(stop.IsCancellationRequested);
        Assert.Equal(AutomationStopReason.PolicyChanged, control.RequestedStopReason);
    }

    [Fact]
    public void RequestStopForEitherLibrary_CancelsTheRun()
    {
        var control = new AutomationRunControl();
        using var stop = new CancellationTokenSource();
        using var registration = control.Register(AutomationLibrary.Television, Guid.NewGuid(), stop);

        control.RequestStop(null, AutomationStopReason.KillSwitch);

        Assert.True(stop.IsCancellationRequested);
        Assert.Equal(AutomationStopReason.KillSwitch, control.RequestedStopReason);
    }

    [Fact]
    public void RequestStop_KeepsTheFirstReason()
    {
        var control = new AutomationRunControl();
        using var stop = new CancellationTokenSource();
        using var registration = control.Register(AutomationLibrary.Movies, Guid.NewGuid(), stop);

        control.RequestStop(AutomationLibrary.Movies, AutomationStopReason.PolicyChanged);
        control.RequestStop(null, AutomationStopReason.KillSwitch);

        Assert.Equal(AutomationStopReason.PolicyChanged, control.RequestedStopReason);
    }

    [Fact]
    public void RequestStop_WithNoRunOrADisposedSource_DoesNothing()
    {
        var control = new AutomationRunControl();
        control.RequestStop(null, AutomationStopReason.KillSwitch);

        var stop = new CancellationTokenSource();
        using var registration = control.Register(AutomationLibrary.Movies, Guid.NewGuid(), stop);
        stop.Dispose();

        control.RequestStop(AutomationLibrary.Movies, AutomationStopReason.KillSwitch);

        Assert.Equal(AutomationStopReason.KillSwitch, control.RequestedStopReason);
    }

    [Fact]
    public void ANewRegistration_StartsWithNoRequestedReason()
    {
        var control = new AutomationRunControl();
        using var first = new CancellationTokenSource();

        using (control.Register(AutomationLibrary.Movies, Guid.NewGuid(), first))
            control.RequestStop(null, AutomationStopReason.KillSwitch);

        using var second = new CancellationTokenSource();
        using var registration = control.Register(AutomationLibrary.Movies, Guid.NewGuid(), second);

        Assert.Null(control.RequestedStopReason);
        Assert.False(second.IsCancellationRequested);
    }

    [Fact]
    public void DisposingAnEndedRegistrationAgain_DoesNotClearTheCurrentOne()
    {
        var control = new AutomationRunControl();
        using var first = new CancellationTokenSource();
        using var second = new CancellationTokenSource();
        var old = control.Register(AutomationLibrary.Movies, Guid.NewGuid(), first);
        old.Dispose();
        var current = Guid.NewGuid();
        using var registration = control.Register(AutomationLibrary.Television, current, second);

        old.Dispose();

        Assert.Equal(current, control.ActiveRunId);
    }

    [Fact]
    public void Changed_FiresOnRegisterAndEndAndAThrowingHandlerIsIgnored()
    {
        var control = new AutomationRunControl();
        var calls = 0;
        control.Changed += () => throw new InvalidOperationException("A broken page.");
        control.Changed += () => calls++;
        using var stop = new CancellationTokenSource();

        var registration = control.Register(AutomationLibrary.Movies, Guid.NewGuid(), stop);
        Assert.Equal(1, calls);

        control.RequestStop(null, AutomationStopReason.KillSwitch);
        Assert.Equal(1, calls);

        registration.Dispose();
        Assert.Equal(2, calls);

        registration.Dispose();
        Assert.Equal(2, calls);
    }
}
