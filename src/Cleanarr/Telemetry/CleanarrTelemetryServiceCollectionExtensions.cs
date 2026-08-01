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
        var tautulliHost = GetConfiguredHost(configuration["Tautulli:BaseUrl"]);

        services
            .AddOpenTelemetry()
            .ConfigureResource(resource => resource
                .AddService(serviceName, serviceVersion)
                .AddEnvironmentVariableDetector()
                .AddAttributes([new("deployment.environment.name", environment.EnvironmentName)]))
            .WithTracing(tracing => ConfigureTracing(tracing, exportEnabled, tautulliHost))
            .WithMetrics(metrics => ConfigureMetrics(metrics, exportEnabled))
            .WithLogging(logging => ConfigureLogging(logging, exportEnabled));

        return services;
    }

    private static void ConfigureTracing(TracerProviderBuilder tracing, bool exportEnabled, string? tautulliHost)
    {
        tracing
            .AddSource(CleanarrTelemetry.ActivitySourceName)
            .AddAspNetCoreInstrumentation(options => { options.RecordException = false; })
            .AddHttpClientInstrumentation(options =>
            {
                options.RecordException = false;

                options.FilterHttpRequestMessage = request =>
                    tautulliHost is null ||
                    !string.Equals(request.RequestUri?.Host, tautulliHost, StringComparison.OrdinalIgnoreCase);
            })
            .AddEntityFrameworkCoreInstrumentation()
            .AddProcessor<PrivacyActivityProcessor>();

        if (exportEnabled)
            tracing.AddOtlpExporter();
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
