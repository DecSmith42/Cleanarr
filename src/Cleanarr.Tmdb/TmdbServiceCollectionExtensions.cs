namespace Cleanarr.Tmdb;

public static class TmdbServiceCollectionExtensions
{
    public static IServiceCollection AddTmdbClient(this IServiceCollection services, Action<TmdbOptions> configure)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configure);

        services
            .AddOptions<TmdbOptions>()
            .Configure(configure)
            .Validate(static options => TryGetBaseAddress(options.BaseUrl, out _),
                "TMDb BaseUrl must be an absolute HTTP or HTTPS URL without a query or fragment.")
            .Validate(static options => HasValidCredentials(options),
                "Configure exactly one valid TMDb credential: AccessToken for a v4 bearer token or ApiKey for a v3 API key.")
            .Validate(static options => options.MaxRateLimitRetries >= 0,
                "TMDb MaxRateLimitRetries must not be negative.")
            .ValidateOnStart();

        services
            .AddHttpClient<ITmdbClient, TmdbClient>(static (serviceProvider, httpClient) =>
            {
                var options = serviceProvider.GetRequiredService<IOptions<TmdbOptions>>()
                    .Value;

                _ = TryGetBaseAddress(options.BaseUrl, out var baseAddress);

                httpClient.BaseAddress = baseAddress;
                httpClient.DefaultRequestHeaders.Accept.Add(new("application/json"));

                if (!string.IsNullOrWhiteSpace(options.AccessToken))
                    httpClient.DefaultRequestHeaders.Authorization = new("Bearer", options.AccessToken);
            })
            // Never follow a redirect: it would send the credential to whatever address the redirect names. A 3xx
            // reaches the client instead, which fails it.
            .UseSocketsHttpHandler(static (handler, _) => handler.AllowAutoRedirect = false)
            .RemoveAllLoggers();

        return services;
    }

    private static bool TryGetBaseAddress(string? value, out Uri? baseAddress)
    {
        baseAddress = null;

        if (string.IsNullOrWhiteSpace(value) ||
            !Uri.TryCreate(value.Trim(), UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) ||
            string.IsNullOrEmpty(uri.Host) ||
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

    private static bool HasValidCredentials(TmdbOptions options)
    {
        var hasAccessToken = !string.IsNullOrWhiteSpace(options.AccessToken);
        var hasApiKey = !string.IsNullOrWhiteSpace(options.ApiKey);

        return hasAccessToken ^ hasApiKey &&
               IsValidCredential(hasAccessToken
                   ? options.AccessToken
                   : options.ApiKey);
    }

    private static bool IsValidCredential(string value) =>
        !string.IsNullOrWhiteSpace(value) &&
        !value.Contains('\r', StringComparison.Ordinal) &&
        !value.Contains('\n', StringComparison.Ordinal);
}
