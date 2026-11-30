if (AdminPasswordHashCommand.IsRequested(args))
    return AdminPasswordHashCommand.Run(args);

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddCleanarrTelemetry(builder.Configuration, builder.Environment);

builder
    .Services
    .AddRazorComponents()
    .AddInteractiveServerComponents();

builder.Services.AddCleanarrAuthentication(builder.Configuration);

builder.Services.AddMudServices();

builder.Services.AddRadarrClient(options => builder
    .Configuration
    .GetSection("Radarr")
    .Bind(options));

builder.Services.AddSonarrClient(options => builder
    .Configuration
    .GetSection("Sonarr")
    .Bind(options));

builder.Services.AddPlexClient(options => builder
    .Configuration
    .GetSection("Plex")
    .Bind(options));

builder.Services.AddTautulliClient(options => builder
    .Configuration
    .GetSection("Tautulli")
    .Bind(options));

builder.Services.AddTmdbClient(options => builder
    .Configuration
    .GetSection("Tmdb")
    .Bind(options));

// Optional. Must come before AddCleanarrApplication, whose fallback registers UnconfiguredSeerrClient.
builder.Services.AddCleanarrSeerr(builder.Configuration);

var connectionString = builder.Configuration.GetConnectionString("Cleanarr") ?? "Data Source=cleanarr.db";
builder.Services.AddCleanarrPersistence(connectionString);

builder.Services.AddSingleton<IStorageVolumeSource, HostStorageVolumeSource>();

var storagePath = builder.Configuration["Storage:Path"];

if (!string.IsNullOrWhiteSpace(storagePath))
    builder.Services.AddSingleton<IStorageMeasurementProvider>(services =>
        new FileSystemStorageMeasurementProvider(storagePath,
            services.GetRequiredService<IStorageVolumeSource>(),
            services.GetRequiredService<IClock>()));

var tvStoragePath = builder.Configuration["Storage:TvPath"];

if (!string.IsNullOrWhiteSpace(tvStoragePath))
    builder.Services.AddSingleton<ITvStorageMeasurementProvider>(services =>
        new FileSystemTvStorageMeasurementProvider(tvStoragePath,
            services.GetRequiredService<IStorageVolumeSource>(),
            services.GetRequiredService<IClock>()));

builder.Services.AddCleanarrApplication(options =>
{
    options.ScheduleInterval = builder.Configuration.GetValue("Ranking:ScheduleInterval", TimeSpan.FromHours(6));
    options.RunOnStartup = builder.Configuration.GetValue("Ranking:RunOnStartup", false);

    if (builder.Environment.IsDevelopment())
    {
        options.DebugItemLimit = builder.Configuration.GetValue<int?>("Ranking:DebugItemLimit");
        options.TvDebugItemLimit = builder.Configuration.GetValue<int?>("Ranking:TvDebugItemLimit");
    }

    options.CorrelationCacheFreshnessThreshold = builder.Configuration.GetValue(
        "Ranking:CorrelationCacheFreshnessThreshold",
        TimeSpan.FromDays(30));

    options.TmdbMetadataCacheFreshnessThreshold = builder.Configuration.GetValue(
        "Ranking:TmdbMetadataCacheFreshnessThreshold",
        TimeSpan.FromDays(30));
});

var app = builder.Build();

app.EnsureCleanarrHostFiltering();
app.EnsureCleanarrForwardedHeaders();

await app.Services.MigrateDatabaseAsync();

// First, so HSTS, HTTPS redirection, cookies and re-executed error pages all see the forwarded scheme.
app.UseCleanarrForwardedHeaders();

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error", true);
    app.UseHsts();
}

app.UseStatusCodePagesWithReExecute("/not-found", createScopeForStatusCodePages: true);
app.UseHttpsRedirection();

app.UseCleanarrAuthentication();

app
    .MapStaticAssets()
    .AllowAnonymous();

app
    .MapRazorComponents<App>()
    .AddInteractiveServerRenderMode();

app.MapCleanarrAccountEndpoints();

app.Run();

return 0;
