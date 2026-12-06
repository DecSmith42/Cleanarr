using System.Net.WebSockets;
using Cleanarr.Authentication;

namespace Cleanarr.E2EHost.Tests;

/// <summary>
///     The trusted-proxy path through the real pipeline. The test client connects from <c>127.0.0.1</c>, so a host with
///     <c>TrustedProxies = 127.0.0.1</c> stands for a TLS proxy on the same machine, and any other host for an untrusted
///     client sending forged headers.
/// </summary>
public sealed partial class AuthenticationHostTests
{
    private const string TrustedLoopback = "127.0.0.1";

    [Theory]
    [InlineData(null)]
    [InlineData("192.0.2.20")]
    public async Task ForwardedProto_FromUntrustedPeer_IsIgnored(string? trustedProxies)
    {
        await using var host = await StartProxyHostAsync(trustedProxies);
        using var client = new TestClient(host);
        client.Http.DefaultRequestHeaders.Add("X-Forwarded-Proto", "https");

        using var form = await client.Http.GetAsync("/login");

        Assert.DoesNotContain("secure", Attributes(AntiforgeryCookie(form)));

        using var response = await client.PostLoginAsync(host.AdminUsername, host.AdminPassword);

        Assert.Equal("/", Location(response));
        Assert.DoesNotContain("secure", Attributes(SessionCookie(response)));
    }

    [Fact]
    public async Task ForwardedProto_FromTrustedPeer_SetsSecureCookies()
    {
        await using var host = await StartProxyHostAsync(TrustedLoopback);
        using var client = new TestClient(host, forwardedHttps: true);

        using var form = await client.Http.GetAsync("/login");

        // The antiforgery cookie follows the session cookie's policy.
        Assert.Contains("secure", Attributes(AntiforgeryCookie(form)));

        using var response = await client.PostLoginAsync(host.AdminUsername, host.AdminPassword);

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal("/", Location(response));

        var attributes = Attributes(SessionCookie(response));

        Assert.Contains("secure", attributes);
        Assert.Contains("httponly", attributes);
        Assert.Contains("samesite=strict", attributes);

        using var page = await client.Http.GetAsync("/status");

        Assert.Equal(HttpStatusCode.OK, page.StatusCode);
    }

    [Fact]
    public async Task ForwardedProto_AnonymousRedirect_StaysRelative()
    {
        await using var host = await StartProxyHostAsync(TrustedLoopback);
        using var client = new TestClient(host, forwardedHttps: true);

        using var response = await client.Http.GetAsync("/status");

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal("/login?returnUrl=%2Fstatus", Location(response));
    }

    [Fact]
    public async Task ForwardedProto_SignedInLogin_RedirectIsRelative()
    {
        await using var host = await StartProxyHostAsync(TrustedLoopback);
        using var client = await TestClient.SignedInAsync(host, forwardedHttps: true);

        using var root = await client.Http.GetAsync("/login");
        using var deletions = await client.Http.GetAsync("/login?returnUrl=%2Fdeletions");

        Assert.Equal("/", Location(root));
        Assert.Equal("/deletions", Location(deletions));
    }

    [Theory]
    [InlineData(null)]
    [InlineData(TrustedLoopback)]
    public async Task Login_RateLimit_IgnoresForwardedFor(string? trustedProxies)
    {
        await using var host = await StartProxyHostAsync(trustedProxies);
        using var client = new TestClient(host);
        var token = await client.GetFormTokenAsync("/login");

        for (var attempt = 0; attempt < LoginRateLimiter.PerAddressPermits; attempt++)
        {
            using var admitted = await PostLoginWithForwardedForAsync(client, token, "wrong-password-12345", attempt);

            Assert.StartsWith("/login?error=invalid", Location(admitted));
        }

        // A new forwarded address each time never earned a new throttle bucket.
        using var throttled = await PostLoginWithForwardedForAsync(client, token, host.AdminPassword, 99);

        Assert.Equal("/login?error=throttled", Location(throttled));

        async Task<HttpResponseMessage> PostLoginWithForwardedForAsync(
            TestClient sender,
            string antiforgery,
            string password,
            int address)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, "/account/login");
            request.Headers.Add("X-Forwarded-For", $"203.0.113.{address + 1}");
            request.Headers.Add("X-Forwarded-Proto", "https");

            request.Content = new FormUrlEncodedContent([
                KeyValuePair.Create("__RequestVerificationToken", antiforgery),
                KeyValuePair.Create("username", host.AdminUsername),
                KeyValuePair.Create("password", password),
            ]);

            return await sender.Http.SendAsync(request);
        }
    }

    [Fact]
    public async Task ForwardedHost_DoesNotBypassHostFilter()
    {
        await using var host = await StartProxyHostAsync(TrustedLoopback);
        using var client = new TestClient(host, forwardedHttps: true);

        using var request = new HttpRequestMessage(HttpMethod.Get, "/login");
        request.Headers.Host = "evil.example";
        request.Headers.Add("X-Forwarded-Host", host.BaseAddress.Authority);
        using var rejected = await client.Http.SendAsync(request);

        Assert.Equal(HttpStatusCode.BadRequest, rejected.StatusCode);
    }

    [Fact]
    public async Task ForwardedHost_DoesNotSatisfyOriginGuard()
    {
        await using var host = await StartProxyHostAsync(TrustedLoopback);
        using var client = await TestClient.SignedInAsync(host, forwardedHttps: true);

        var status = await ConnectHubAsync(host,
            client.Cookies,
            await client.NegotiateAsync(),
            "http://evil.example",
            options => ForwardedSocket(options, client, ("X-Forwarded-Host", "evil.example")));

        Assert.Equal(HttpStatusCode.Forbidden, status);
    }

    [Fact]
    public async Task SameOriginWebSocket_ThroughTrustedProxy_IsNotRejected()
    {
        await using var host = await StartProxyHostAsync(TrustedLoopback);
        using var client = await TestClient.SignedInAsync(host, forwardedHttps: true);

        var status = await ConnectHubAsync(host,
            client.Cookies,
            await client.NegotiateAsync(),
            Origin(host),
            options => ForwardedSocket(options, client));

        Assert.Equal(HttpStatusCode.SwitchingProtocols, status);
    }

    [Fact]
    public async Task Logout_ThroughTrustedProxy_RevokesAndClearsSecureCookie()
    {
        await using var host = await StartProxyHostAsync(TrustedLoopback);
        using var client = await TestClient.SignedInAsync(host, forwardedHttps: true);

        var signedInCookies = client.ForwardedCookies!.CookieHeader;

        using var response = await client.PostFormAsync("/account/logout",
            ("__RequestVerificationToken", await client.GetFormTokenAsync("/")));

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal("/login", Location(response));
        Assert.Contains("secure", Attributes(SessionCookie(response)));

        // The cookie from before the logout still decrypts, and is refused because the session ended.
        using var replay = new HttpRequestMessage(HttpMethod.Get, "/status");
        replay.Headers.Add("Cookie", signedInCookies);
        using var other = new TestClient(host, forwardedHttps: true);
        using var page = await other.Http.SendAsync(replay);

        Assert.Equal(HttpStatusCode.Redirect, page.StatusCode);
        AssertRedirectsToLoginWithReturnUrl(page, "/status");
    }

    [Theory]
    [InlineData("0.0.0.0/0")]
    [InlineData("*")]
    [InlineData("192.0.2.5/24")]
    public async Task Startup_InvalidTrustedProxies_FailsClosed(string trustedProxies)
    {
        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => StartProxyHostAsync(trustedProxies));

        Assert.Contains(CleanarrReverseProxyConfiguration.TrustedProxiesKey, exception.Message);
    }

    private static Task<CleanarrE2EHost> StartProxyHostAsync(string? trustedProxies) =>
        CleanarrE2EHostFactory.StartAsync(E2EScenario.Empty,
            new E2EHostOptions
            {
                TrustedProxies = trustedProxies,
            });

    /// <summary>The lowercased attributes after the name and value, such as <c>secure</c> and <c>samesite=strict</c>.</summary>
    private static List<string> Attributes(string setCookie) =>
        setCookie
            .Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Skip(1)
            .Select(attribute => attribute.ToLowerInvariant())
            .ToList();

    private static string AntiforgeryCookie(HttpResponseMessage response) =>
        Assert.Single(response.Headers.GetValues("Set-Cookie"),
            cookie => cookie.StartsWith(".AspNetCore.Antiforgery.", StringComparison.Ordinal));

    /// <summary>A WebSocket handshake as the proxy forwards it: the browser's cookies by hand, and the forwarded scheme.</summary>
    private static void ForwardedSocket(
        ClientWebSocketOptions options,
        TestClient client,
        params (string Name, string Value)[] headers)
    {
        options.Cookies = null;
        options.SetRequestHeader("Cookie", client.ForwardedCookies!.CookieHeader);
        options.SetRequestHeader("X-Forwarded-Proto", "https");

        foreach (var (name, value) in headers)
            options.SetRequestHeader(name, value);
    }

    /// <summary>
    ///     Adds <c>X-Forwarded-Proto: https</c> to every request and keeps cookies by hand, as a browser on an
    ///     <c>https://</c> page would, including <c>Secure</c> ones that <see cref="CookieContainer" /> holds back over
    ///     <c>http://</c>.
    /// </summary>
    private sealed class ForwardedCookieHandler(HttpMessageHandler inner) : DelegatingHandler(inner)
    {
        private readonly Dictionary<string, string> _cookies = new(StringComparer.Ordinal);

        public string CookieHeader
        {
            get
            {
                lock (_cookies)
                    return string.Join("; ", _cookies.Select(cookie => $"{cookie.Key}={cookie.Value}"));
            }
        }

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            request.Headers.Add("X-Forwarded-Proto", "https");

            var cookies = CookieHeader;

            if (cookies.Length > 0 && !request.Headers.Contains("Cookie"))
                request.Headers.Add("Cookie", cookies);

            var response = await base.SendAsync(request, cancellationToken);

            if (response.Headers.TryGetValues("Set-Cookie", out var setCookies))
                lock (_cookies)
                    foreach (var setCookie in setCookies)
                        Store(setCookie);

            return response;
        }

        private void Store(string setCookie)
        {
            var pair = setCookie.Split(';', 2)[0];
            var separator = pair.IndexOf('=');
            var name = pair[..separator].Trim();
            var value = pair[(separator + 1)..].Trim();

            var expired = Attributes(setCookie)
                .Where(attribute => attribute.StartsWith("expires=", StringComparison.Ordinal))
                .Any(attribute => DateTimeOffset.TryParse(attribute["expires=".Length..],
                                      System.Globalization.CultureInfo.InvariantCulture,
                                      System.Globalization.DateTimeStyles.AssumeUniversal,
                                      out var expires) &&
                                  expires <= DateTimeOffset.UtcNow);

            if (value.Length == 0 || expired)
                _cookies.Remove(name);
            else
                _cookies[name] = value;
        }
    }
}
