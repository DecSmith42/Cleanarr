namespace Cleanarr.E2E.Tests.Infrastructure;

/// <summary>
///     xUnit collection definitions. Each scenario gets its own collection so its host is started once and
///     shared by every read-only test in it, while different collections still run in parallel against
///     their own ephemeral loopback ports.
/// </summary>
public static class Collections
{
    /// <summary>Read-only tests against the fully populated scenario.</summary>
    public const string Populated = "Scenario:Populated";

    /// <summary>Read-only tests against the empty-library scenario.</summary>
    public const string Empty = "Scenario:Empty";

    /// <summary>Read-only tests against the protected/incomplete scenario.</summary>
    public const string ProtectedIncomplete = "Scenario:ProtectedIncomplete";

    /// <summary>Read-only tests against the independent integration-failure scenario.</summary>
    public const string IntegrationErrors = "Scenario:IntegrationErrors";

    /// <summary>Read-only tests against the delayed-integration loading scenario.</summary>
    public const string Loading = "Scenario:Loading";

    /// <summary>Read-only tests against the automation scenario.</summary>
    public const string Automation = "Scenario:Automation";

    /// <summary>Read-only tests against the volume-mode scenario.</summary>
    public const string MultiVolume = "Scenario:MultiVolume";

    /// <summary>State-mutating tests, each of which starts its own isolated host.</summary>
    public const string Isolated = "Scenario:Isolated";
}

/// <inheritdoc cref="Collections.Populated" />
[CollectionDefinition(Collections.Populated)]
public sealed class PopulatedCollection : ICollectionFixture<PopulatedScenarioFixture>;

/// <inheritdoc cref="Collections.Empty" />
[CollectionDefinition(Collections.Empty)]
public sealed class EmptyCollection : ICollectionFixture<EmptyScenarioFixture>;

/// <inheritdoc cref="Collections.ProtectedIncomplete" />
[CollectionDefinition(Collections.ProtectedIncomplete)]
public sealed class ProtectedIncompleteCollection : ICollectionFixture<ProtectedIncompleteScenarioFixture>;

/// <inheritdoc cref="Collections.IntegrationErrors" />
[CollectionDefinition(Collections.IntegrationErrors)]
public sealed class IntegrationErrorsCollection : ICollectionFixture<IntegrationErrorsScenarioFixture>;

/// <inheritdoc cref="Collections.Loading" />
[CollectionDefinition(Collections.Loading)]
public sealed class LoadingCollection : ICollectionFixture<LoadingScenarioFixture>;

/// <inheritdoc cref="Collections.Automation" />
[CollectionDefinition(Collections.Automation)]
public sealed class AutomationCollection : ICollectionFixture<AutomationScenarioFixture>;

/// <inheritdoc cref="Collections.MultiVolume" />
[CollectionDefinition(Collections.MultiVolume)]
public sealed class MultiVolumeCollection : ICollectionFixture<MultiVolumeScenarioFixture>;

/// <inheritdoc cref="Collections.Isolated" />
[CollectionDefinition(Collections.Isolated)]
public sealed class IsolatedCollection : ICollectionFixture<IsolatedHostFixture>;
