using Cleanarr.Application.Automation;
using Cleanarr.Application.DependencyInjection;
using Cleanarr.Application.Ranking;
using Cleanarr.Application.Tests.Storage;
using Cleanarr.Domain.Automation;
using Cleanarr.Domain.Storage;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using static Cleanarr.Application.Tests.Automation.AutomationTestData;

namespace Cleanarr.Application.Tests.Automation;

/// <summary>Design 08 D22: automation runs only in single-path storage mode.</summary>
public sealed class AutomationVolumeModeTests
{
    [Fact]
    public void Indicator_ReadsWhetherTheLayoutIsLegacy()
    {
        Assert.False(new StorageLayoutVolumeModeIndicator(StorageLayout.Empty).IsVolumeModeConfigured);
        Assert.True(new StorageLayoutVolumeModeIndicator(VolumeModeLayouts.TwoVolumes()).IsVolumeModeConfigured);
    }

    [Fact]
    public void Registration_ResolvesTheIndicatorFromTheRegisteredLayout()
    {
        using var legacy = Provider(null);
        using var volumes = Provider(VolumeModeLayouts.TwoVolumes());

        Assert.False(legacy.GetRequiredService<IVolumeModeIndicator>().IsVolumeModeConfigured);
        Assert.True(volumes.GetRequiredService<IVolumeModeIndicator>().IsVolumeModeConfigured);
    }

    [Fact]
    public void Registration_WithoutAMasterSwitch_FailsWhenTheSchedulerIsResolved()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddCleanarrApplication();

        using var provider = services.BuildServiceProvider();

        Assert.Throws<InvalidOperationException>(() => provider.GetRequiredService<IRankingScheduler>());
    }

    [Fact]
    public void Registration_SharesOneRunControlAndOneSchedulerForRankingAndAutomation()
    {
        using var provider = Provider(null);

        Assert.Same(provider.GetRequiredService<IAutomationRunControl>(),
            provider.GetRequiredService<IAutomationRunControl>());

        Assert.Same(provider.GetRequiredService<IRankingScheduler>(), provider.GetRequiredService<IAutomationScheduler>());
    }

    [Fact]
    public async Task RunnerWithAVolumeLayout_SkipsBeforeMeasuring()
    {
        var harness = new RunnerHarness();
        var runs = new MemoryAutomationRunStore();

        var outcome = await new AutomationRunner([harness.Movies],
                [harness.MovieExecutor],
                runs,
                harness.Control,
                harness.RunControl,
                harness.Audits,
                harness.Reviews,
                harness.MasterSwitch,
                new StorageLayoutVolumeModeIndicator(VolumeModeLayouts.TwoVolumes()),
                harness.Clock,
                NullLogger<AutomationRunner>.Instance)
            .RunAsync(AutomationLibrary.Movies, AutomationRunTrigger.ManualDryRun, Now, CancellationToken.None);

        Assert.Equal(AutomationSkipReason.VolumeModeConfigured, outcome.SkipReason);
        Assert.Equal(AutomationText.VolumeModeReason, runs.SingleRun().SkipDetail);
        Assert.Equal(0, harness.Movies.MeasureCalls);
    }

    [Fact]
    public async Task SettingsWithAVolumeLayout_RefuseDryRun()
    {
        var service = new AutomationSettingsService([new FakeAutomationSource()],
            new MemoryAutomationControlStore(),
            new MemoryAutomationRunStore(),
            new AutomationRunControl(),
            new FixedMasterSwitch(true),
            new StorageLayoutVolumeModeIndicator(VolumeModeLayouts.TwoVolumes()),
            new MutableClock(Now));

        var exception = await Assert.ThrowsAsync<AutomationSettingsException>(() => service.SaveAsync(
            AutomationLibrary.Movies,
            new()
            {
                Mode = AutomationMode.DryRun,
                Limits = DryRunPolicy().Limits,
                TargetFreeBytes = 10 * GiB,
            }));

        Assert.Equal(AutomationText.VolumeModeReason, exception.Message);
    }

    private static ServiceProvider Provider(StorageLayout? layout)
    {
        var services = new ServiceCollection();
        services.AddLogging();

        if (layout is not null)
            services.AddSingleton(layout);

        services.AddSingleton<IAutomationMasterSwitch>(new FixedMasterSwitch(false));
        services.AddCleanarrApplication();

        return services.BuildServiceProvider();
    }
}
