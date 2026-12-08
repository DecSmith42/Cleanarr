using System.Net.Sockets;

namespace Cleanarr.Integrations.Tests;

/// <summary>
///     Runs each client through its real registration and handler against a loopback server that answers every request
///     with a redirect to another path on itself. A handler that followed it would send the request, and the credential
///     it carries, to that path, where the server answers 200 with an empty JSON object.
/// </summary>
public sealed class RedirectTests
{
    private const string Secret = "redirect-test-secret";

    public static TheoryData<string, HttpStatusCode> Reads()
    {
        var data = new TheoryData<string, HttpStatusCode>();

        foreach (var client in new[]
                 {
                     "radarr", "radarr-mediamanagement", "sonarr", "sonarr-mediamanagement", "plex", "plex-sections",
                     "plex-episodes", "plex-metadata", "tautulli",
                     "tautulli-users", "tmdb", "seerr", "seerr-users",
                 })
        foreach (var status in RedirectStatuses)
            data.Add(client, status);

        return data;
    }

    public static TheoryData<string, HttpStatusCode> Deletes()
    {
        var data = new TheoryData<string, HttpStatusCode>();

        foreach (var delete in new[] { "radarr-movie", "sonarr-series", "sonarr-episode-file", "seerr-media" })
        foreach (var status in RedirectStatuses)
            data.Add(delete, status);

        return data;
    }

    private static HttpStatusCode[] RedirectStatuses =>
    [
        HttpStatusCode.MovedPermanently,
        HttpStatusCode.Found,
        HttpStatusCode.SeeOther,
        HttpStatusCode.TemporaryRedirect,
        HttpStatusCode.PermanentRedirect,
    ];

    [Theory]
    [MemberData(nameof(Reads))]
    public async Task ARedirectedReadFailsAndTheTargetIsNeverRequested(string client, HttpStatusCode status)
    {
        await using var server = new LoopbackRedirectServer(status);
        await using var provider = Register(client.Split('-')[0], server.BaseUri);

        var exception = await Assert.ThrowsAsync<HttpRequestException>(() => Read(client, provider));

        Assert.Equal(status, exception.StatusCode);
        AssertNothingLeaked(exception, server);
        Assert.DoesNotContain(server.RequestLines, static line => line.Contains("redirect-target", StringComparison.Ordinal));
        Assert.Single(server.RequestLines);
    }

    [Theory]
    [MemberData(nameof(Deletes))]
    public async Task ARedirectedDeleteHasAnUnknownOutcomeAndIsSentOnce(string delete, HttpStatusCode status)
    {
        await using var server = new LoopbackRedirectServer(status);

        await using var provider = Register(delete.Split('-')[0], server.BaseUri);

        // Never success, never NotFound, and never a plain error status: the outcome is unknown.
        var exception = await Assert.ThrowsAsync<InvalidDataException>(() => Delete(delete, provider));

        AssertNothingLeaked(exception, server);
        var request = Assert.Single(server.RequestLines);
        Assert.StartsWith(delete.StartsWith("seerr", StringComparison.Ordinal)
                ? "DELETE /base/api/v1/media/"
                : "DELETE /base/api/v3/",
            request,
            StringComparison.Ordinal);
    }

    public static TheoryData<string, HttpStatusCode> NotificationSends()
    {
        var data = new TheoryData<string, HttpStatusCode>();

        foreach (var channel in new[] { "telegram", "webhook" })
        foreach (var status in RedirectStatuses)
            data.Add(channel, status);

        return data;
    }

    [Theory]
    [MemberData(nameof(NotificationSends))]
    public async Task ARedirectedNotificationIsRedirectedAndSentOnce(string channel, HttpStatusCode status)
    {
        await using var server = new LoopbackRedirectServer(status);

        var configuration = new NotificationConfiguration(
            new("987654321:" + Secret.Replace('-', '_'), -100123),
            new(new(server.BaseUri, "hook?key=" + Secret), "Bearer " + Secret),
            NotificationConfigurationRules.DefaultTimeout,
            null,
            false);

        await using var provider = NotificationTestValues.BuildReal(configuration, server.BaseUri);

        var result = channel == "telegram"
            ? await provider.GetRequiredService<ITelegramNotificationClient>()
                .SendAsync(NotificationTestValues.Message())
            : await provider.GetRequiredService<IWebhookNotificationClient>()
                .SendAsync(NotificationTestValues.Message());

        Assert.False(result.Sent);
        Assert.Equal(NotificationFailureCategory.Redirected, result.FailureCategory);
        Assert.Equal((int)status, result.HttpStatus);
        Assert.False(result.Retryable);

        var text = result.ToString();
        Assert.DoesNotContain("redirect-target", text, StringComparison.Ordinal);
        Assert.DoesNotContain("redirect_test_secret", text, StringComparison.Ordinal);
        Assert.DoesNotContain(Secret, text, StringComparison.Ordinal);
        Assert.DoesNotContain(server.BaseUri.Authority, text, StringComparison.Ordinal);

        var request = Assert.Single(server.RequestLines);
        Assert.StartsWith(channel == "telegram" ? "POST /base/bot987654321:" : "POST /base/hook?key=", request,
            StringComparison.Ordinal);
    }

    private static void AssertNothingLeaked(Exception exception, LoopbackRedirectServer server)
    {
        var text = exception.ToString();

        Assert.DoesNotContain("redirect-target", text, StringComparison.Ordinal);
        Assert.DoesNotContain(server.BaseUri.Authority, text, StringComparison.Ordinal);
        Assert.DoesNotContain(Secret, text, StringComparison.Ordinal);
    }

    private static Task Read(string client, ServiceProvider provider) =>
        client switch
        {
            "radarr" => provider.GetRequiredService<IRadarrClient>()
                .GetMoviesAsync(),
            "radarr-mediamanagement" => provider.GetRequiredService<IRadarrClient>()
                .GetMediaManagementSettingsAsync(),
            "sonarr" => provider.GetRequiredService<ISonarrClient>()
                .GetSeriesAsync(),
            "sonarr-mediamanagement" => provider.GetRequiredService<ISonarrClient>()
                .GetMediaManagementSettingsAsync(),
            "plex" => provider.GetRequiredService<IPlexClient>()
                .GetIdentityAsync(),
            "plex-sections" => provider.GetRequiredService<IPlexClient>()
                .GetShowSectionKeysAsync(),
            "plex-episodes" => provider.GetRequiredService<IPlexClient>()
                .FindEpisodesByGuidAsync("2", "plex://episode/5d9c0000000000000000aa01"),
            "plex-metadata" => provider.GetRequiredService<IPlexClient>()
                .GetShowGuidsAsync(777),
            "tautulli" => provider.GetRequiredService<ITautulliClient>()
                .GetTautulliInfoAsync(),
            "tautulli-users" => provider.GetRequiredService<ITautulliClient>()
                .GetUsersAsync(),
            "tmdb" => provider.GetRequiredService<ITmdbClient>()
                .GetMovieDetailsAsync(603),
            "seerr" => provider.GetRequiredService<ISeerrClient>()
                .GetStatusAsync(),
            "seerr-users" => provider.GetRequiredService<ISeerrClient>()
                .GetUsersAsync(),
            _ => throw new ArgumentOutOfRangeException(nameof(client), client, null),
        };

    private static Task Delete(string delete, ServiceProvider provider) =>
        delete switch
        {
            "radarr-movie" => provider.GetRequiredService<IRadarrClient>()
                .DeleteMovieAsync(42),
            "sonarr-series" => provider.GetRequiredService<ISonarrClient>()
                .DeleteSeriesAsync(7),
            "sonarr-episode-file" => provider.GetRequiredService<ISonarrClient>()
                .DeleteEpisodeFileAsync(7001),
            "seerr-media" => provider.GetRequiredService<ISeerrClient>()
                .DeleteMediaRecordAsync(17),
            _ => throw new ArgumentOutOfRangeException(nameof(delete), delete, null),
        };

    private static ServiceProvider Register(string client, Uri baseUri)
    {
        var services = new ServiceCollection();
        var baseUrl = baseUri.AbsoluteUri;

        switch (client)
        {
            case "radarr":
                services.AddRadarrClient(options =>
                {
                    options.BaseUrl = baseUrl;
                    options.ApiKey = Secret;
                });

                break;
            case "sonarr":
                services.AddSonarrClient(options =>
                {
                    options.BaseUrl = baseUrl;
                    options.ApiKey = Secret;
                });

                break;
            case "plex":
                services.AddPlexClient(options =>
                {
                    options.BaseUrl = baseUrl;
                    options.Token = Secret;
                    options.ClientIdentifier = "cleanarr-tests";
                    options.Product = "Cleanarr Tests";
                    options.Version = "1.0.0";
                });

                break;
            case "tautulli":
                services.AddTautulliClient(options =>
                {
                    options.BaseUrl = baseUrl;
                    options.ApiKey = Secret;
                });

                break;
            case "tmdb":
                services.AddTmdbClient(options =>
                {
                    options.BaseUrl = baseUrl;
                    options.ApiKey = Secret;
                });

                break;
            case "seerr":
                services.AddSeerrClient(options =>
                {
                    options.BaseUrl = baseUrl;
                    options.ApiKey = Secret;
                });

                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(client), client, null);
        }

        return services.BuildServiceProvider(true);
    }

    /// <summary>
    ///     A minimal HTTP/1.1 server on a loopback port. Every request except one for <c>/redirect-target</c> gets the
    ///     configured redirect to <c>/redirect-target</c> on the same origin, which answers <c>200 {}</c>. It reads request
    ///     headers only, so it serves requests without a body.
    /// </summary>
    private sealed class LoopbackRedirectServer : IAsyncDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly Task _loop;
        private readonly List<string> _requestLines = [];
        private readonly HttpStatusCode _status;
        private readonly CancellationTokenSource _stop = new();

        public LoopbackRedirectServer(HttpStatusCode status)
        {
            _status = status;
            _listener.Start();

            var port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            BaseUri = new($"http://127.0.0.1:{port}/base/");
            _loop = AcceptAsync();
        }

        public Uri BaseUri { get; }

        public IReadOnlyList<string> RequestLines
        {
            get
            {
                lock (_requestLines)
                {
                    return _requestLines.ToArray();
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

                // One connection at a time is enough: every response closes its connection.
                await ServeAsync(connection);
            }
        }

        private async Task ServeAsync(TcpClient connection)
        {
            using var _ = connection;

            try
            {
                var stream = connection.GetStream();
                // Reads the whole request, a POST body included, so closing never resets a connection with unread data.
                var head = await LoopbackHttp.ReadRequestAsync(stream, _stop.Token);

                if (head is null)
                    return;

                var requestLine = head.Split("\r\n", 2)[0];

                lock (_requestLines)
                {
                    _requestLines.Add(requestLine);
                }

                var response = requestLine.Contains(" /redirect-target", StringComparison.Ordinal)
                    ? "HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nContent-Length: 2\r\nConnection: close\r\n\r\n{}"
                    : $"HTTP/1.1 {(int)_status} Redirect\r\nLocation: {new Uri(BaseUri, "/redirect-target")}\r\n" +
                      "Content-Length: 0\r\nConnection: close\r\n\r\n";

                var bytes = Encoding.ASCII.GetBytes(response);
                await stream.WriteAsync(bytes, _stop.Token);
                await stream.FlushAsync(_stop.Token);
            }
            catch (Exception exception) when (exception is IOException or SocketException
                                                  or OperationCanceledException)
            {
            }
        }
    }
}
