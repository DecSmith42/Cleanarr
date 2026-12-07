namespace Cleanarr.Plex;

[PublicAPI]
public static class PlexServiceCollectionExtensions
{
    public static IServiceCollection AddPlexClient(
        this IServiceCollection services,
        Action<PlexOptions> configureOptions)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configureOptions);

        services
            .AddOptions<PlexOptions>()
            .Configure(configureOptions)
            .Validate(static options => PlexOptionsValidation.GetFailures(options)
                                            .Count ==
                                        0,
                "The Plex client configuration is invalid.")
            .ValidateOnStart();

        services
            .AddHttpClient<IPlexClient, PlexClient>()
            // Never follow a redirect: it would send the credential to whatever address the redirect names. A 3xx
            // reaches the client instead, which fails it.
            .UseSocketsHttpHandler(static (handler, _) => handler.AllowAutoRedirect = false)
            // Library lookups carry watch-history GUIDs in the query: keep default request logging off, as for Tautulli.
            .RemoveAllLoggers();

        return services;
    }
}
