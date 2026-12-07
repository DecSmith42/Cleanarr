using System.Security.Cryptography;

namespace Cleanarr.E2EHost;

/// <summary>
///     Starts and stops a full, in-process Cleanarr host for a single <see cref="E2EScenario" />: real
///     Kestrel on an ephemeral loopback port, the production Blazor UI
///     (<see cref="App" /> and its static assets), production application/persistence
///     composition, a unique temporary on-disk SQLite database with real EF Core migrations applied,
///     deterministic fake integration clients, and scheduled ranking work disabled by default. Intended to
///     be started and stopped in-process by an xUnit test project via <see cref="CleanarrE2EHost" />.
/// </summary>
public static class CleanarrE2EHostFactory
{
    private const string AdminUsername = "e2e-admin";

    /// <summary>
    ///     Builds, migrates, starts, and seeds a Cleanarr host for <paramref name="scenario" />. The
    ///     returned <see cref="CleanarrE2EHost" /> exposes the bound loopback <see cref="CleanarrE2EHost.BaseAddress" />;
    ///     disposing it stops Kestrel and guarantees the temporary database is deleted.
    /// </summary>
    public static Task<CleanarrE2EHost> StartAsync(
        E2EScenario scenario,
        CancellationToken cancellationToken = default) =>
        StartAsync(scenario, new(), cancellationToken);

    /// <summary>
    ///     Builds, migrates, starts, and seeds a Cleanarr host for <paramref name="scenario" /> with explicit
    ///     <paramref name="options" />.
    /// </summary>
    public static async Task<CleanarrE2EHost> StartAsync(
        E2EScenario scenario,
        E2EHostOptions options,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);

        var definition = ScenarioCatalog.Create(scenario);
        var databaseDirectory = Path.Combine(Directory.GetCurrentDirectory(), "artifacts", "e2e-databases");
        Directory.CreateDirectory(databaseDirectory);
        var tempDbPath = Path.Combine(databaseDirectory, $"cleanarr-e2e-{Guid.NewGuid():N}.db");

        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            // Exercise production composition/behavior (no developer exception page, no
            // environment-specific configuration files) rather than the Development environment.
            EnvironmentName = Environments.Production,
        });

        builder.WebHost.UseUrls("http://127.0.0.1:0");
        UseBuildTimeStaticWebAssets(builder);
        builder.Configuration["Telemetry:Enabled"] = "false";

        // A real sign-in with a throwaway password: there is no test-only way around authentication.
        var adminPassword = Convert.ToHexString(RandomNumberGenerator.GetBytes(24));
        builder.Configuration[CleanarrAuthConfiguration.UsernameKey] = AdminUsername;
        builder.Configuration[CleanarrAuthConfiguration.PasswordHashKey] = AdminPasswordHash.Hash(adminPassword);
        builder.Configuration[CleanarrAuthConfiguration.AllowedHostsKey] = "127.0.0.1";

        if (options.TrustedProxies is not null)
            builder.Configuration[CleanarrReverseProxyConfiguration.TrustedProxiesKey] = options.TrustedProxies;

        if (options.TimeProvider is not null)
            builder.Services.AddSingleton(options.TimeProvider);

        if (options.LoggerProvider is { } loggerProvider)
        {
            builder.Logging.AddProvider(loggerProvider);

            // A provider-specific rule outranks the category rules from configuration, for this provider only.
            builder.Services.Configure<LoggerFilterOptions>(filters => filters.Rules.Add(new(loggerProvider
                    .GetType()
                    .FullName,
                null,
                LogLevel.Debug,
                null)));
        }

        builder
            .Services
            .AddRazorComponents()
            .AddInteractiveServerComponents();

        builder.Services.AddCleanarrAuthentication(builder.Configuration);

        builder.Services.AddMudServices();

        // Registered before persistence/application DI so their TryAddSingleton<IClock, SystemClock>
        // calls no-op and every layer (scoring, protection, migrations audit stamps) agrees on one
        // "now" for this scenario: fixed at the scenario instant unless a test advances it.
        var clock = new ScenarioClock(definition.UtcNow);
        builder.Services.AddSingleton<IClock>(clock);

        builder.Services.AddSingleton(definition.RadarrClient);
        builder.Services.AddSingleton(definition.SonarrClient);
        builder.Services.AddSingleton(definition.PlexClient);
        builder.Services.AddSingleton(definition.TautulliClient);
        builder.Services.AddSingleton(definition.TmdbClient);
        builder.Services.AddSingleton(definition.SeerrClient);
        RegisterStorage(builder.Services, definition, clock);

        // The host's own master switch, as production pins Automation:AllowExecution: off unless a test asks.
        builder.Services.AddSingleton<Cleanarr.Application.Automation.IAutomationMasterSwitch>(
            new Cleanarr.Services.ConfiguredAutomationMasterSwitch(options.AllowAutomationExecution));

        RegisterNotifications(builder.Services, options.NotificationSink, clock);

        builder.Services.AddCleanarrPersistence($"Data Source={tempDbPath}");
        builder.Services.AddCleanarrTelemetry(builder.Configuration, builder.Environment);

        builder.Services.AddCleanarrApplication(options =>
        {
            // Scheduled work is disabled by default: no run at startup, and an interval far longer
            // than any test's lifetime so the periodic timer never fires. Bounded well under
            // PeriodicTimer's ~24.8-day (int32 millisecond) maximum period.
            options.RunOnStartup = false;
            options.ScheduleInterval = TimeSpan.FromDays(20);
        });

        var readiness = new E2EReadinessState();
        builder.Services.AddSingleton(readiness);

        var app = builder.Build();

        app.EnsureCleanarrHostFiltering();
        app.EnsureCleanarrForwardedHeaders();

        await app
            .Services
            .MigrateDatabaseAsync(cancellationToken)
            .ConfigureAwait(false);

        app.UseCleanarrForwardedHeaders();
        app.UseExceptionHandler("/Error", true);
        app.UseStatusCodePagesWithReExecute("/not-found", createScopeForStatusCodePages: true);
        app.UseCleanarrAuthentication();

        // Explicit manifest name: MapStaticAssets()'s parameterless overload resolves the manifest
        // from Assembly.GetEntryAssembly(), which is "testhost" (not Cleanarr.E2EHost) when this host
        // is started in-process from an xUnit test, so the default lookup would fail there.
        app
            .MapStaticAssets("Cleanarr.E2EHost.staticwebassets.endpoints.json")
            .AllowAnonymous();

        app
            .MapRazorComponents<App>()
            .AddInteractiveServerRenderMode();

        app.MapCleanarrAccountEndpoints();
        app.MapCleanarrLegacySettingsRedirects();
        options.MapTestEndpoints?.Invoke(app);

        app
            .MapGet(CleanarrE2EHost.ReadinessPath,
                (E2EReadinessState state) => state.IsReady
                    ? Results.Ok(new E2EReadinessResponse(true, scenario.ToString()))
                    : Results.Json(new E2EReadinessResponse(false, scenario.ToString()),
                        statusCode: StatusCodes.Status503ServiceUnavailable))
            .AllowAnonymous();

        try
        {
            await app
                .StartAsync(cancellationToken)
                .ConfigureAwait(false);

            var addressesFeature = app
                                       .Services
                                       .GetRequiredService<IServer>()
                                       .Features
                                       .Get<IServerAddressesFeature>() ??
                                   throw new InvalidOperationException(
                                       "The Kestrel server did not report a bound address.");

            var address = addressesFeature.Addresses.FirstOrDefault() ??
                          throw new InvalidOperationException("The Kestrel server did not bind to any address.");

            var baseAddress = new Uri(address);

            await definition
                .SeedAsync(app.Services, cancellationToken)
                .ConfigureAwait(false);

            readiness.MarkReady();

            return new(app, scenario, baseAddress, tempDbPath, AdminUsername, adminPassword);
        }
        catch
        {
            await StopAndCleanupAsync(app, tempDbPath)
                .ConfigureAwait(false);

            throw;
        }
    }

    /// <summary>
    ///     Registers the scenario's storage services before <c>AddCleanarrApplication</c>, whose fallbacks are the legacy
    ///     layout, null single-path providers, and a volume measurement service that fails closed. A legacy scenario
    ///     registers its two fake single-path providers. A volume-mode scenario registers its layout and fake volume
    ///     measurement service and no single-path provider, as <c>AddCleanarrStorage</c> does in production.
    /// </summary>
    private static void RegisterStorage(IServiceCollection services, ScenarioDefinition definition, IClock clock)
    {
        if (definition.StorageLayout is not { IsLegacy: false } layout)
        {
            if (definition.StorageVolumeMeasurements is not null)
                throw new InvalidOperationException(
                    $"Scenario {definition.Scenario} has a volume measurement service but no volume-mode layout.");

            services.AddSingleton(definition.StorageMeasurementProvider);
            services.AddSingleton(definition.TvStorageMeasurementProvider);

            return;
        }

        var measurements = definition.StorageVolumeMeasurements ??
                           throw new InvalidOperationException(
                               $"Scenario {definition.Scenario} has a volume-mode layout but no volume measurement service.");

        services.AddSingleton(layout);
        services.AddSingleton(measurements(clock));
    }

    /// <summary>
    ///     Registers notifications before <c>AddCleanarrApplication</c>, whose fallback is a configuration with no
    ///     channel. With a sink, the Telegram channel is configured with the sink's synthetic values and the sink replaces
    ///     the real client, so no request is ever made. The dispatcher's process start is the scenario clock's instant,
    ///     so runs completed on the scenario clock fall inside each channel's backlog window.
    /// </summary>
    private static void RegisterNotifications(
        IServiceCollection services,
        Fakes.RecordingNotificationSink? sink,
        IClock clock)
    {
        if (sink is null)
            return;

        var configuration = new NotificationConfiguration(new TelegramNotificationChannel(
                Fakes.RecordingNotificationSink.DistinctiveToken,
                Fakes.RecordingNotificationSink.DistinctiveChatId),
            null,
            NotificationConfigurationRules.DefaultTimeout,
            null,
            false);

        services.AddSingleton(configuration);
        services.AddSingleton<ITelegramNotificationClient>(sink);
        services.AddCleanarrNotificationDispatcher(configuration, clock.UtcNow);
    }

    /// <summary>
    ///     Points the web root at the build-time static web assets manifest.
    /// </summary>
    /// <remarks>
    ///     The host deliberately runs as <see cref="Environments.Production" />, and the default host builder only
    ///     loads <c>*.staticwebassets.runtime.json</c> in Development. Without it there is no <c>wwwroot</c> on disk
    ///     next to a non-published build, so <c>MapStaticAssets</c> would resolve every endpoint to a missing file and
    ///     the browser would receive empty responses for the application stylesheet, MudBlazor's bundle, and collocated
    ///     component scripts. The manifest is also resolved explicitly rather than through
    ///     <c>UseStaticWebAssets()</c>'s default lookup, because that lookup keys off the entry assembly name, which is
    ///     <c>testhost</c> when this host is started in-process from an xUnit test.
    /// </remarks>
    private static void UseBuildTimeStaticWebAssets(WebApplicationBuilder builder)
    {
        var manifestPath = Path.Combine(AppContext.BaseDirectory, "Cleanarr.E2EHost.staticwebassets.runtime.json");

        if (!File.Exists(manifestPath))
            // A published layout has a real wwwroot directory and no runtime manifest; nothing to do.
            return;

        builder.WebHost.UseSetting(WebHostDefaults.StaticWebAssetsKey, manifestPath);
        builder.WebHost.UseStaticWebAssets();
    }

    /// <summary>Stops Kestrel, disposes the host, and guarantees the temporary SQLite database is removed.</summary>
    internal static async Task StopAndCleanupAsync(WebApplication app, string tempDbPath)
    {
        try
        {
            await app
                .StopAsync()
                .ConfigureAwait(false);
        }
        finally
        {
            await app
                .DisposeAsync()
                .ConfigureAwait(false);

            await DeleteTempDatabaseAsync(tempDbPath)
                .ConfigureAwait(false);
        }
    }

    /// <summary>
    ///     Deletes the temporary database file and its WAL/SHM/journal siblings. Clears SQLite's connection
    ///     pools first, since a pooled connection can otherwise keep a Windows file handle open and fail
    ///     the delete.
    /// </summary>
    private static async Task DeleteTempDatabaseAsync(string tempDbPath)
    {
        SqliteConnection.ClearAllPools();

        var paths = new[] { "", "-wal", "-shm", "-journal" }
            .Select(suffix => tempDbPath + suffix)
            .ToArray();

        for (var attempt = 0; attempt < 10; attempt++)
        {
            foreach (var path in paths)
                try
                {
                    if (File.Exists(path))
                        File.Delete(path);
                }
                catch (IOException) when (attempt < 9) { }
                catch (UnauthorizedAccessException) when (attempt < 9) { }

            if (paths.All(path => !File.Exists(path)))
                return;

            SqliteConnection.ClearAllPools();

            await Task
                .Delay(TimeSpan.FromMilliseconds(50 * (attempt + 1)))
                .ConfigureAwait(false);
        }

        var remaining = paths.Where(File.Exists);

        throw new IOException($"Unable to remove E2E database files: {string.Join(", ", remaining)}");
    }
}

internal sealed record E2EReadinessResponse(bool Ready, string Scenario);
