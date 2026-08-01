namespace Cleanarr.Radarr;

public static class ServiceCollectionExtensions
{
    public static IServiceCollection AddRadarrClient(this IServiceCollection services, Action<RadarrOptions> configure)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configure);

        services
            .AddOptions<RadarrOptions>()
            .Configure(configure)
            .Validate(static options => TryGetBaseUri(options.BaseUrl, out _),
                "Radarr BaseUrl must be an absolute HTTP or HTTPS URL.")
            .Validate(static options => IsValidApiKey(options.ApiKey),
                "Radarr ApiKey must not be blank or contain line breaks.")
            .ValidateOnStart();

        services.AddHttpClient<IRadarrClient, RadarrClient>(static (serviceProvider, httpClient) =>
        {
            var options = serviceProvider.GetRequiredService<IOptions<RadarrOptions>>()
                .Value;

            _ = TryGetBaseUri(options.BaseUrl, out var baseUri);

            httpClient.BaseAddress = baseUri;
            httpClient.DefaultRequestHeaders.Accept.Add(new("application/json"));
            _ = httpClient.DefaultRequestHeaders.TryAddWithoutValidation("X-Api-Key", options.ApiKey);
        });

        return services;
    }

    private static bool TryGetBaseUri(string baseUrl, out Uri? normalizedUri)
    {
        normalizedUri = null;

        if (!Uri.TryCreate(baseUrl, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) ||
            string.IsNullOrEmpty(uri.Host) ||
            !string.IsNullOrEmpty(uri.Query) ||
            !string.IsNullOrEmpty(uri.Fragment))
            return false;

        var builder = new UriBuilder(uri)
        {
            Path = $"{uri.AbsolutePath.TrimEnd('/')}/",
        };

        normalizedUri = builder.Uri;

        return true;
    }

    private static bool IsValidApiKey(string apiKey) =>
        !string.IsNullOrWhiteSpace(apiKey) &&
        !apiKey.Contains('\r', StringComparison.Ordinal) &&
        !apiKey.Contains('\n', StringComparison.Ordinal);
}
