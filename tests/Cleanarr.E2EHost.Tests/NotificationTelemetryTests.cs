using System.Collections.Concurrent;
using Cleanarr.Notifications;
using Cleanarr.Services;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Http;
using OpenTelemetry;
using OpenTelemetry.Trace;

namespace Cleanarr.E2EHost.Tests;

/// <summary>
///     Design 10 sections 12 and 13.1: no HTTP client span is recorded for a request to the fixed Telegram host or to
///     the configured webhook host, so no span's URL tags can carry the bot token or the webhook URL.
/// </summary>
public sealed class NotificationTelemetryTests
{
    private const string Token = "987654321:CLEANARR-TEST-TOKEN_zz9q";
    private const string WebhookUrl = "https://receiver.cleanarr-hook-host.example/CLEANARR-HOOK-PATH-q7x?key=CLEANARR-HOOK-QUERY-k3v";

    [Theory]
    [InlineData("https://api.telegram.org/bot1:a/sendMessage", false)]
    [InlineData("https://API.TELEGRAM.ORG/bot1:a/sendMessage", false)]
    [InlineData("https://receiver.cleanarr-hook-host.example/other", false)]
    [InlineData("http://tautulli.home.example:8181/api/v2?apikey=x", false)]
    [InlineData("https://radarr.home.example/api/v3/movie", true)]
    [InlineData("https://telegram.org/", true)]
    public void TheFilterExcludesTheTelegramWebhookAndTautulliHosts(string uri, bool traced)
    {
        var filter = CleanarrTelemetryServiceCollectionExtensions.CreateHttpClientTraceFilter(Configuration());

        using var request = new HttpRequestMessage(HttpMethod.Post, uri);

        Assert.Equal(traced, filter(request));
    }

    [Fact]
    public void WithNoWebhook_TheTelegramHostIsStillExcluded()
    {
        var filter = CleanarrTelemetryServiceCollectionExtensions.CreateHttpClientTraceFilter(
            new ConfigurationBuilder().Build());

        using var telegram = new HttpRequestMessage(HttpMethod.Post, "https://api.telegram.org/bot1:a/sendMessage");
        using var other = new HttpRequestMessage(HttpMethod.Get, "https://radarr.home.example/");

        Assert.False(filter(telegram));
        Assert.True(filter(other));
    }

    [Fact]
    public async Task NotificationSends_RecordNoSpanThroughTheRealPipeline()
    {
        var recorded = new ConcurrentQueue<Activity>();

        var configuration = Configuration();
        var services = new ServiceCollection();

        services.AddCleanarrTelemetry(configuration, new TestEnvironment());
        services.ConfigureOpenTelemetryTracerProvider(tracing => tracing.AddProcessor(new CaptureProcessor(recorded)));
        services.AddCleanarrNotifications(configuration);
        services.AddHttpClient("control");

        // No request leaves the machine: every connection fails at once, after the HTTP client span has started.
        services.ConfigureAll<HttpClientFactoryOptions>(options =>
            options.HttpMessageHandlerBuilderActions.Add(handlerBuilder =>
                handlerBuilder.PrimaryHandler = new SocketsHttpHandler
                {
                    AllowAutoRedirect = false,
                    ConnectCallback = static (_, _) => throw new HttpRequestException("no network in tests"),
                }));

        await using var app = services.BuildServiceProvider();

        // Starts the tracer provider and its HTTP client instrumentation.
        Assert.NotNull(app.GetRequiredService<TracerProvider>());

        await app.GetRequiredService<ITelegramNotificationClient>()
            .SendAsync(Message());

        await app.GetRequiredService<IWebhookNotificationClient>()
            .SendAsync(Message());

        using (var control = app.GetRequiredService<IHttpClientFactory>()
                   .CreateClient("control"))
            await Assert.ThrowsAsync<HttpRequestException>(() => control.GetAsync("https://control.home.example/control-marker"));

        // Control: the ordinary request was recorded, so the capture works.
        Assert.Contains(recorded, activity => Equals(activity.GetTagItem("server.address"), "control.home.example"));

        var everything = string.Join('\n',
            recorded.Select(activity => string.Join('|',
                activity.TagObjects.Select(tag => $"{tag.Key}={tag.Value}").Append(activity.DisplayName))));

        Assert.DoesNotContain("api.telegram.org", everything, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("cleanarr-hook-host", everything, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("CLEANARR-TEST-TOKEN", everything, StringComparison.Ordinal);
        Assert.DoesNotContain("CLEANARR-HOOK", everything, StringComparison.Ordinal);
    }

    private static Dictionary<string, string?> Values() =>
        new()
        {
            ["Tautulli:BaseUrl"] = "http://tautulli.home.example:8181",
            [CleanarrNotificationConfiguration.TelegramBotTokenKey] = Token,
            [CleanarrNotificationConfiguration.TelegramChatIdKey] = "-1009876543210123",
            [CleanarrNotificationConfiguration.WebhookUrlKey] = WebhookUrl,
            ["Telemetry:Enabled"] = "false",
        };

    private static IConfiguration Configuration() =>
        new ConfigurationBuilder()
            .AddInMemoryCollection(Values())
            .Build();

    private static NotificationMessage Message() =>
        new()
        {
            SendId = Guid.NewGuid(),
            Kind = NotificationKind.Test,
            SentUtc = DateTimeOffset.UnixEpoch,
        };

    private sealed class TestEnvironment : IWebHostEnvironment
    {
        public string WebRootPath { get; set; } = "";
        public IFileProvider WebRootFileProvider { get; set; } = new NullFileProvider();
        public string ApplicationName { get; set; } = "Cleanarr.Tests";
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
        public string ContentRootPath { get; set; } = "";
        public string EnvironmentName { get; set; } = "Testing";
    }

    private sealed class CaptureProcessor(ConcurrentQueue<Activity> recorded) : BaseProcessor<Activity>
    {
        public override void OnEnd(Activity data) =>
            recorded.Enqueue(data);
    }
}
