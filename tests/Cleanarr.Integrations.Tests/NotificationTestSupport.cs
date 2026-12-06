using System.Collections.Concurrent;
using Microsoft.Extensions.Http;
using Microsoft.Extensions.Logging;

namespace Cleanarr.Integrations.Tests;

/// <summary>
///     Distinctive notification secrets (design 10 section 13) that cannot appear anywhere by chance, and helpers that
///     build the clients through their real registration.
/// </summary>
internal static class NotificationTestValues
{
    public const string BotToken = "987654321:CLEANARR-TEST-TOKEN_zz9q";

    /// <summary>The secret part of the token alone, which must not appear either.</summary>
    public const string BotTokenSecretPart = "CLEANARR-TEST-TOKEN_zz9q";

    public const long ChatId = -1009876543210123;

    public const string ChatIdText = "1009876543210123";

    public const string WebhookPath = "CLEANARR-HOOK-PATH-q7x";

    public const string WebhookQuery = "CLEANARR-HOOK-QUERY-k3v";

    public const string WebhookHost = "receiver.cleanarr-hook-host.example";

    public const string WebhookUrl = $"https://{WebhookHost}/{WebhookPath}/in?key={WebhookQuery}";

    public const string AuthorizationSecret = "CLEANARR-HOOK-AUTH-w8m";

    public const string AuthorizationHeader = $"Bearer {AuthorizationSecret}";

    /// <summary>Every value that must never reach a log, exception, result or other output.</summary>
    public static readonly string[] Secrets =
    [
        BotToken, BotTokenSecretPart, ChatIdText, WebhookHost, WebhookPath, WebhookQuery, AuthorizationSecret,
    ];

    public static TelegramNotificationChannel Telegram() =>
        new(BotToken, ChatId);

    public static WebhookNotificationChannel Webhook(string url = WebhookUrl, string? authorization = AuthorizationHeader) =>
        new(new(url), authorization);

    public static NotificationConfiguration Configuration(
        TelegramNotificationChannel? telegram = null,
        WebhookNotificationChannel? webhook = null,
        TimeSpan? timeout = null) =>
        new(telegram, webhook, timeout ?? NotificationConfigurationRules.DefaultTimeout, null, false);

    public static NotificationMessage Message(NotificationKind kind = NotificationKind.RunDeleted, bool latched = false) =>
        new()
        {
            SendId = Guid.Parse("6f1f8a52-3f7e-4d4a-9a55-0d1c8f0e2b11"),
            Kind = kind,
            SentUtc = new(2026, 12, 6, 9, 30, 0, TimeSpan.Zero),
            Runs =
            [
                new()
                {
                    Kind = kind,
                    Library = NotificationLibrary.Movies,
                    Mode = Cleanarr.Domain.Automation.AutomationMode.Execute,
                    RunId = Guid.Parse("0b7c2a3e-9a1d-4b8e-8f2a-5c6d7e8f9a0b"),
                    Status = latched
                        ? NotificationRunStatus.Stopped
                        : NotificationRunStatus.Completed,
                    StopReason = latched
                        ? Cleanarr.Domain.Automation.AutomationStopReason.DeleteFailed
                        : Cleanarr.Domain.Automation.AutomationStopReason.TargetReached,
                    Latched = latched,
                    Counts = new()
                    {
                        Planned = 3,
                        Deleted = 2,
                        Refused = 1,
                    },
                    ExpectedBytes = 12_300_000_000,
                    StartFreeBytes = 100_000_000_000,
                    EndFreeBytes = 112_000_000_000,
                    TargetFreeBytes = 110_000_000_000,
                },
            ],
        };

    /// <summary>
    ///     Builds the clients through the real registration, with <paramref name="handler" /> as the primary handler of
    ///     both, and logging at its most verbose into <paramref name="logs" /> when given.
    /// </summary>
    public static ServiceProvider Build(
        HttpMessageHandler handler,
        NotificationConfiguration configuration,
        CapturingLoggerProvider? logs = null,
        Uri? telegramBaseAddress = null)
    {
        var services = new ServiceCollection();

        if (logs is not null)
            services.AddLogging(logging => logging
                .SetMinimumLevel(LogLevel.Trace)
                .AddProvider(logs));

        NotificationServiceCollectionExtensions.AddNotificationClients(services,
            configuration,
            telegramBaseAddress ?? TelegramNotificationChannel.ApiBaseAddress);

        // Replaces only the primary handler; the registration's other settings (no loggers, timeout) stay.
        services.ConfigureAll<HttpClientFactoryOptions>(options =>
            options.HttpMessageHandlerBuilderActions.Add(builder => builder.PrimaryHandler = handler));

        return services.BuildServiceProvider(true);
    }

    /// <summary>Builds the clients through the real registration and their real handler.</summary>
    public static ServiceProvider BuildReal(
        NotificationConfiguration configuration,
        Uri? telegramBaseAddress = null,
        Action<SocketsHttpHandler>? configureHandler = null)
    {
        var services = new ServiceCollection();

        NotificationServiceCollectionExtensions.AddNotificationClients(services,
            configuration,
            telegramBaseAddress ?? TelegramNotificationChannel.ApiBaseAddress);

        if (configureHandler is not null)
            services.ConfigureAll<HttpClientFactoryOptions>(options =>
                options.HttpMessageHandlerBuilderActions.Add(builder =>
                    configureHandler((SocketsHttpHandler)builder.PrimaryHandler)));

        return services.BuildServiceProvider(true);
    }

    public static void AssertNoSecret(string text)
    {
        foreach (var secret in Secrets)
            Assert.DoesNotContain(secret, text, StringComparison.OrdinalIgnoreCase);
    }

    public static void AssertNoSecret(NotificationSendResult result) =>
        AssertNoSecret(result.ToString());
}

/// <summary>Captures every log line, its structured values and any exception text.</summary>
internal sealed class CapturingLoggerProvider : ILoggerProvider
{
    private readonly ConcurrentQueue<string> _lines = new();

    public IReadOnlyCollection<string> Lines => _lines.ToArray();

    public ILogger CreateLogger(string categoryName) =>
        new CapturingLogger(categoryName, _lines);

    public void Dispose() { }

    private sealed class CapturingLogger(string category, ConcurrentQueue<string> lines) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull =>
            null;

        public bool IsEnabled(LogLevel logLevel) =>
            true;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            var values = state is IEnumerable<KeyValuePair<string, object?>> pairs
                ? string.Join('|', pairs.Select(pair => $"{pair.Key}={pair.Value}"))
                : "";

            lines.Enqueue($"{logLevel}|{category}|{formatter(state, exception)}|{values}|{exception}");
        }
    }
}
