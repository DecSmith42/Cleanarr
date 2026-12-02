using Cleanarr.E2EHost;
using Microsoft.Playwright;

namespace Cleanarr.E2E.Tests.Infrastructure;

/// <summary>
///     A shared, read-only browser environment for one <see cref="E2EScenario" />: a single seeded Kestrel
///     host plus a lease on the process-wide Chromium instance. Tests that mutate scenario state must not
///     use these fixtures - they use <see cref="IsolatedHostFixture" /> instead, which gives each test its
///     own freshly seeded host.
/// </summary>
public abstract class ScenarioFixture : IAsyncLifetime
{
    private static readonly TimeSpan ReadinessTimeout = TimeSpan.FromMinutes(2);
    private CleanarrE2EHost? _host;

    private BrowserLease? _lease;

    /// <summary>The scenario the host is seeded with.</summary>
    protected abstract E2EScenario Scenario { get; }

    /// <summary>The running, seeded host.</summary>
    public CleanarrE2EHost Host =>
        _host ?? throw new InvalidOperationException("The scenario host has not been started.");

    /// <summary>The shared Chromium instance.</summary>
    public IBrowser Browser =>
        _lease?.Browser ?? throw new InvalidOperationException("The browser has not been launched.");

    /// <inheritdoc />
    public async Task InitializeAsync()
    {
        try
        {
            _lease = await BrowserPool.AcquireAsync();
            _host = await CleanarrE2EHostFactory.StartAsync(Scenario);
            await HostReadiness.WaitAsync(_host, ReadinessTimeout);
        }
        catch
        {
            await DisposeAsync();

            throw;
        }
    }

    /// <inheritdoc />
    public async Task DisposeAsync()
    {
        try
        {
            if (_host is not null)
                await _host.DisposeAsync();
        }
        finally
        {
            _host = null;

            if (_lease is not null)
                await _lease.DisposeAsync();

            _lease = null;
        }
    }
}

/// <summary>Shared host for the fully populated scenario.</summary>
public sealed class PopulatedScenarioFixture : ScenarioFixture
{
    /// <inheritdoc />
    protected override E2EScenario Scenario => E2EScenario.Populated;
}

/// <summary>Shared host for the empty-library scenario.</summary>
public sealed class EmptyScenarioFixture : ScenarioFixture
{
    /// <inheritdoc />
    protected override E2EScenario Scenario => E2EScenario.Empty;
}

/// <summary>Shared host for the protected/incomplete snapshot scenario.</summary>
public sealed class ProtectedIncompleteScenarioFixture : ScenarioFixture
{
    /// <inheritdoc />
    protected override E2EScenario Scenario => E2EScenario.ProtectedIncomplete;
}

/// <summary>Shared host for the independent integration-failure scenario.</summary>
public sealed class IntegrationErrorsScenarioFixture : ScenarioFixture
{
    /// <inheritdoc />
    protected override E2EScenario Scenario => E2EScenario.IntegrationErrors;
}

/// <summary>Shared host for the delayed-integration loading scenario.</summary>
public sealed class LoadingScenarioFixture : ScenarioFixture
{
    /// <inheritdoc />
    protected override E2EScenario Scenario => E2EScenario.Loading;
}

/// <summary>Shared host for the automation scenario. Only read-only tests use it; dry-runs use isolated hosts.</summary>
public sealed class AutomationScenarioFixture : ScenarioFixture
{
    /// <inheritdoc />
    protected override E2EScenario Scenario => E2EScenario.Automation;
}

/// <summary>Shared host for the volume-mode scenario. Tests that delete or seed runs use isolated hosts.</summary>
public sealed class MultiVolumeScenarioFixture : ScenarioFixture
{
    /// <inheritdoc />
    protected override E2EScenario Scenario => E2EScenario.MultiVolume;
}
