using Cleanarr.Application.Notifications;
using Cleanarr.Application.Television;

namespace Cleanarr.Application.DependencyInjection;

/// <summary>
///     Registers the Cleanarr application/orchestration layer: deterministic domain evaluators and scoring
///     rules, integration-to-domain gathering and mapping, cross-service identity correlation, the ranking
///     workflow, the storage-recommendation workflow, the scheduled/manual run scheduler, and the UI query
///     surface. The host is responsible for registering the persistence layer, the integration clients
///     (Radarr, Sonarr, Tautulli, TMDb), an <see cref="IStorageMeasurementProvider" />, and for calling this method.
///     Seerr is optional: a host that registers it calls <c>AddSeerrClient</c> first, and otherwise
///     <see cref="UnconfiguredSeerrClient" /> is registered, which fails closed. Ranking and deletion revalidation read
///     Seerr request history through <see cref="ISeerrRequestHistoryProvider" />, and requester names are kept only in
///     the in-memory <see cref="ISeerrRequesterDirectory" />.
/// </summary>
public static class ApplicationServiceCollectionExtensions
{
    public static IServiceCollection AddCleanarrApplication(
        this IServiceCollection services,
        Action<CleanarrApplicationOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(services);

        var options = new CleanarrApplicationOptions();
        configure?.Invoke(options);

        services.TryAddSingleton<IClock, SystemClock>();
        // A host that registers no layout, such as a test host, is in legacy single-path mode.
        services.TryAddSingleton(StorageLayout.Empty);
        // The host registers the real service in volume mode. This fallback fails closed: every volume reads as failed.
        services.TryAddSingleton<IStorageVolumeMeasurementService>(static sp =>
            new UnconfiguredStorageVolumeMeasurementService(sp.GetRequiredService<StorageLayout>()));
        services.TryAddSingleton<IRankingProgressReporter, RankingProgressTracker>();
        services.TryAddSingleton<ITvRankingProgressReporter, TvRankingProgressTracker>();
        services.TryAddSingleton<ITvStorageMeasurementProvider, NullTvStorageMeasurementProvider>();
        // The host's AddSeerrClient wins when it is called first.
        services.TryAddSingleton<ISeerrClient, UnconfiguredSeerrClient>();
        services.AddScoped<ISeerrRequestHistoryProvider, SeerrRequestHistoryProvider>();
        // Read only while a library's requester rule is on (design 09).
        services.AddScoped<IRequesterAccountSource, RequesterAccountSource>();
        // A singleton, so the latest completed run's requester names are shared by every circuit until a restart.
        services.TryAddSingleton<ISeerrRequesterDirectory, SeerrRequesterDirectory>();
        services.AddScoped<ISonarrInventoryProvider, SonarrInventoryProvider>();
        services.AddScoped<ITvMetadataProvider, TvMetadataProvider>();
        services.AddScoped<ITvWatchAggregator, TvWatchAggregator>();
        services.AddScoped<ITvRankingInputGatherer, TvRankingInputGatherer>();
        services.AddScoped<ITvRankingWorkflow, TvRankingWorkflow>();
        services.AddScoped<ITvRankingQueryService, TvRankingQueryService>();
        services.AddScoped<ITvRankingSettingsService, TvRankingSettingsService>();
        services.AddScoped<ITvStorageRecommendationWorkflow, TvStorageRecommendationWorkflow>();
        // Singletons, so every scope (each circuit) shares one lock per deletion target and one live-attempt set.
        services.TryAddSingleton<DeletionTargetLocks>();
        services.TryAddSingleton<ILiveDeletionAttempts, LiveDeletionAttempts>();

        // The host must register IDeletionSessionGate; resolving the auditor fails without one.
        services.AddScoped(static sp => new DeletionAuditor(sp.GetRequiredService<IDeletionAuditStore>(),
            sp.GetRequiredService<IDeletionSessionGate>(),
            sp.GetRequiredService<DeletionTargetLocks>(),
            sp.GetRequiredService<ILiveDeletionAttempts>(),
            sp.GetRequiredService<IClock>(),
            sp.GetRequiredService<ILogger<DeletionAuditor>>()));
        // Registered as the concrete type too: its internal automated entry point is reached only through it.
        services.AddScoped<SonarrSeriesManagementService>();
        services.AddScoped<ISonarrSeriesManagementService>(static sp =>
            sp.GetRequiredService<SonarrSeriesManagementService>());
        services.AddScoped<ISonarrSeasonManagementService, SonarrSeasonManagementService>();
        // The shared revalidators, for automation's dry-run. The management services build their own from the same
        // dependencies, so manual deletion is unchanged and every path runs the same revalidation code.
        services.AddScoped<IMovieDeletionRevalidator, MovieDeletionRevalidator>();
        services.AddScoped<ISeriesDeletionRevalidator, SeriesDeletionRevalidator>();
        // The only reader of the unresolved-attempt set: it drops Pending entries held by a live attempt.
        services.AddScoped<IDeletionReviewService, DeletionReviewService>();

        AddScoringRules(services);
        services.TryAddSingleton<IScoreAggregator, ScoreAggregator>();
        services.TryAddSingleton<IEligibilityEvaluator, EligibilityEvaluator>();
        services.TryAddSingleton<IProtectionEvaluator, ProtectionEvaluator>();
        services.TryAddSingleton<IStorageRecommendationSelector, StorageRecommendationSelector>();
        services.AddScoped<IMovieProtectionEvaluator, MovieProtectionEvaluator>();

        // Correlation and inventory (scoped so each run fetches a single, consistent Radarr snapshot).
        services.AddScoped<IRadarrInventoryProvider, RadarrInventoryProvider>();
        services.AddScoped<IRadarrImportListProvider, RadarrImportListProvider>();
        services.AddScoped<IKnownMovieCatalog, RadarrKnownMovieCatalog>();
        services.AddScoped<RadarrMovieManagementService>();
        services.AddScoped<IRadarrMovieManagementService>(static sp =>
            sp.GetRequiredService<RadarrMovieManagementService>());

        services.AddScoped<IMovieIdentityCorrelator>(sp => new TautulliMovieIdentityCorrelator(
            sp.GetRequiredService<ITautulliClient>(),
            sp.GetRequiredService<IMovieIdentityMappingCache>(),
            sp.GetRequiredService<IKnownMovieCatalog>(),
            sp.GetRequiredService<IClock>(),
            options.CorrelationCacheFreshnessThreshold));

        services.AddScoped<ITautulliWatchAggregator, TautulliWatchAggregator>();

        services.AddScoped<ITmdbMovieMetadataProvider>(sp => new TmdbMovieMetadataProvider(
            sp.GetRequiredService<ITmdbClient>(),
            sp.GetRequiredService<ITmdbMovieMetadataCache>(),
            sp.GetRequiredService<IClock>(),
            options.TmdbMetadataCacheFreshnessThreshold,
            sp.GetRequiredService<ILogger<TmdbMovieMetadataProvider>>()));

        services.AddScoped<IRankingInputGatherer>(sp => new RankingInputGatherer(
            sp.GetRequiredService<IRadarrInventoryProvider>(),
            sp.GetRequiredService<IRadarrImportListProvider>(),
            sp.GetRequiredService<ITautulliWatchAggregator>(),
            sp.GetRequiredService<ITmdbMovieMetadataProvider>(),
            sp.GetRequiredService<ISeerrRequestHistoryProvider>(),
            options.DebugItemLimit,
            sp.GetRequiredService<IRankingProgressReporter>(),
            sp.GetRequiredService<IRequesterAccountSource>(),
            sp.GetRequiredService<ILogger<RankingInputGatherer>>()));

        // Safe default until the host supplies a real storage measurement source.
        services.TryAddSingleton<IStorageMeasurementProvider, NullStorageMeasurementProvider>();

        services.AddScoped<IRankingWorkflow, RankingWorkflow>();
        services.AddScoped<IStorageRecommendationWorkflow, StorageRecommendationWorkflow>();
        services.AddScoped<IRankingQueryService, RankingQueryService>();
        services.AddScoped<IStorageOverviewService, StorageOverviewService>();
        services.AddScoped<IRecycleBinStatusService, RecycleBinStatusService>();
        services.AddScoped<IRankingSettingsService, RankingSettingsService>();

        services.AddSingleton(new RankingSchedulerOptions
        {
            Interval = options.ScheduleInterval,
            RunOnStartup = options.RunOnStartup,
        });

        AddAutomation(services);

        services.AddSingleton(options);
        services.AddSingleton<RankingScheduler>();
        services.AddSingleton<IRankingScheduler>(sp => sp.GetRequiredService<RankingScheduler>());
        services.AddSingleton<IAutomationScheduler>(sp => sp.GetRequiredService<RankingScheduler>());
        services.AddHostedService(sp => sp.GetRequiredService<RankingScheduler>());

        return services;
    }

    /// <summary>
    ///     Automation services. Execution reaches a delete only through the executors, which call the management
    ///     services' internal automated entry points and so the shared revalidators and <see cref="DeletionAuditor" />.
    ///     The host must register <see cref="IAutomationMasterSwitch" />: there is no default, and the ranking scheduler
    ///     needs it. The volume-mode indicator reads the registered <see cref="StorageLayout" /> when first resolved,
    ///     after the host has registered its layout.
    /// </summary>
    private static void AddAutomation(IServiceCollection services)
    {
        services.TryAddSingleton<IVolumeModeIndicator>(static sp =>
            new StorageLayoutVolumeModeIndicator(sp.GetRequiredService<StorageLayout>()));
        services.TryAddSingleton<IAutomationRunControl, AutomationRunControl>();
        services.AddScoped<IAutomationLibrarySource, MovieAutomationSource>();
        services.AddScoped<IAutomationLibrarySource, TvAutomationSource>();
        services.AddScoped<IAutomationExecutor, MovieAutomationExecutor>();
        services.AddScoped<IAutomationExecutor, TvAutomationExecutor>();
        services.AddScoped<AutomationRunner>();
        services.AddScoped<IAutomationSettingsService, AutomationSettingsService>();
        services.AddScoped<IAutomationQueryService, AutomationQueryService>();
        AddNotificationSettings(services);
    }

    /// <summary>
    ///     The settings tab's notification service (design 10 section 11). A host that configures notifications registers
    ///     its pinned configuration first (<c>AddNotificationClients</c>); otherwise an empty configuration is registered,
    ///     with no channel, so the tab renders read only. Nothing in automation or deletion depends on these services.
    /// </summary>
    private static void AddNotificationSettings(IServiceCollection services)
    {
        services.TryAddSingleton(static _ => new Cleanarr.Notifications.NotificationConfiguration(null,
            null,
            Cleanarr.Notifications.NotificationConfigurationRules.DefaultTimeout,
            null,
            false));
        services.TryAddSingleton<NotificationTestGate>();
        services.AddScoped<INotificationSettingsService, NotificationSettingsService>();
    }

    private static void AddScoringRules(IServiceCollection services) =>
        services.TryAddEnumerable([
            ServiceDescriptor.Singleton<IScoringRule, CriticRatingScoringRule>(),
            ServiceDescriptor.Singleton<IScoringRule, AudienceRatingScoringRule>(),
            ServiceDescriptor.Singleton<IScoringRule, TimeSinceLastWatchedScoringRule>(),
            ServiceDescriptor.Singleton<IScoringRule, TotalPlaysScoringRule>(),
            ServiceDescriptor.Singleton<IScoringRule, DistinctViewersScoringRule>(),
            ServiceDescriptor.Singleton<IScoringRule, TimeSinceAddedScoringRule>(),
            ServiceDescriptor.Singleton<IScoringRule, StorageImpactScoringRule>(),
            ServiceDescriptor.Singleton<IScoringRule, RequesterUnwatchedScoringRule>(),
        ]);
}
