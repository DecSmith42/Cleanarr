namespace Cleanarr.Telemetry;

public static class CleanarrTelemetryServiceCollectionExtensions
{
    public static IServiceCollection AddCleanarrTelemetry(
        this IServiceCollection services,
        IConfiguration configuration,
        IWebHostEnvironment environment)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(environment);

        var serviceName = configuration["OTEL_SERVICE_NAME"] is { Length: > 0 } configuredName
            ? configuredName
            : "Cleanarr";

        var serviceVersion = Assembly
            .GetEntryAssembly()
            ?.GetCustomAttribute<AssemblyInformationalVersionAttribute>()
            ?.InformationalVersion;

        var exportEnabled = IsExportEnabled(configuration);
        var tracingFilter = CreateHttpClientTraceFilter(configuration);

        services
            .AddOpenTelemetry()
            .ConfigureResource(resource => resource
                .AddService(serviceName, serviceVersion)
                .AddEnvironmentVariableDetector()
                .AddAttributes([new("deployment.environment.name", environment.EnvironmentName)]))
            .WithTracing(tracing => ConfigureTracing(tracing, exportEnabled, tracingFilter))
            .WithMetrics(metrics => ConfigureMetrics(metrics, exportEnabled))
            .WithLogging(logging => ConfigureLogging(logging, exportEnabled));

        return services;
    }

    private static void ConfigureTracing(
        TracerProviderBuilder tracing,
        bool exportEnabled,
        Func<HttpRequestMessage, bool> tracingFilter)
    {
        tracing
            .AddSource(CleanarrTelemetry.ActivitySourceName)
            .AddAspNetCoreInstrumentation(options => { options.RecordException = false; })
            .AddHttpClientInstrumentation(options =>
            {
                options.RecordException = false;

                options.FilterHttpRequestMessage = tracingFilter;
            })
            .AddEntityFrameworkCoreInstrumentation()
            .AddProcessor<PrivacyActivityProcessor>();

        if (exportEnabled)
            tracing.AddOtlpExporter();
    }

    /// <summary>
    ///     Decides which outbound requests get an HTTP client span: none to the Tautulli host, whose key is in the query
    ///     string, none to the fixed Telegram host, whose requests carry the bot token in the path, and none to the
    ///     configured webhook host, whose whole URL is secret (design 10 section 12). The span's URL tags would hold
    ///     those secrets; <see cref="PrivacyActivityProcessor" /> clears them on any span that does exist, as a second
    ///     layer.
    /// </summary>
    internal static Func<HttpRequestMessage, bool> CreateHttpClientTraceFilter(IConfiguration configuration)
    {
        var excludedHosts = new[]
            {
                GetConfiguredHost(configuration["Tautulli:BaseUrl"]),
                TelegramNotificationChannel.ApiHost,
                GetConfiguredHost(configuration[CleanarrNotificationConfiguration.WebhookUrlKey]),
            }
            .OfType<string>()
            .Where(static host => host.Length > 0)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        return request => request.RequestUri is not { IsAbsoluteUri: true } uri || !excludedHosts.Contains(uri.Host);
    }

    private static void ConfigureMetrics(MeterProviderBuilder metrics, bool exportEnabled)
    {
        metrics
            .AddMeter(CleanarrTelemetry.MeterName)
            .AddAspNetCoreInstrumentation()
            .AddRuntimeInstrumentation()
            .AddProcessInstrumentation();

        if (exportEnabled)
            metrics.AddOtlpExporter();
    }

    private static void ConfigureLogging(LoggerProviderBuilder logging, bool exportEnabled)
    {
        if (exportEnabled)
            logging.AddOtlpExporter();
    }

    private static bool IsExportEnabled(IConfiguration configuration)
    {
        var configured = configuration["Telemetry:Enabled"];

        if (bool.TryParse(configured, out var enabled))
            return enabled;

        return HasValue(configuration["OTEL_EXPORTER_OTLP_ENDPOINT"]) ||
               HasValue(configuration["OTEL_EXPORTER_OTLP_TRACES_ENDPOINT"]) ||
               HasValue(configuration["OTEL_EXPORTER_OTLP_METRICS_ENDPOINT"]) ||
               HasValue(configuration["OTEL_EXPORTER_OTLP_LOGS_ENDPOINT"]);
    }

    private static string? GetConfiguredHost(string? baseUrl) =>
        Uri.TryCreate(baseUrl, UriKind.Absolute, out var uri)
            ? uri.Host
            : null;

    private static bool HasValue(string? value) =>
        !string.IsNullOrWhiteSpace(value);
}
