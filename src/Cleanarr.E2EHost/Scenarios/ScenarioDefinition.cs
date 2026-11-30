namespace Cleanarr.E2EHost.Scenarios;

/// <summary>
///     Everything the E2E host needs to start a single scenario: the fixed instant the scenario is
///     pinned to, the fake integration clients/storage provider to register in place of the production
///     ones, and a delegate that seeds policy/protection/ranking state through application/persistence
///     interfaces once the host (and its migrated database) is running.
/// </summary>
internal sealed record ScenarioDefinition
{
    public required E2EScenario Scenario { get; init; }

    public required DateTimeOffset UtcNow { get; init; }

    public required IRadarrClient RadarrClient { get; init; }

    public required ISonarrClient SonarrClient { get; init; }

    public required IPlexClient PlexClient { get; init; }

    public required ITautulliClient TautulliClient { get; init; }

    public required ITmdbClient TmdbClient { get; init; }

    public required IStorageMeasurementProvider StorageMeasurementProvider { get; init; }

    public ITvStorageMeasurementProvider TvStorageMeasurementProvider { get; init; } =
        new FakeTvStorageMeasurementProvider(null);

    /// <summary>Seerr is optional, so a scenario that does not set it gets an unconfigured client.</summary>
    public ISeerrClient SeerrClient { get; init; } = new UnconfiguredSeerrClient();

    /// <summary>
    ///     Seeds this scenario's policy/protection/ranking state. Invoked once, after the host has started
    ///     and applied migrations, with a root <see cref="IServiceProvider" /> the delegate is responsible
    ///     for creating its own scope(s) from.
    /// </summary>
    public required Func<IServiceProvider, CancellationToken, Task> SeedAsync { get; init; }
}
