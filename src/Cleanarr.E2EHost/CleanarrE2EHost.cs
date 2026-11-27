namespace Cleanarr.E2EHost;

/// <summary>
///     A running, seeded Cleanarr E2E host instance for a single <see cref="E2EScenario" />. Obtained from
///     <see cref="CleanarrE2EHostFactory" />. Dispose (async) to stop Kestrel and guarantee the
///     temporary SQLite database - and its -wal/-shm/-journal siblings - is deleted, even if disposal
///     happens after a test failure.
/// </summary>
public sealed class CleanarrE2EHost : IAsyncDisposable
{
    /// <summary>The relative path of the readiness endpoint. GET returns 200 once seeding has completed.</summary>
    public const string ReadinessPath = "/_e2e/ready";

    private readonly WebApplication _app;
    private int _disposed;

    internal CleanarrE2EHost(
        WebApplication app,
        E2EScenario scenario,
        Uri baseAddress,
        string tempDbPath,
        string adminUsername,
        string adminPassword)
    {
        _app = app;
        TempDatabasePath = tempDbPath;
        Scenario = scenario;
        BaseAddress = baseAddress;
        AdminUsername = adminUsername;
        AdminPassword = adminPassword;
    }

    /// <summary>The scenario this host was started with.</summary>
    public E2EScenario Scenario { get; }

    /// <summary>
    ///     The real, Kestrel-bound loopback base address this host is listening on (e.g.
    ///     <c>http://127.0.0.1:53214/</c>). The port is ephemeral and assigned by the OS.
    /// </summary>
    public Uri BaseAddress { get; }

    /// <summary>The synthetic admin username of this host.</summary>
    public string AdminUsername { get; }

    /// <summary>The random synthetic admin password generated for this host. It protects nothing real.</summary>
    public string AdminPassword { get; }

    /// <summary>
    ///     The running host's root <see cref="IServiceProvider" />, for resolving application/persistence
    ///     services (e.g. <c>IRankingQueryService</c>) directly from a test without an HTTP round trip.
    /// </summary>
    public IServiceProvider Services => _app.Services;

    /// <summary>The temporary SQLite database file path backing this host. Exposed for test verification only.</summary>
    internal string TempDatabasePath { get; }

    /// <summary>Stops Kestrel, disposes the host, and guarantees the temporary database is removed.</summary>
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;

        await CleanarrE2EHostFactory
            .StopAndCleanupAsync(_app, TempDatabasePath)
            .ConfigureAwait(false);
    }
}
