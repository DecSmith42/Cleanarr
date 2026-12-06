using System.Globalization;
using System.Net.Sockets;
using static Cleanarr.Integrations.Tests.NotificationTestValues;

namespace Cleanarr.Integrations.Tests;

/// <summary>
///     Design 10 section 6.4 on real sockets, through the real registration and handler: a send is retryable only
///     when no request byte left Cleanarr, and a request the receiver may have read is final and sent once.
/// </summary>
public sealed class NotificationTransportTests
{
    [Theory]
    [InlineData("telegram")]
    [InlineData("webhook")]
    public async Task AClosedPortIsUnreachableAndRetryable(string channel)
    {
        var port = ClosedPort();
        var baseUri = new Uri($"http://127.0.0.1:{port}/base/");

        await using var provider = BuildReal(Configuration(Telegram(), Webhook($"http://127.0.0.1:{port}/hook/{WebhookPath}", null)),
            baseUri);

        var result = await Send(provider, channel);

        Assert.Equal(NotificationFailureCategory.Unreachable, result.FailureCategory);
        Assert.True(result.Retryable);
        AssertNoSecret(result);
    }

    [Fact]
    public async Task AHostThatDoesNotResolveIsUnreachableAndRetryable()
    {
        // The .invalid top-level domain never resolves (RFC 6761).
        await using var provider = BuildReal(Configuration(webhook: Webhook($"https://cleanarr-hook.invalid/{WebhookPath}", null)));

        var result = await provider.GetRequiredService<IWebhookNotificationClient>()
            .SendAsync(Message());

        Assert.Equal(NotificationFailureCategory.Unreachable, result.FailureCategory);
        Assert.True(result.Retryable);
    }

    [Theory]
    [InlineData("telegram")]
    [InlineData("webhook")]
    public async Task AFailedTlsHandshakeIsTlsAndRetryable(string channel)
    {
        // The server answers the ClientHello with plain text, so the handshake fails before any request byte is sent.
        await using var server = new LoopbackServer(static async (stream, _) =>
        {
            await stream.WriteAsync("HTTP/1.1 400 Bad Request\r\nConnection: close\r\n\r\n"u8.ToArray());
        }, readRequest: false);

        await using var provider = BuildReal(
            Configuration(Telegram(), Webhook($"https://127.0.0.1:{server.Port}/hook/{WebhookPath}", null)),
            new($"https://127.0.0.1:{server.Port}/base/"));

        var result = await Send(provider, channel);

        Assert.Equal(NotificationFailureCategory.Tls, result.FailureCategory);
        Assert.True(result.Retryable);
        AssertNoSecret(result);
    }

    [Theory]
    [InlineData("telegram")]
    [InlineData("webhook")]
    public async Task AConnectionClosedAfterTheRequestWasReadIsUnknownFinalAndSentOnce(string channel)
    {
        await using var server = new LoopbackServer(static (_, _) => Task.CompletedTask);

        await using var provider = BuildReal(
            Configuration(Telegram(), Webhook($"http://127.0.0.1:{server.Port}/hook/{WebhookPath}", null)),
            new($"http://127.0.0.1:{server.Port}/base/"));

        var result = await Send(provider, channel);

        Assert.Equal(NotificationFailureCategory.Unknown, result.FailureCategory);
        Assert.False(result.Retryable);
        Assert.Single(server.Requests);
        AssertNoSecret(result);
    }

    [Fact]
    public async Task TheTelegramRequestLineCarriesTheTokenInThePathOnly()
    {
        await using var server = new LoopbackServer(static async (stream, _) =>
        {
            await stream.WriteAsync(Encoding.ASCII.GetBytes(
                "HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nContent-Length: 11\r\nConnection: close\r\n\r\n{\"ok\":true}"));
        });

        await using var provider = BuildReal(Configuration(Telegram()), new($"http://127.0.0.1:{server.Port}/base/"));

        var result = await provider.GetRequiredService<ITelegramNotificationClient>()
            .SendAsync(Message());

        Assert.True(result.Sent);

        var request = Assert.Single(server.Requests);
        Assert.StartsWith($"POST /base/bot{BotToken}/sendMessage HTTP/1.1\r\n", request, StringComparison.Ordinal);
        Assert.Equal(1, CountOccurrences(request, BotTokenSecretPart));
    }

    private static int CountOccurrences(string text, string value)
    {
        var count = 0;

        for (var index = text.IndexOf(value, StringComparison.Ordinal);
             index >= 0;
             index = text.IndexOf(value, index + value.Length, StringComparison.Ordinal))
            count++;

        return count;
    }

    private static Task<NotificationSendResult> Send(ServiceProvider provider, string channel) =>
        channel == "telegram"
            ? provider.GetRequiredService<ITelegramNotificationClient>()
                .SendAsync(Message())
            : provider.GetRequiredService<IWebhookNotificationClient>()
                .SendAsync(Message());

    private static int ClosedPort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();

        return port;
    }

    /// <summary>
    ///     A loopback TCP server that reads each request in full (headers and a <c>Content-Length</c> body), records it,
    ///     then runs <c>respond</c> and closes the connection.
    /// </summary>
    private sealed class LoopbackServer : IAsyncDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly Task _loop;
        private readonly List<string> _requests = [];
        private readonly bool _readRequest;
        private readonly Func<NetworkStream, string, Task> _respond;
        private readonly CancellationTokenSource _stop = new();

        public LoopbackServer(Func<NetworkStream, string, Task> respond, bool readRequest = true)
        {
            _respond = respond;
            _readRequest = readRequest;
            _listener.Start();
            Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            _loop = AcceptAsync();
        }

        public int Port { get; }

        public IReadOnlyList<string> Requests
        {
            get
            {
                lock (_requests)
                {
                    return _requests.ToArray();
                }
            }
        }

        public async ValueTask DisposeAsync()
        {
            await _stop.CancelAsync();
            _listener.Stop();

            try
            {
                await _loop;
            }
            catch (OperationCanceledException)
            {
            }

            _stop.Dispose();
        }

        private async Task AcceptAsync()
        {
            while (!_stop.IsCancellationRequested)
            {
                TcpClient connection;

                try
                {
                    connection = await _listener.AcceptTcpClientAsync(_stop.Token);
                }
                catch (Exception exception) when (exception is OperationCanceledException or SocketException
                                                      or ObjectDisposedException)
                {
                    return;
                }

                using (connection)
                {
                    try
                    {
                        var stream = connection.GetStream();
                        var request = _readRequest
                            ? await LoopbackHttp.ReadRequestAsync(stream, _stop.Token)
                            : null;

                        if (request is not null && request.StartsWith("POST ", StringComparison.Ordinal))
                            lock (_requests)
                            {
                                _requests.Add(request);
                            }

                        await _respond(stream, request ?? string.Empty);
                        await stream.FlushAsync(_stop.Token);
                    }
                    catch (Exception exception) when (exception is IOException or SocketException
                                                          or OperationCanceledException)
                    {
                    }
                }
            }
        }
    }
}

/// <summary>Reads one HTTP/1.1 request from a stream: the head, then a <c>Content-Length</c> body if there is one.</summary>
internal static class LoopbackHttp
{
    public static async Task<string?> ReadRequestAsync(NetworkStream stream, CancellationToken cancellationToken)
    {
        var buffer = new byte[256 * 1024];
        var length = 0;
        var headEnd = -1;

        while (length < buffer.Length)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(length), cancellationToken);

            if (read == 0)
                return length == 0
                    ? null
                    : Encoding.ASCII.GetString(buffer, 0, length);

            length += read;

            if (headEnd < 0)
            {
                var text = Encoding.ASCII.GetString(buffer, 0, length);
                var index = text.IndexOf("\r\n\r\n", StringComparison.Ordinal);

                if (index < 0)
                    continue;

                headEnd = index + 4;
            }

            var head = Encoding.ASCII.GetString(buffer, 0, headEnd);
            var contentLength = 0;

            foreach (var line in head.Split("\r\n"))
                if (line.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase) &&
                    int.TryParse(line["Content-Length:".Length..].Trim(), NumberStyles.None, CultureInfo.InvariantCulture,
                        out var parsed))
                    contentLength = parsed;

            if (length >= headEnd + contentLength)
                return Encoding.UTF8.GetString(buffer, 0, headEnd + contentLength);
        }

        return Encoding.UTF8.GetString(buffer, 0, length);
    }
}
