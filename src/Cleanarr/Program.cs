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

// Optional. Validates the Notifications keys and stops startup naming the key; registers a client per configured channel.
var notificationWarnings = builder.Services.AddCleanarrNotifications(builder.Configuration);

var connectionString = builder.Configuration.GetConnectionString("Cleanarr") ?? "Data Source=cleanarr.db";
builder.Services.AddCleanarrPersistence(connectionString);

// The key ring for the session and antiforgery cookies, next to the database unless DataProtection:KeysPath is set.
builder.Services.AddCleanarrDataProtection(builder.Configuration, connectionString);

// The automation master switch: read once here, pinned, off by default. A non-boolean value stops startup.
builder.Services.AddCleanarrAutomation(builder.Configuration);

// Validates the Storage section and stops startup on a structural error. Must come before AddCleanarrApplication,
// whose fallback registers a legacy layout.
var storageWarnings = builder.Services.AddCleanarrStorage(builder.Configuration);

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

foreach (var warning in storageWarnings)
    app.Logger.LogWarning("Storage configuration: {Warning}", warning);

foreach (var warning in notificationWarnings)
    app.Logger.LogWarning("Notification configuration: {Warning}", warning);

app.EnsureCleanarrHostFiltering();
app.EnsureCleanarrForwardedHeaders();

// After the other startup checks, so a refused configuration writes nothing, and before migrations.
app.EnsureCleanarrDataProtectionKeys();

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
app.MapCleanarrLegacySettingsRedirects();

app.Run();

return 0;
