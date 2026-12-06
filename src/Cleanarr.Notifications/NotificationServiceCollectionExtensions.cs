namespace Cleanarr.Notifications;

/// <summary>The client timeout, registered so the Telegram client can bound its body read with it too.</summary>
internal sealed record NotificationClientTimeout(TimeSpan Value);

/// <summary>
///     Registers the notification clients for the channels a validated <see cref="NotificationConfiguration" /> holds
///     (design 10 sections 8.2 and 9). An unconfigured channel registers nothing.
/// </summary>
public static class NotificationServiceCollectionExtensions
{
    /// <summary>
    ///     Registers the pinned configuration, and a typed client for each configured channel: no redirect following, no
    ///     HTTP client logging, the configured timeout, and no resilience handler.
    /// </summary>
    public static IServiceCollection AddNotificationClients(
        this IServiceCollection services,
        NotificationConfiguration configuration) =>
        AddNotificationClients(services, configuration, TelegramNotificationChannel.ApiBaseAddress);

    /// <summary>
    ///     As above, with the Telegram base address replaced, so tests can point the client at a loopback server. The
    ///     production overload always uses the fixed <see cref="TelegramNotificationChannel.ApiBaseAddress" />.
    /// </summary>
    internal static IServiceCollection AddNotificationClients(
        IServiceCollection services,
        NotificationConfiguration configuration,
        Uri telegramBaseAddress)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(telegramBaseAddress);

        services.AddSingleton(configuration);
        services.AddSingleton(new NotificationClientTimeout(configuration.Timeout));

        if (configuration.Telegram is { } telegram)
        {
            services.AddSingleton(telegram);

            services
                .AddHttpClient<ITelegramNotificationClient, TelegramNotificationClient>(client =>
                {
                    client.BaseAddress = telegramBaseAddress;
                    client.Timeout = configuration.Timeout;
                })
                // Never follow a redirect: a 3xx is Redirected, never success.
                .UseSocketsHttpHandler(static (handler, _) => handler.AllowAutoRedirect = false)
                // The token is in the request URI, which HTTP client log lines include.
                .RemoveAllLoggers();
        }

        if (configuration.Webhook is { } webhook)
        {
            services.AddSingleton(webhook);

            services
                .AddHttpClient<IWebhookNotificationClient, WebhookNotificationClient>(client =>
                {
                    client.Timeout = configuration.Timeout;
                })
                // A followed redirect would send the Authorization header to the address it names.
                .UseSocketsHttpHandler(static (handler, _) => handler.AllowAutoRedirect = false)
                // The whole URL is secret.
                .RemoveAllLoggers();
        }

        return services;
    }
}
