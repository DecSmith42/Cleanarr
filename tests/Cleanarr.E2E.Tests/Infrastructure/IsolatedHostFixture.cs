using Cleanarr.E2EHost;
using Microsoft.Playwright;

namespace Cleanarr.E2E.Tests.Infrastructure;

/// <summary>
///     Provides an isolated, freshly seeded host per test for state-mutating coverage (saving a scoring
///     policy version, adding/editing/deactivating protection rules, triggering a manual ranking run).
///     Each test gets its own database and its own scenario seed, so ordering between these tests is
///     irrelevant and no scenario reset is required. Any host a test forgets to dispose is disposed with
///     the fixture, so no Kestrel listener or temporary SQLite file outlives the run.
/// </summary>
public sealed class IsolatedHostFixture : IAsyncLifetime
{
    private static readonly TimeSpan ReadinessTimeout = TimeSpan.FromMinutes(2);
    private readonly Lock _gate = new();

    private readonly List<CleanarrE2EHost> _hosts = [];

    private BrowserLease? _lease;

    /// <summary>The shared Chromium instance.</summary>
    public IBrowser Browser =>
        _lease?.Browser ?? throw new InvalidOperationException("The browser has not been launched.");

    /// <inheritdoc />
    public async Task InitializeAsync() =>
        _lease = await BrowserPool.AcquireAsync();

    /// <inheritdoc />
    public async Task DisposeAsync()
    {
        CleanarrE2EHost[] remaining;

        lock (_gate)
        {
            remaining = [.. _hosts];
            _hosts.Clear();
        }

        foreach (var host in remaining)
            await host.DisposeAsync();

        if (_lease is not null)
            await _lease.DisposeAsync();

        _lease = null;
    }

    /// <summary>Starts a private, fully seeded host for a single state-mutating test.</summary>
    public async Task<IsolatedHost> StartHostAsync(E2EScenario scenario, E2EHostOptions? options = null)
    {
        var host = await CleanarrE2EHostFactory.StartAsync(scenario, options ?? new());

        lock (_gate)
        {
            _hosts.Add(host);
        }

        try
        {
            await HostReadiness.WaitAsync(host, ReadinessTimeout);
        }
        catch
        {
            await ReleaseAsync(host);

            throw;
        }

        return new(this, host);
    }

    internal async Task ReleaseAsync(CleanarrE2EHost host)
    {
        lock (_gate)
        {
            _hosts.Remove(host);
        }

        await host.DisposeAsync();
    }
}

/// <summary>A private scenario host owned by a single test. Disposing it stops Kestrel and deletes its database.</summary>
public sealed class IsolatedHost : IAsyncDisposable
{
    private readonly IsolatedHostFixture _fixture;
    private int _disposed;

    internal IsolatedHost(IsolatedHostFixture fixture, CleanarrE2EHost host)
    {
        _fixture = fixture;
        Host = host;
    }

    /// <summary>The running, seeded host.</summary>
    public CleanarrE2EHost Host { get; }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;

        await _fixture.ReleaseAsync(Host);
    }
}
