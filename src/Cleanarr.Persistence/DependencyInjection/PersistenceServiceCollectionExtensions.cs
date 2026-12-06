using Cleanarr.Application.Automation;
using Cleanarr.Application.Deletion;
using Cleanarr.Application.Notifications;
using Cleanarr.Application.Television;

namespace Cleanarr.Persistence.DependencyInjection;

/// <summary>
///     Registers <see cref="CleanarrDbContext" /> and the EF Core/SQLite-backed repositories for the
///     versioned scoring policy, protection rules, cached identity mappings, and ranking run/snapshot
///     history. The host application (Cleanarr's composition root) is responsible for calling this
///     during startup and for applying migrations via <see cref="MigrateDatabaseAsync" />.
/// </summary>
public static class PersistenceServiceCollectionExtensions
{
    /// <summary>Registers the Cleanarr persistence layer using a SQLite connection string.</summary>
    public static IServiceCollection AddCleanarrPersistence(this IServiceCollection services, string connectionString)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);

        return services.AddCleanarrPersistence(options => options.UseSqlite(connectionString));
    }

    /// <summary>
    ///     Registers the Cleanarr persistence layer using a caller-supplied <see cref="DbContextOptionsBuilder" />
    ///     configuration.
    /// </summary>
    public static IServiceCollection AddCleanarrPersistence(
        this IServiceCollection services,
        Action<DbContextOptionsBuilder> configureOptions)
    {
        ArgumentNullException.ThrowIfNull(configureOptions);

        services.AddDbContextFactory<CleanarrDbContext>(configureOptions);

        // Repositories stamp audit timestamps via IClock; register the production clock unless the
        // host has already supplied one (e.g. a frozen clock in tests).
        services.TryAddSingleton<IClock, SystemClock>();

        services.AddScoped<ScoringPolicyRepository>();
        services.AddScoped<IScoringPolicyProvider>(sp => sp.GetRequiredService<ScoringPolicyRepository>());
        services.AddScoped<IScoringPolicyStore>(sp => sp.GetRequiredService<ScoringPolicyRepository>());

        services.AddScoped<IProtectionRuleStore, ProtectionRuleRepository>();
        services.AddScoped<IMovieIdentityMappingCache, MovieIdentityMappingRepository>();
        services.AddScoped<ITmdbMovieMetadataCache, TmdbMovieMetadataRepository>();
        services.AddScoped<IRankingSnapshotStore, RankingSnapshotRepository>();
        services.AddScoped<IRankingRunStore, RankingRunRepository>();
        services.AddScoped<ITvPolicyStore, TvPolicyRepository>();
        services.AddScoped<ITvProtectionStore, TvProtectionRepository>();
        services.AddScoped<ITvRankingStore, TvRankingRepository>();
        services.AddScoped<ITvMetadataCache, TvMetadataRepository>();
        services.AddScoped<ITvIdentityMappingCache, TvIdentityMappingRepository>();
        services.AddScoped<IDeletionAuditStore, DeletionAuditRepository>();
        services.AddScoped<IDeletionAuditHistory>(sp => sp.GetRequiredService<IDeletionAuditStore>());
        services.AddScoped<IMovieAutomationPolicyStore, MovieAutomationPolicyRepository>();
        services.AddScoped<ITvAutomationPolicyStore, TvAutomationPolicyRepository>();
        services.AddScoped<IAutomationControlStore, AutomationControlRepository>();
        services.AddScoped<IAutomationRunStore, AutomationRunRepository>();
        services.AddScoped<INotificationStore, NotificationRepository>();

        return services;
    }

    /// <summary>
    ///     Applies any pending EF Core migrations. Intended to be called once during host startup after
    ///     <see cref="AddCleanarrPersistence(IServiceCollection, string)" /> has been registered.
    /// </summary>
    public static async Task MigrateDatabaseAsync(
        this IServiceProvider serviceProvider,
        CancellationToken cancellationToken = default)
    {
        await using var scope = serviceProvider.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<CleanarrDbContext>();

        await db
            .Database
            .MigrateAsync(cancellationToken)
            .ConfigureAwait(false);
    }
}
