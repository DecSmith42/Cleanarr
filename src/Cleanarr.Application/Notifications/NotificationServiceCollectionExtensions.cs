using Cleanarr.Notifications;

namespace Cleanarr.Application.Notifications;

/// <summary>Registers the notification dispatcher (design 10 section 6.1).</summary>
public static class NotificationDispatcherServiceCollectionExtensions
{
    /// <summary>
    ///     Registers <see cref="NotificationDispatcher" /> as a hosted service when <paramref name="configuration" /> has at
    ///     least one channel, and nothing otherwise. Call it before the host is built, so
    ///     <paramref name="processStartUtc" /> is captured before any hosted service starts. The host must also register
    ///     the configuration and the channel clients (<c>AddNotificationClients</c>), the persistence layer and the
    ///     application layer.
    /// </summary>
    public static IServiceCollection AddCleanarrNotificationDispatcher(
        this IServiceCollection services,
        NotificationConfiguration configuration,
        DateTimeOffset processStartUtc)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        if (!configuration.AnyChannel)
            return services;

        services.TryAddSingleton(new NotificationProcessStart(processStartUtc));
        services.TryAddSingleton<NotificationSendGate>();
        services.TryAddSingleton<NotificationDispatcher>();
        services.AddHostedService(static sp => sp.GetRequiredService<NotificationDispatcher>());

        return services;
    }
}
