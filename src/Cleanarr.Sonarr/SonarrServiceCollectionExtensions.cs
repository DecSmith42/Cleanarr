namespace Cleanarr.Sonarr;

public static class SonarrServiceCollectionExtensions
{
    public static IServiceCollection AddSonarrClient(
        this IServiceCollection services,
        Action<SonarrOptions> configureOptions)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configureOptions);

        services
            .AddOptions<SonarrOptions>()
            .Configure(configureOptions)
            .Validate(options => TryGetBaseAddress(options.BaseUrl, out _),
                "Sonarr BaseUrl must be an absolute HTTP or HTTPS URL.")
            .Validate(static options => IsValidHeaderValue(options.ApiKey),
                "Sonarr ApiKey must not be blank or contain line breaks.")
            .ValidateOnStart();

        services.AddHttpClient<ISonarrClient, SonarrClient>(static (serviceProvider, httpClient) =>
        {
            var options = serviceProvider.GetRequiredService<IOptions<SonarrOptions>>()
                .Value;

            _ = TryGetBaseAddress(options.BaseUrl, out var baseAddress);
            httpClient.BaseAddress = baseAddress;
            httpClient.DefaultRequestHeaders.Accept.Add(new("application/json"));
            httpClient.DefaultRequestHeaders.Add("X-Api-Key", options.ApiKey);
        })
        // Never follow a redirect: it would send the credential to whatever address the redirect names, and could
        // turn a DELETE into a GET that answers 200. A 3xx reaches the client instead, which fails it.
        .UseSocketsHttpHandler(static (handler, _) => handler.AllowAutoRedirect = false);

        return services;
    }

    private static bool TryGetBaseAddress(string? value, out Uri? baseAddress)
    {
        baseAddress = null;

        if (string.IsNullOrWhiteSpace(value) ||
            !Uri.TryCreate(value.Trim(), UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) ||
            string.IsNullOrWhiteSpace(uri.Host) ||
            !string.IsNullOrEmpty(uri.Query) ||
            !string.IsNullOrEmpty(uri.Fragment))
            return false;

        var builder = new UriBuilder(uri)
        {
            Path = uri.AbsolutePath.TrimEnd('/') + "/",
        };

        baseAddress = builder.Uri;

        return true;
    }

    private static bool IsValidHeaderValue(string value) =>
        !string.IsNullOrWhiteSpace(value) &&
        !value.Contains('\r', StringComparison.Ordinal) &&
        !value.Contains('\n', StringComparison.Ordinal);
}
