namespace Cleanarr.Seerr;

public static class SeerrServiceCollectionExtensions
{
    /// <summary>
    ///     Registers the typed, read-only Seerr client. Call it only when Seerr is configured; without it, the application
    ///     layer falls back to <see cref="UnconfiguredSeerrClient" />.
    /// </summary>
    public static IServiceCollection AddSeerrClient(this IServiceCollection services, Action<SeerrOptions> configure)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configure);

        services
            .AddOptions<SeerrOptions>()
            .Configure(configure)
            .Validate(static options => TryGetBaseAddress(options.BaseUrl, out _),
                "Seerr BaseUrl must be an absolute HTTP or HTTPS URL without a query or fragment.")
            .Validate(static options => IsValidHeaderValue(options.ApiKey),
                "Seerr ApiKey must not be blank or contain line breaks.")
            .Validate(static options => options.PageSize is >= SeerrOptions.MinPageSize and <= SeerrOptions.MaxPageSize,
                "Seerr PageSize must be between 1 and 500.")
            .Validate(static options =>
                    options.MaxRequests is >= SeerrOptions.MinMaxRequests and <= SeerrOptions.MaxMaxRequests,
                "Seerr MaxRequests must be between 1 and 1000000.")
            .Validate(static options => options.MaxUsers is >= SeerrOptions.MinMaxUsers and <= SeerrOptions.MaxMaxUsers,
                "Seerr MaxUsers must be between 1 and 1000000.")
            .Validate(static options => options.MaxRateLimitRetries is >= 0 and <= SeerrOptions.MaxMaxRateLimitRetries,
                "Seerr MaxRateLimitRetries must be between 0 and 5.")
            .Validate(static options =>
                    options.Timeout >= SeerrOptions.MinTimeout && options.Timeout <= SeerrOptions.MaxTimeout,
                "Seerr Timeout must be between 1 second and 5 minutes.")
            .ValidateOnStart();

        services
            .AddHttpClient<ISeerrClient, SeerrClient>(static (serviceProvider, httpClient) =>
            {
                // Resolving the value runs the validators above, so the header is only set once the key is valid.
                var options = serviceProvider.GetRequiredService<IOptions<SeerrOptions>>()
                    .Value;

                _ = TryGetBaseAddress(options.BaseUrl, out var baseAddress);

                httpClient.BaseAddress = baseAddress;
                httpClient.Timeout = options.Timeout;
                httpClient.DefaultRequestHeaders.Accept.Add(new("application/json"));
                httpClient.DefaultRequestHeaders.TryAddWithoutValidation("X-Api-Key", options.ApiKey);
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

    private static bool IsValidHeaderValue(string? value) =>
        !string.IsNullOrWhiteSpace(value) &&
        !value.Contains('\r', StringComparison.Ordinal) &&
        !value.Contains('\n', StringComparison.Ordinal);
}
