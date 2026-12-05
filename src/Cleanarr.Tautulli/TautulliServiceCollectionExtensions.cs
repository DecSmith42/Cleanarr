namespace Cleanarr.Tautulli;

public static class TautulliServiceCollectionExtensions
{
    public static IServiceCollection AddTautulliClient(
        this IServiceCollection services,
        Action<TautulliOptions> configure)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configure);

        services
            .AddOptions<TautulliOptions>()
            .Configure(configure)
            .Validate(options => IsValidBaseUrl(options.BaseUrl),
                "Tautulli BaseUrl must be an absolute HTTP or HTTPS URL.")
            .Validate(options => !string.IsNullOrWhiteSpace(options.ApiKey), "Tautulli ApiKey must not be empty.")
            .ValidateOnStart();

        services
            .AddHttpClient<ITautulliClient, TautulliClient>((serviceProvider, client) =>
            {
                var options = serviceProvider.GetRequiredService<IOptions<TautulliOptions>>()
                    .Value;

                client.BaseAddress = CreateBaseAddress(options.BaseUrl);
            })
            // Never follow a redirect: it would send the credential to whatever address the redirect names. A 3xx
            // reaches the client instead, which fails it.
            .UseSocketsHttpHandler(static (handler, _) => handler.AllowAutoRedirect = false)
            .RemoveAllLoggers();

        return services;
    }

    private static bool IsValidBaseUrl(string baseUrl) =>
        Uri.TryCreate(baseUrl, UriKind.Absolute, out var baseUri) &&
        baseUri.Scheme is "http" or "https" &&
        !string.IsNullOrEmpty(baseUri.Host) &&
        string.IsNullOrEmpty(baseUri.Query) &&
        string.IsNullOrEmpty(baseUri.Fragment);

    private static Uri CreateBaseAddress(string baseUrl)
    {
        var builder = new UriBuilder(baseUrl);

        if (!builder.Path.EndsWith('/'))
            builder.Path += '/';

        return builder.Uri;
    }
}
