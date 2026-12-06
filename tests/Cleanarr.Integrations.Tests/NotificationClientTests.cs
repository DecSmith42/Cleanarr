using Microsoft.Extensions.Logging;
using System.Security.Authentication;
using System.Text.Json.Nodes;
using static Cleanarr.Integrations.Tests.NotificationTestValues;

namespace Cleanarr.Integrations.Tests;

/// <summary>
///     Design 10 section 13.1: the Telegram and webhook clients through their real registration, against simulated
///     HTTP. Each send is exactly one request; only a failure before any request byte was sent is retryable.
/// </summary>
public sealed class NotificationClientTests
{
    private const string TelegramOk = """{"ok":true,"result":{"message_id":1}}""";

    // ---- Telegram request shape ----

    [Fact]
    public async Task Telegram_PostsOnePlainTextSendMessageWithTheTokenInThePathOnly()
    {
        var handler = SnapshotHttpMessageHandler.Returning(TelegramOk);
        await using var provider = Build(handler, Configuration(Telegram()));

        var result = await provider.GetRequiredService<ITelegramNotificationClient>()
            .SendAsync(Message());

        Assert.True(result.Sent);
        Assert.Equal(200, result.HttpStatus);

        var request = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal($"https://api.telegram.org/bot{BotToken}/sendMessage", request.Uri.AbsoluteUri);
        Assert.Empty(request.Uri.Query);
        Assert.StartsWith("application/json", request.Header("Content-Type"), StringComparison.Ordinal);
        Assert.False(request.Headers.ContainsKey("Authorization"));

        foreach (var (name, values) in request.Headers)
            Assert.DoesNotContain(values, value => value.Contains(BotTokenSecretPart, StringComparison.Ordinal) ||
                                                   name.Contains(BotTokenSecretPart, StringComparison.Ordinal));

        var body = JsonNode.Parse(request.Body!)!.AsObject();

        Assert.Equal(["chat_id", "text", "link_preview_options", "disable_notification"],
            body.Select(static pair => pair.Key));

        Assert.Equal(JsonValueKind.Number, body["chat_id"]!.GetValueKind());
        Assert.Equal(ChatId, body["chat_id"]!.GetValue<long>());
        Assert.Equal(NotificationTextFormatter.Format(Message()), body["text"]!.GetValue<string>());
        Assert.True(body["link_preview_options"]!["is_disabled"]!.GetValue<bool>());
        Assert.False(body["disable_notification"]!.GetValue<bool>());
        Assert.DoesNotContain(BotTokenSecretPart, request.Body!, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(NotificationKind.DryRunResults, false, true)]
    [InlineData(NotificationKind.Test, false, true)]
    [InlineData(NotificationKind.RunDeleted, false, false)]
    [InlineData(NotificationKind.RunNeedsAttention, true, false)]
    [InlineData(NotificationKind.DryRunResults, true, false)]
    public async Task Telegram_SendsSilentlyOnlyForDryRunResultsAndTestsAndNeverWhenLatched(
        NotificationKind kind,
        bool latched,
        bool silent)
    {
        var handler = SnapshotHttpMessageHandler.Returning(TelegramOk);
        await using var provider = Build(handler, Configuration(Telegram()));

        await provider.GetRequiredService<ITelegramNotificationClient>()
            .SendAsync(Message(kind, latched));

        var body = JsonNode.Parse(Assert.Single(handler.Requests).Body!)!;
        Assert.Equal(silent, body["disable_notification"]!.GetValue<bool>());
    }

    [Fact]
    public async Task Telegram_DigestOfDryRunResultsOnlyIsSilent()
    {
        var handler = SnapshotHttpMessageHandler.Returning(TelegramOk);
        await using var provider = Build(handler, Configuration(Telegram()));
        var client = provider.GetRequiredService<ITelegramNotificationClient>();

        await client.SendAsync(Digest(NotificationKind.DryRunResults));
        await client.SendAsync(Digest(NotificationKind.DryRunResults, NotificationKind.RunDeleted));

        Assert.True(JsonNode.Parse(handler.Requests[0].Body!)!["disable_notification"]!.GetValue<bool>());
        Assert.False(JsonNode.Parse(handler.Requests[1].Body!)!["disable_notification"]!.GetValue<bool>());
    }

    [Fact]
    public async Task Telegram_SendsATitleWithEveryHtmlAndMarkdownSpecialCharacterUnchanged()
    {
        const string title = """<b>&amp; _*[]()~`>#+-=|{}.!\ "quoted" 'single'""";

        var handler = SnapshotHttpMessageHandler.Returning(TelegramOk);
        await using var provider = Build(handler, Configuration(Telegram()));

        var message = Message() with
        {
            Runs = [Message().Runs![0] with { Titles = [title] }],
        };

        await provider.GetRequiredService<ITelegramNotificationClient>()
            .SendAsync(message);

        var body = JsonNode.Parse(Assert.Single(handler.Requests).Body!)!.AsObject();

        Assert.Contains("- " + title, body["text"]!.GetValue<string>(), StringComparison.Ordinal);
        Assert.False(body.ContainsKey("parse_mode"));
        Assert.False(body.ContainsKey("entities"));
    }

    // ---- Telegram answers ----

    [Theory]
    [InlineData("""{"ok":false,"error_code":400,"description":"CLEANARR-DESCRIPTION-r2d"}""")]
    [InlineData("not json")]
    [InlineData("""{"result":{}}""")]
    [InlineData("")]
    public async Task Telegram_A2xxWithoutOkTrueIsUnknownAndFinal(string json)
    {
        var handler = SnapshotHttpMessageHandler.Returning(json);
        await using var provider = Build(handler, Configuration(Telegram()));

        var result = await provider.GetRequiredService<ITelegramNotificationClient>()
            .SendAsync(Message());

        Assert.False(result.Sent);
        Assert.Equal(NotificationFailureCategory.Unknown, result.FailureCategory);
        Assert.Equal(200, result.HttpStatus);
        Assert.False(result.Retryable);
        Assert.Single(handler.Requests);
        Assert.DoesNotContain("CLEANARR-DESCRIPTION", result.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Telegram_A2xxWithABodyOver64KiBIsUnknown()
    {
        var json = """{"ok":true,"result":{"text":""" + "\"" + new string('a', 70 * 1024) + "\"}}";
        var handler = SnapshotHttpMessageHandler.Returning(json);
        await using var provider = Build(handler, Configuration(Telegram()));

        var result = await provider.GetRequiredService<ITelegramNotificationClient>()
            .SendAsync(Message());

        Assert.Equal(NotificationFailureCategory.Unknown, result.FailureCategory);
    }

    [Fact]
    public async Task Telegram_A429WithRetryAfterIsRateLimitedFinalAndSentOnce()
    {
        var handler = SnapshotHttpMessageHandler.Returning(
            """{"ok":false,"error_code":429,"description":"Too Many Requests: retry after 5","parameters":{"retry_after":5}}""",
            HttpStatusCode.TooManyRequests);

        await using var provider = Build(handler, Configuration(Telegram()));

        var result = await provider.GetRequiredService<ITelegramNotificationClient>()
            .SendAsync(Message());

        Assert.Equal(NotificationFailureCategory.RateLimited, result.FailureCategory);
        Assert.Equal(429, result.HttpStatus);
        Assert.False(result.Retryable);
        Assert.Single(handler.Requests);
    }

    [Theory]
    [InlineData(HttpStatusCode.BadRequest,
        """{"ok":false,"error_code":400,"description":"Bad Request: group chat was upgraded to a supergroup chat","parameters":{"migrate_to_chat_id":-1001234567890}}""")]
    [InlineData(HttpStatusCode.Unauthorized, """{"ok":false,"error_code":401,"description":"Unauthorized"}""")]
    [InlineData(HttpStatusCode.Forbidden,
        """{"ok":false,"error_code":403,"description":"Forbidden: CLEANARR-DESCRIPTION-r2d"}""")]
    public async Task Telegram_ClientErrorsAreRejectedAndSendNothingMore(HttpStatusCode status, string json)
    {
        var handler = SnapshotHttpMessageHandler.Returning(json, status);
        await using var provider = Build(handler, Configuration(Telegram()));

        var result = await provider.GetRequiredService<ITelegramNotificationClient>()
            .SendAsync(Message());

        Assert.Equal(NotificationFailureCategory.Rejected, result.FailureCategory);
        Assert.Equal((int)status, result.HttpStatus);
        Assert.False(result.Retryable);
        Assert.Single(handler.Requests);
        Assert.DoesNotContain("CLEANARR-DESCRIPTION", result.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("1001234567890", result.ToString(), StringComparison.Ordinal);
    }

    // ---- Webhook request shape ----

    [Fact]
    public async Task Webhook_PostsTheVersionedBodyToTheUrlExactlyAsConfigured()
    {
        var handler = SnapshotHttpMessageHandler.Returning(HttpStatusCode.NoContent);
        await using var provider = Build(handler, Configuration(webhook: Webhook()));

        var result = await provider.GetRequiredService<IWebhookNotificationClient>()
            .SendAsync(Message(latched: true));

        Assert.True(result.Sent);
        Assert.Equal(204, result.HttpStatus);

        var request = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal(WebhookUrl, request.Uri.AbsoluteUri);
        Assert.Equal(AuthorizationHeader, request.Header("Authorization"));
        Assert.StartsWith("application/json", request.Header("Content-Type"), StringComparison.Ordinal);

        var body = JsonNode.Parse(request.Body!)!.AsObject();

        Assert.Equal(["schema", "eventType", "latched", "text"], body.Select(static pair => pair.Key).Take(4));
        Assert.Equal("cleanarr.notification.v1", body["schema"]!.GetValue<string>());
        Assert.Equal("RunDeleted", body["eventType"]!.GetValue<string>());
        Assert.True(body["latched"]!.GetValue<bool>());
        Assert.Equal(NotificationTextFormatter.Format(Message(latched: true)), body["text"]!.GetValue<string>());
        Assert.Equal("6f1f8a52-3f7e-4d4a-9a55-0d1c8f0e2b11", body["sendId"]!.GetValue<string>());
        Assert.Equal("RunDeleted", body["kind"]!.GetValue<string>());

        var run = body["runs"]![0]!.AsObject();
        Assert.Equal("Movies", run["library"]!.GetValue<string>());
        Assert.Equal("Execute", run["mode"]!.GetValue<string>());
        Assert.Equal("Stopped", run["status"]!.GetValue<string>());
        Assert.Equal("DeleteFailed", run["stopReason"]!.GetValue<string>());
        Assert.Equal(2, run["counts"]!["deleted"]!.GetValue<int>());
        Assert.False(run.ContainsKey("titles"));
        AssertNoSecret(request.Body!);
    }

    [Fact]
    public async Task Webhook_KeepsAReverseProxyPrefixAndAppendsNothing()
    {
        const string url = "http://receiver.home.example:8123/prefix/api/webhook/abc";
        var handler = SnapshotHttpMessageHandler.Returning(HttpStatusCode.OK);
        await using var provider = Build(handler, Configuration(webhook: Webhook(url, null)));

        await provider.GetRequiredService<IWebhookNotificationClient>()
            .SendAsync(Message());

        var request = Assert.Single(handler.Requests);
        Assert.Equal(url, request.Uri.AbsoluteUri);
        Assert.False(request.Headers.ContainsKey("Authorization"));
    }

    // ---- Shared status mapping ----

    public static TheoryData<string, HttpStatusCode, NotificationFailureCategory> FailureStatuses()
    {
        var data = new TheoryData<string, HttpStatusCode, NotificationFailureCategory>();

        foreach (var channel in new[] { "telegram", "webhook" })
        {
            data.Add(channel, HttpStatusCode.BadRequest, NotificationFailureCategory.Rejected);
            data.Add(channel, HttpStatusCode.NotFound, NotificationFailureCategory.Rejected);
            data.Add(channel, HttpStatusCode.TooManyRequests, NotificationFailureCategory.RateLimited);
            data.Add(channel, HttpStatusCode.InternalServerError, NotificationFailureCategory.ServerError);
            data.Add(channel, HttpStatusCode.ServiceUnavailable, NotificationFailureCategory.ServerError);
            data.Add(channel, HttpStatusCode.Found, NotificationFailureCategory.Redirected);
            data.Add(channel, HttpStatusCode.NotModified, NotificationFailureCategory.Redirected);
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(FailureStatuses))]
    public async Task AnHttpAnswerOtherThan2xxIsFinalAndSentOnce(
        string channel,
        HttpStatusCode status,
        NotificationFailureCategory category)
    {
        var handler = SnapshotHttpMessageHandler.Returning(status);
        await using var provider = Build(handler, Configuration(Telegram(), Webhook()));

        var result = await Send(provider, channel);

        Assert.False(result.Sent);
        Assert.Equal(category, result.FailureCategory);
        Assert.Equal((int)status, result.HttpStatus);
        Assert.False(result.Retryable);
        Assert.Single(handler.Requests);
        AssertNoSecret(result);
    }

    public static TheoryData<string, HttpRequestError, NotificationFailureCategory, bool> TransportFailures()
    {
        var data = new TheoryData<string, HttpRequestError, NotificationFailureCategory, bool>();

        foreach (var channel in new[] { "telegram", "webhook" })
        {
            data.Add(channel, HttpRequestError.NameResolutionError, NotificationFailureCategory.Unreachable, true);
            data.Add(channel, HttpRequestError.ConnectionError, NotificationFailureCategory.Unreachable, true);
            data.Add(channel, HttpRequestError.SecureConnectionError, NotificationFailureCategory.Tls, true);
            data.Add(channel, HttpRequestError.ResponseEnded, NotificationFailureCategory.Unknown, false);
            data.Add(channel, HttpRequestError.InvalidResponse, NotificationFailureCategory.Unknown, false);
            data.Add(channel, HttpRequestError.Unknown, NotificationFailureCategory.Unknown, false);
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(TransportFailures))]
    public async Task OnlyAFailureBeforeTheRequestWasWrittenIsRetryable(
        string channel,
        HttpRequestError error,
        NotificationFailureCategory category,
        bool retryable)
    {
        // The message carries every secret, as the .NET connect failure carries the host and port.
        var handler = SnapshotHttpMessageHandler.Throwing(new(error, string.Join(' ', Secrets)));
        await using var provider = Build(handler, Configuration(Telegram(), Webhook()));

        var result = await Send(provider, channel);

        Assert.Equal(category, result.FailureCategory);
        Assert.Equal(retryable, result.Retryable);
        Assert.Null(result.HttpStatus);
        Assert.Equal(nameof(HttpRequestException), result.ExceptionType);
        Assert.Single(handler.Requests);
        AssertNoSecret(result);
    }

    [Theory]
    [InlineData("telegram")]
    [InlineData("webhook")]
    public async Task AnAuthenticationFailureIsTls(string channel)
    {
        var handler = SnapshotHttpMessageHandler.Throwing(new("handshake", new AuthenticationException(BotToken)));
        await using var provider = Build(handler, Configuration(Telegram(), Webhook()));

        var result = await Send(provider, channel);

        Assert.Equal(NotificationFailureCategory.Tls, result.FailureCategory);
        Assert.True(result.Retryable);
        AssertNoSecret(result);
    }

    [Theory]
    [InlineData("telegram")]
    [InlineData("webhook")]
    public async Task ATimeoutIsUnknownAndFinal(string channel)
    {
        var handler = SnapshotHttpMessageHandler.WaitingForCancellation();
        await using var provider = Build(handler, Configuration(Telegram(), Webhook(), TimeSpan.FromSeconds(1)));

        var result = await Send(provider, channel);

        Assert.Equal(NotificationFailureCategory.Unknown, result.FailureCategory);
        Assert.False(result.Retryable);
        Assert.Single(handler.Requests);
    }

    [Theory]
    [InlineData("telegram")]
    [InlineData("webhook")]
    public async Task AnAnswerToAnotherRequestIsRedirected(string channel)
    {
        // A handler that follows redirects would answer with the final request, not the one sent.
        var handler = new SnapshotHttpMessageHandler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(TelegramOk),
            RequestMessage = new(HttpMethod.Get, "https://elsewhere.example/redirect-target"),
        }));

        await using var provider = Build(handler, Configuration(Telegram(), Webhook()));

        var result = await Send(provider, channel);

        Assert.Equal(NotificationFailureCategory.Redirected, result.FailureCategory);
        Assert.False(result.Retryable);
        Assert.DoesNotContain("elsewhere", result.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void UnconfiguredChannelsRegisterNoClient()
    {
        using var provider = Build(SnapshotHttpMessageHandler.Returning(HttpStatusCode.OK), Configuration());

        Assert.Null(provider.GetService<ITelegramNotificationClient>());
        Assert.Null(provider.GetService<IWebhookNotificationClient>());
        Assert.NotNull(provider.GetService<NotificationConfiguration>());
    }

    // ---- Secrets ----

    [Fact]
    public async Task NoLogLineCarriesASecretWithHttpClientLoggingAtItsMostVerbose()
    {
        var logs = new CapturingLoggerProvider();
        var handler = SnapshotHttpMessageHandler.Returning(TelegramOk);

        await using (var provider = Build(handler, Configuration(Telegram(), Webhook()), logs))
        {
            await provider.GetRequiredService<ITelegramNotificationClient>()
                .SendAsync(Message());

            await provider.GetRequiredService<IWebhookNotificationClient>()
                .SendAsync(Message());
        }

        var failing = SnapshotHttpMessageHandler.Throwing(new(HttpRequestError.ConnectionError, string.Join(' ', Secrets)));

        await using (var provider = Build(failing, Configuration(Telegram(), Webhook()), logs))
        {
            await provider.GetRequiredService<ITelegramNotificationClient>()
                .SendAsync(Message());

            await provider.GetRequiredService<IWebhookNotificationClient>()
                .SendAsync(Message());
        }

        // Control: an ordinary client registered the same way does log its request URI, so the capture works.
        var services = new ServiceCollection();
        services.AddLogging(logging => logging.SetMinimumLevel(LogLevel.Trace).AddProvider(logs));
        services.AddHttpClient("control").ConfigurePrimaryHttpMessageHandler(() => SnapshotHttpMessageHandler.Returning("{}"));

        await using (var control = services.BuildServiceProvider(true))
        {
            using var client = control.GetRequiredService<IHttpClientFactory>()
                .CreateClient("control");

            using var _ = await client.GetAsync("https://control.example/control-marker");
        }

        Assert.Contains(logs.Lines, line => line.Contains("control-marker", StringComparison.Ordinal));

        AssertNoSecret(string.Join('\n', logs.Lines));
    }

    [Fact]
    public void TheOptionsAndPinnedTypesPrintNoValue()
    {
        var printed = string.Join('\n',
            Telegram().ToString(),
            Webhook().ToString(),
            Configuration(Telegram(), Webhook()).ToString(),
            new TelegramNotificationOptions
            {
                BotToken = BotToken,
                ChatId = ChatIdText,
            }.ToString(),
            new WebhookNotificationOptions
            {
                Url = WebhookUrl,
                AuthorizationHeader = AuthorizationHeader,
            }.ToString(),
            new NotificationOptions
            {
                LinkBaseUrl = "https://" + WebhookHost + "/",
            }.ToString());

        AssertNoSecret(printed);
    }

    [Fact]
    public void ThePinnedTypesRefuseAnInvalidValueWithoutNamingIt()
    {
        var exceptions = new Exception[]
        {
            Assert.Throws<ArgumentException>(() => new TelegramNotificationChannel(BotToken + "/x", ChatId)),
            Assert.Throws<ArgumentException>(() => new TelegramNotificationChannel(BotToken, 0)),
            Assert.Throws<ArgumentException>(() => new WebhookNotificationChannel(new(WebhookUrl + "#f"), null)),
            Assert.Throws<ArgumentException>(() =>
                new WebhookNotificationChannel(new(WebhookUrl), AuthorizationHeader + "\r\nX: y")),
        };

        foreach (var exception in exceptions)
            AssertNoSecret(exception.ToString());
    }

    private static Task<NotificationSendResult> Send(ServiceProvider provider, string channel) =>
        channel == "telegram"
            ? provider.GetRequiredService<ITelegramNotificationClient>()
                .SendAsync(Message())
            : provider.GetRequiredService<IWebhookNotificationClient>()
                .SendAsync(Message());

    private static NotificationMessage Digest(params NotificationKind[] kinds) =>
        new()
        {
            SendId = Guid.NewGuid(),
            Kind = NotificationKind.Digest,
            SentUtc = new(2026, 12, 6, 14, 0, 0, TimeSpan.Zero),
            Digest = kinds
                .Select(kind => new DigestLine
                {
                    Kind = kind,
                    Count = 2,
                    EarliestUtc = new(2026, 12, 6, 13, 0, 0, TimeSpan.Zero),
                })
                .ToList(),
        };
}
