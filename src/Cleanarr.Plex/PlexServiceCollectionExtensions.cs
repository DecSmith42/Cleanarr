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

        services.AddHttpClient<IPlexClient, PlexClient>();

        return services;
    }
}
