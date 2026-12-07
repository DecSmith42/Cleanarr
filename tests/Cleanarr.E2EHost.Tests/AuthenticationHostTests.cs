using System.Net.Http.Headers;
using System.Net.WebSockets;
using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;
using Cleanarr.Authentication;
using Cleanarr.Components;
using Cleanarr.Components.Settings;
using Cleanarr.E2EHost.Fakes;
using Cleanarr.E2EHost.Scenarios;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;

namespace Cleanarr.E2EHost.Tests;

/// <summary>
///     Authentication through the real pipeline: a Kestrel host, plain HTTP, and no automatic redirects, so each
///     test sees exactly what a browser or an attacker's client would receive. Every test owns its host because login
///     attempts are rate limited per host.
/// </summary>
public sealed partial class AuthenticationHostTests
{
    private const string NegotiatePath = "/_blazor/negotiate?negotiateVersion=1";

    /// <summary>The allowlist, without static assets. A change here is a security decision.</summary>
    private static readonly string[] AnonymousRoutes =
    [
        "Error",
        "_e2e/ready",
        "account/login",
        "account/logout",
        "login",
    ];

    [Fact]
    public async Task Endpoints_AnonymousSet_MatchesAllowlist()
    {
        await using var host = await StartHostAsync();

        var endpoints = host
            .Services
            .GetRequiredService<EndpointDataSource>()
            .Endpoints;

        Assert.All(endpoints, endpoint => Assert.IsType<RouteEndpoint>(endpoint));

        var staticAssets = ReadStaticAssetRoutes();
        Assert.NotEmpty(staticAssets);

        var anonymous = endpoints
            .Cast<RouteEndpoint>()
            .Where(endpoint => endpoint.Metadata.GetMetadata<IAllowAnonymous>() is not null)
            .Select(RouteOf)
            .ToHashSet(StringComparer.Ordinal);

        anonymous.ExceptWith(staticAssets);

        Assert.Equal(AnonymousRoutes, anonymous.Order(StringComparer.Ordinal));

        // A route that is both a static asset and something else would hide in the subtraction above.
        Assert.DoesNotContain(endpoints
            .Cast<RouteEndpoint>()
            .Where(endpoint => endpoint.Metadata.GetMetadata<IAllowAnonymous>() is null)
            .Select(RouteOf),
            staticAssets.Contains);

        Assert.Contains(endpoints.Cast<RouteEndpoint>(), endpoint => RouteOf(endpoint) == "_blazor");
    }

    [Fact]
    public void RoutableComponents_RequireAuthorization_ExceptLoginAndError()
    {
        var unprotected = RoutableComponents()
            .Where(component => component.GetCustomAttribute<AuthorizeAttribute>(true) is null)
            .Select(component => component.Name)
            .Order(StringComparer.Ordinal);

        var open = RoutableComponents()
            .Where(component => component.GetCustomAttribute<AllowAnonymousAttribute>(true) is not null)
            .Select(component => component.Name)
            .Order(StringComparer.Ordinal);

        // The page folder's [Authorize] reaches Login and Error too, so [AllowAnonymous] is what opens them.
        Assert.Empty(unprotected);
        Assert.Equal(["Error", "Login"], open);
    }

    [Fact]
    public async Task AnonymousAppRoutes_RedirectToLoginWithLocalReturnUrl()
    {
        await using var host = await StartHostAsync();
        using var client = new TestClient(host);

        var routes = RoutableComponents()
            .SelectMany(component => component.GetCustomAttributes<RouteAttribute>())
            .Select(route => route.Template)
            .Except(["/login", "/Error"], StringComparer.OrdinalIgnoreCase)
            // A parameter segment is sent with a sample value, so the request reaches the real route.
            .Select(template => Regex.Replace(template, @"\{[^}:]+:guid\}", Guid.Empty.ToString()))
            .ToList();

        Assert.Contains("/ranking/movies", routes);
        Assert.Contains("/deletions", routes);
        Assert.Contains("/settings/automation/tv", routes);
        Assert.Contains("/settings/notifications", routes);
        Assert.Contains("/not-found", routes);
        Assert.Contains($"/automation/runs/{Guid.Empty}", routes);
        Assert.DoesNotContain(routes, route => route.Contains('{'));

        foreach (var route in routes)
        {
            using var response = await client.Http.GetAsync(route);

            Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
            AssertRedirectsToLoginWithReturnUrl(response, route);
        }
    }

    [Fact]
    public async Task LegacySettingsRoutes_AnonymousRedirectToLoginWithTheOldRoute()
    {
        await using var host = await StartHostAsync();
        using var client = new TestClient(host);

        Assert.Equal(5, SettingsRoutes.LegacyRedirects.Count);

        foreach (var route in SettingsRoutes.LegacyRedirects.Keys)
        {
            using var response = await client.Http.GetAsync(route);

            Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
            AssertRedirectsToLoginWithReturnUrl(response, route);
        }
    }

    [Theory]
    [InlineData("/ranking/settings", "/settings/movies")]
    [InlineData("/ranking/movies/settings", "/settings/movies")]
    [InlineData("/ranking/tv/settings", "/settings/tv")]
    [InlineData("/automation/settings/movies", "/settings/automation/movies")]
    [InlineData("/automation/settings/tv", "/settings/automation/tv")]
    public async Task LegacySettingsRoutes_SignedInRedirectRelativelyToTheirTab(string route, string tab)
    {
        await using var host = await StartHostAsync();
        using var client = await TestClient.SignedInAsync(host);

        using var response = await client.Http.GetAsync(route);

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal(tab, Location(response));

        using var target = await client.Http.GetAsync(tab);

        Assert.Equal(HttpStatusCode.OK, target.StatusCode);
    }

    [Fact]
    public async Task AnonymousUnknownRoute_RedirectsToLogin()
    {
        await using var host = await StartHostAsync();
        using var client = new TestClient(host);

        using var response = await client.Http.GetAsync("/this-route-does-not-exist");

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        AssertRedirectsToLoginWithReturnUrl(response, "/this-route-does-not-exist");
    }

    [Fact]
    public async Task AnonymousHubEndpoints_Return401()
    {
        await using var host = await StartHostAsync();
        using var client = new TestClient(host);

        using var negotiate = await client.Http.PostAsync(NegotiatePath, null);
        using var disconnect = await client.Http.PostAsync("/_blazor/disconnect", null);
        using var initializers = await client.Http.GetAsync("/_blazor/initializers");

        foreach (var response in new[] { negotiate, disconnect, initializers })
        {
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
            Assert.Null(response.Headers.Location);

            // Empty: the status code page must not re-execute a page into a hub response.
            Assert.Empty(await response.Content.ReadAsStringAsync());
        }
    }

    [Fact]
    public async Task AnonymousWebSocket_IsRefused()
    {
        await using var host = await StartHostAsync();

        var status = await ConnectHubAsync(host, new(), "unknown-connection", Origin(host));

        Assert.Equal(HttpStatusCode.Unauthorized, status);
    }

    [Fact]
    public async Task StaticAssets_AreAnonymous()
    {
        await using var host = await StartHostAsync();
        using var client = new TestClient(host);

        // The static login page uses the bundled fonts, so they must load before sign-in.
        foreach (var path in new[]
                 {
                     "/_framework/blazor.web.js",
                     "/app.css",
                     "/fonts/inter-latin-wght-normal.woff2",
                     "/fonts/plus-jakarta-sans-latin-wght-normal.woff2",
                 })
        {
            using var response = await client.Http.GetAsync(path);

            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.NotEmpty(await response.Content.ReadAsByteArrayAsync());
        }
    }

    [Fact]
    public async Task AuthenticatedUnknownRoute_Returns404()
    {
        await using var host = await StartHostAsync();
        using var client = await TestClient.SignedInAsync(host);

        using var response = await client.Http.GetAsync("/this-route-does-not-exist");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Contains("Page not found", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task AnonymousException_RendersError()
    {
        await using var host = await CleanarrE2EHostFactory.StartAsync(E2EScenario.Empty,
            new E2EHostOptions
            {
                MapTestEndpoints = endpoints => endpoints
                    .MapGet("/_test/throw", void () => throw new InvalidOperationException("Synthetic failure."))
                    .AllowAnonymous(),
            });

        using var client = new TestClient(host);

        using var thrown = await client.Http.GetAsync("/_test/throw");
        var body = await thrown.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.InternalServerError, thrown.StatusCode);
        Assert.Contains("Something went wrong", body);
        Assert.DoesNotContain("Synthetic failure", body);

        using var direct = await client.Http.GetAsync("/Error");

        Assert.Equal(HttpStatusCode.OK, direct.StatusCode);
        Assert.Contains("Something went wrong", await direct.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task BadHost_Returns400()
    {
        await using var host = await StartHostAsync();
        using var client = new TestClient(host);

        using var request = new HttpRequestMessage(HttpMethod.Get, "/login");
        request.Headers.Host = "evil.example";
        using var rejected = await client.Http.SendAsync(request);

        using var allowed = await client.Http.GetAsync("/login");

        Assert.Equal(HttpStatusCode.BadRequest, rejected.StatusCode);
        Assert.Equal(HttpStatusCode.OK, allowed.StatusCode);
    }

    [Theory]
    [InlineData("*")]
    [InlineData("[::]")]
    [InlineData("0.0.0.0")]
    [InlineData(";")]
    [InlineData(null)]
    public async Task ConfigurationReload_DoesNotOpenHostFilter(string? allowedHosts)
    {
        await using var host = await StartHostAsync();
        using var client = new TestClient(host);

        var configuration = (IConfigurationRoot)host.Services.GetRequiredService<IConfiguration>();

        configuration[CleanarrAuthConfiguration.AllowedHostsKey] = allowedHosts;
        configuration.Reload();

        using var request = new HttpRequestMessage(HttpMethod.Get, "/login");
        request.Headers.Host = "evil.example";
        using var rejected = await client.Http.SendAsync(request);

        using var allowed = await client.Http.GetAsync("/login");

        Assert.Equal(HttpStatusCode.BadRequest, rejected.StatusCode);
        Assert.Equal(HttpStatusCode.OK, allowed.StatusCode);
    }

    [Fact]
    public async Task ForeignOriginWebSocket_Returns403()
    {
        await using var host = await StartHostAsync();
        using var client = await TestClient.SignedInAsync(host);

        var status = await ConnectHubAsync(host,
            client.Cookies,
            await client.NegotiateAsync(),
            "http://evil.example");

        Assert.Equal(HttpStatusCode.Forbidden, status);

        // The guard covers the whole hub path, so a cross-site page cannot read a connection token either.
        using var negotiate = new HttpRequestMessage(HttpMethod.Post, NegotiatePath);
        negotiate.Headers.Add("Origin", "http://evil.example");
        using var response = await client.Http.SendAsync(negotiate);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Empty(await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task SameSiteOtherPortOriginWebSocket_Returns403()
    {
        await using var host = await StartHostAsync();
        using var client = await TestClient.SignedInAsync(host);

        var status = await ConnectHubAsync(host,
            client.Cookies,
            await client.NegotiateAsync(),
            $"http://{host.BaseAddress.Host}:{host.BaseAddress.Port + 1}");

        Assert.Equal(HttpStatusCode.Forbidden, status);
    }

    [Theory]
    [InlineData("null")]
    [InlineData("not a url")]
    [InlineData("file:///etc/passwd")]
    public async Task NullOriginWebSocket_Returns403(string origin)
    {
        await using var host = await StartHostAsync();
        using var client = await TestClient.SignedInAsync(host);

        var status = await ConnectHubAsync(host, client.Cookies, await client.NegotiateAsync(), origin);

        Assert.Equal(HttpStatusCode.Forbidden, status);
    }

    [Fact]
    public async Task MissingOriginWebSocket_Returns403()
    {
        await using var host = await StartHostAsync();
        using var client = await TestClient.SignedInAsync(host);

        var status = await ConnectHubAsync(host, client.Cookies, await client.NegotiateAsync(), null);

        Assert.Equal(HttpStatusCode.Forbidden, status);
    }

    [Fact]
    public async Task SameOriginWebSocket_IsNotRejected()
    {
        await using var host = await StartHostAsync();
        using var client = await TestClient.SignedInAsync(host);

        var status = await ConnectHubAsync(host, client.Cookies, await client.NegotiateAsync(), Origin(host));

        Assert.Equal(HttpStatusCode.SwitchingProtocols, status);

        // Same-origin requests with no Origin header are how the client reads its initializers.
        using var initializers = await client.Http.GetAsync("/_blazor/initializers");

        Assert.Equal(HttpStatusCode.OK, initializers.StatusCode);
    }

    [Fact]
    public async Task Login_ValidCredentials_SetsHardenedCookie()
    {
        await using var host = await StartHostAsync();
        using var client = new TestClient(host);

        using var response = await client.PostLoginAsync(host.AdminUsername, host.AdminPassword);

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal("/", Location(response));

        var attributes = SessionCookie(response)
            .Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Skip(1)
            .Select(attribute => attribute.Split('=')[0].ToLowerInvariant())
            .ToList();

        Assert.Contains("httponly", attributes);
        Assert.Contains("samesite", attributes);
        Assert.Contains("samesite=strict", SessionCookie(response).ToLowerInvariant());
        Assert.DoesNotContain("domain", attributes);

        // A session cookie: the browser forgets it on exit, and the ticket inside it carries the 12 hour limit.
        Assert.DoesNotContain("expires", attributes);
        Assert.DoesNotContain("max-age", attributes);

        using var page = await client.Http.GetAsync("/status");

        Assert.Equal(HttpStatusCode.OK, page.StatusCode);
    }

    [Fact]
    public async Task Login_WrongPassword_RedirectsInvalid()
    {
        await using var host = await StartHostAsync();
        using var client = new TestClient(host);

        using var response = await client.PostLoginAsync(host.AdminUsername, "wrong-password-12345", "/status");

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal("/login?error=invalid&returnUrl=%2Fstatus", Location(response));
        Assert.False(response.Headers.Contains("Set-Cookie"));

        using var page = await client.Http.GetAsync("/status");

        Assert.Equal(HttpStatusCode.Redirect, page.StatusCode);
    }

    [Fact]
    public async Task Login_WrongUsername_RedirectsInvalid()
    {
        await using var host = await StartHostAsync();
        using var wrongUsernameClient = new TestClient(host);
        using var wrongPasswordClient = new TestClient(host);

        using var wrongUsername = await wrongUsernameClient.PostLoginAsync("someone-else", host.AdminPassword);
        using var wrongPassword = await wrongPasswordClient.PostLoginAsync(host.AdminUsername, "wrong-password-12345");

        Assert.Equal(HttpStatusCode.Redirect, wrongUsername.StatusCode);
        Assert.Equal(Location(wrongPassword), Location(wrongUsername));
    }

    [Fact]
    public async Task Login_MissingAntiforgery_RedirectsExpired()
    {
        await using var host = await StartHostAsync();
        using var client = new TestClient(host);

        using var response = await client.PostFormAsync("/account/login",
            ("username", host.AdminUsername),
            ("password", host.AdminPassword));

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal("/login?error=expired", Location(response));

        // A correct password without a token signs nobody in.
        using var page = await client.Http.GetAsync("/status");

        Assert.Equal(HttpStatusCode.Redirect, page.StatusCode);
    }

    [Fact]
    public async Task Login_NonFormBody_RedirectsExpired()
    {
        await using var host = await StartHostAsync();
        using var client = new TestClient(host);

        using var response = await client.Http.PostAsync("/account/login", new StringContent("{}"));

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal("/login?error=expired", Location(response));
    }

    [Fact]
    public async Task Login_WhileAuthenticated_RedirectsWithoutAntiforgery()
    {
        await using var host = await StartHostAsync();
        using var client = await TestClient.SignedInAsync(host);

        using var response = await client.PostFormAsync("/account/login", ("returnUrl", "/status"));

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal("/status", Location(response));
    }

    [Fact]
    public async Task Login_OversizedFields_RedirectsInvalid()
    {
        await using var host = await StartHostAsync();
        using var client = new TestClient(host);

        var oversizedUsername = await client.PostLoginAsync(new string('u', 257), host.AdminPassword);
        var oversizedPassword = await client.PostLoginAsync(host.AdminUsername, new string('p', 1025));

        Assert.StartsWith("/login?error=invalid", Location(oversizedUsername));
        Assert.StartsWith("/login?error=invalid", Location(oversizedPassword));
    }

    [Theory]
    [InlineData("//evil.example")]
    [InlineData("/\\evil.example")]
    [InlineData("/\t/evil.example")]
    [InlineData("/\n/evil.example")]
    [InlineData("\\\\evil.example")]
    [InlineData("http://evil.example/")]
    [InlineData("https:evil.example")]
    [InlineData("status")]
    [InlineData("/login")]
    [InlineData("/LOGIN?error=invalid")]
    [InlineData("/account/logout")]
    [InlineData("/_blazor")]
    [InlineData("~/login")]
    [InlineData("~/LOGIN")]
    [InlineData("~/account/logout")]
    [InlineData("~/_blazor")]
    [InlineData("~//evil.example")]
    public async Task Login_HostileReturnUrl_LandsOnRoot(string returnUrl)
    {
        await using var host = await StartHostAsync();
        using var client = new TestClient(host);

        using var response = await client.PostLoginAsync(host.AdminUsername, host.AdminPassword, returnUrl);

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal("/", Location(response));

        using var alreadySignedIn = await client.PostFormAsync("/account/login", ("returnUrl", returnUrl));

        Assert.Equal("/", Location(alreadySignedIn));

        using var loginPage = await client.Http.GetAsync($"/login?returnUrl={Uri.EscapeDataString(returnUrl)}");

        Assert.Equal(HttpStatusCode.Redirect, loginPage.StatusCode);
        Assert.Equal("/", Location(loginPage));
    }

    [Fact]
    public async Task Login_LocalReturnUrl_IsHonoured()
    {
        await using var host = await StartHostAsync();
        using var client = new TestClient(host);

        using var response = await client.PostLoginAsync(host.AdminUsername,
            host.AdminPassword,
            "/ranking/tv?sort=size");

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal("/ranking/tv?sort=size", Location(response));
    }

    [Fact]
    public async Task Login_TildeReturnUrl_ResolvesToThePath()
    {
        await using var host = await StartHostAsync();
        using var client = new TestClient(host);

        using var response = await client.PostLoginAsync(host.AdminUsername, host.AdminPassword, "~/status");

        Assert.Equal("/status", Location(response));

        // A raw Location header does not understand "~/", so the signed-in login page needs the resolved path too.
        using var loginPage = await client.Http.GetAsync($"/login?returnUrl={Uri.EscapeDataString("~/status")}");

        Assert.Equal(HttpStatusCode.Redirect, loginPage.StatusCode);
        Assert.Equal("/status", Location(loginPage));
    }

    [Fact]
    public async Task Login_WhenSignedIn_RedirectIsRelative()
    {
        await using var host = await StartHostAsync();
        using var client = await TestClient.SignedInAsync(host);

        (string Path, string Expected)[] cases =
        [
            ("/login", "/"),
            ("/login?returnUrl=%2Fdeletions", "/deletions"),
            ("/LOGIN/?returnUrl=%2Fdeletions", "/deletions"),
        ];

        foreach (var (path, expected) in cases)
        {
            using var response = await client.Http.GetAsync(path);

            Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
            Assert.Equal(expected, Assert.Single(response.Headers.GetValues("Location")));
        }

        using var head = await client.Http.SendAsync(new(HttpMethod.Head, "/login?returnUrl=%2Fstatus"));

        Assert.Equal(HttpStatusCode.Redirect, head.StatusCode);
        Assert.Equal("/status", Assert.Single(head.Headers.GetValues("Location")));
    }

    [Fact]
    public async Task Login_NonAsciiReturnUrl_IsPercentEncodedInLocation()
    {
        await using var host = await StartHostAsync();
        using var client = new TestClient(host);

        // "/deletions?q=café 🎬", with the query value decoded as the form and query readers decode it.
        const string returnUrl = "/deletions?q=café \U0001F3AC";
        const string expected = "/deletions?q=caf%C3%A9%20%F0%9F%8E%AC";

        using var login = await client.PostLoginAsync(host.AdminUsername, host.AdminPassword, returnUrl);

        Assert.Equal(HttpStatusCode.Redirect, login.StatusCode);
        Assert.Equal(expected, Location(login));

        using var alreadySignedIn = await client.PostFormAsync("/account/login", ("returnUrl", returnUrl));

        Assert.Equal(expected, Location(alreadySignedIn));

        using var loginPage = await client.Http.GetAsync($"/login?returnUrl={Uri.EscapeDataString(returnUrl)}");

        Assert.Equal(HttpStatusCode.Redirect, loginPage.StatusCode);
        Assert.Equal(expected, Location(loginPage));
    }

    [Fact]
    public async Task Login_RateLimit_RedirectsThrottled()
    {
        await using var host = await StartHostAsync();
        using var client = new TestClient(host);
        var token = await client.GetFormTokenAsync("/login");

        for (var attempt = 0; attempt < LoginRateLimiter.PerAddressPermits; attempt++)
        {
            using var admitted = await client.PostFormAsync("/account/login",
                ("__RequestVerificationToken", token),
                ("username", host.AdminUsername),
                ("password", "wrong-password-12345"));

            Assert.StartsWith("/login?error=invalid", Location(admitted));
        }

        // The correct password does not get past the limit.
        using var throttled = await client.PostFormAsync("/account/login",
            ("__RequestVerificationToken", token),
            ("username", host.AdminUsername),
            ("password", host.AdminPassword));

        Assert.Equal(HttpStatusCode.Redirect, throttled.StatusCode);
        Assert.Equal("/login?error=throttled", Location(throttled));
        Assert.Empty(await throttled.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Logout_Anonymous_DoesNotRevokeSessions()
    {
        await using var host = await StartHostAsync();
        using var admin = await TestClient.SignedInAsync(host);
        using var stranger = new TestClient(host);

        // The public login form hands out a valid anonymous token, so the token alone must not be enough.
        using var response = await stranger.PostFormAsync("/account/logout",
            ("__RequestVerificationToken", await stranger.GetFormTokenAsync("/login")));

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal("/login", Location(response));

        using var page = await admin.Http.GetAsync("/status");

        Assert.Equal(HttpStatusCode.OK, page.StatusCode);
    }

    [Fact]
    public async Task Logout_MissingAntiforgery_DoesNotRevoke()
    {
        await using var host = await StartHostAsync();
        using var admin = await TestClient.SignedInAsync(host);

        using var response = await admin.PostFormAsync("/account/logout");

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal("/", Location(response));

        using var page = await admin.Http.GetAsync("/status");

        Assert.Equal(HttpStatusCode.OK, page.StatusCode);
    }

    [Fact]
    public async Task Logout_RevokesEverySession()
    {
        await using var host = await StartHostAsync();
        using var phone = await TestClient.SignedInAsync(host);
        using var laptop = await TestClient.SignedInAsync(host);

        using var response = await phone.PostFormAsync("/account/logout",
            ("__RequestVerificationToken", await phone.GetFormTokenAsync("/")));

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal("/login", Location(response));

        // The laptop never logged out and still presents a cookie that decrypts.
        using var page = await laptop.Http.GetAsync("/status");
        using var negotiate = await laptop.Http.PostAsync(NegotiatePath, null);

        Assert.Equal(HttpStatusCode.Redirect, page.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, negotiate.StatusCode);
    }

    [Fact]
    public async Task Logout_TokenFromEarlierLogin_Succeeds()
    {
        await using var host = await StartHostAsync();
        using var client = await TestClient.SignedInAsync(host);

        var earlierToken = await client.GetFormTokenAsync("/");

        using (await client.PostFormAsync("/account/logout", ("__RequestVerificationToken", earlierToken))) { }

        using (var login = await client.PostLoginAsync(host.AdminUsername, host.AdminPassword))
            Assert.Equal("/", Location(login));

        using var staleTab = await client.PostFormAsync("/account/logout",
            ("__RequestVerificationToken", earlierToken));

        Assert.Equal("/login", Location(staleTab));

        using var page = await client.Http.GetAsync("/status");

        Assert.Equal(HttpStatusCode.Redirect, page.StatusCode);
    }

    [Fact]
    public async Task HtmlResponses_CarrySecurityHeaders()
    {
        await using var host = await StartHostAsync();
        using var admin = await TestClient.SignedInAsync(host);
        using var anonymous = new TestClient(host);

        using var login = await anonymous.Http.GetAsync("/login");
        using var page = await admin.Http.GetAsync("/status");
        using var notFound = await admin.Http.GetAsync("/this-route-does-not-exist");
        using var error = await anonymous.Http.GetAsync("/Error");

        foreach (var response in new[] { login, page, notFound, error })
        {
            AssertSecurityHeaders(response);
            Assert.True(response.Headers.CacheControl?.NoStore);
        }

        using var asset = await anonymous.Http.GetAsync("/app.css");

        AssertSecurityHeaders(asset);
        Assert.True(asset.Headers.CacheControl?.NoStore is null or false);
        Assert.NotNull(asset.Headers.ETag);
    }

    [Fact]
    public async Task ExpiredCookie_IsRejected()
    {
        var time = new ManualTimeProvider();

        await using var host = await CleanarrE2EHostFactory.StartAsync(E2EScenario.Empty,
            new E2EHostOptions
            {
                TimeProvider = time,
            });

        using var client = await TestClient.SignedInAsync(host);

        time.Advance(AdminSessions.Lifetime - TimeSpan.FromMinutes(1));

        using (var beforeExpiry = await client.Http.GetAsync("/status"))
            Assert.Equal(HttpStatusCode.OK, beforeExpiry.StatusCode);

        time.Advance(TimeSpan.FromMinutes(2));

        using var afterExpiry = await client.Http.GetAsync("/status");
        using var negotiate = await client.Http.PostAsync(NegotiatePath, null);

        Assert.Equal(HttpStatusCode.Redirect, afterExpiry.StatusCode);
        AssertRedirectsToLoginWithReturnUrl(afterExpiry, "/status");
        Assert.Equal(HttpStatusCode.Unauthorized, negotiate.StatusCode);
    }

    private static Task<CleanarrE2EHost> StartHostAsync() =>
        CleanarrE2EHostFactory.StartAsync(E2EScenario.Empty);

    private static IEnumerable<Type> RoutableComponents() =>
        typeof(App)
            .Assembly
            .GetTypes()
            .Where(type => type.GetCustomAttributes<RouteAttribute>().Any());

    private static string RouteOf(RouteEndpoint endpoint) =>
        (endpoint.RoutePattern.RawText ?? "").TrimStart('/');

    private static HashSet<string> ReadStaticAssetRoutes()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "Cleanarr.E2EHost.staticwebassets.endpoints.json");

        using var manifest = JsonDocument.Parse(File.ReadAllBytes(path));

        return manifest
            .RootElement
            .GetProperty("Endpoints")
            .EnumerateArray()
            .Select(endpoint => endpoint
                .GetProperty("Route")
                .GetString()!
                .TrimStart('/'))
            .ToHashSet(StringComparer.Ordinal);
    }

    private static string Origin(CleanarrE2EHost host) =>
        host.BaseAddress.GetLeftPart(UriPartial.Authority);

    /// <summary>
    ///     The raw <c>Location</c> header, or null when there is none. Fails on an absolute URL, even one for this host:
    ///     behind a TLS proxy the app sees <c>http</c>, so every redirect must stay path-relative.
    /// </summary>
    private static string? Location(HttpResponseMessage response)
    {
        if (!response.Headers.TryGetValues("Location", out var values))
            return null;

        var location = Assert.Single(values);

        // Not Uri.TryCreate(UriKind.Absolute): on Linux and macOS it accepts "/login" as a file URI.
        Assert.True(location.StartsWith('/') &&
                    !location.StartsWith("//", StringComparison.Ordinal) &&
                    !location.StartsWith("/\\", StringComparison.Ordinal),
            $"Redirect is not path-relative: {location}");

        return location;
    }

    private static string SessionCookie(HttpResponseMessage response) =>
        Assert.Single(response.Headers.GetValues("Set-Cookie"),
            cookie => cookie.StartsWith(".Cleanarr.Session=", StringComparison.Ordinal));

    private static void AssertRedirectsToLoginWithReturnUrl(HttpResponseMessage response, string route)
    {
        // The raw header, and never absolute: behind a TLS proxy the app sees http, so an absolute URL would drop https.
        var location = Assert.Single(response.Headers.GetValues("Location"));

        Assert.StartsWith("/login?", location);

        var query = location["/login".Length..];

        Assert.Equal(route, Microsoft.AspNetCore.WebUtilities.QueryHelpers.ParseQuery(query)["returnUrl"].ToString());
    }

    private static void AssertSecurityHeaders(HttpResponseMessage response)
    {
        Assert.Equal("DENY", Assert.Single(response.Headers.GetValues("X-Frame-Options")));
        Assert.Equal("nosniff", Assert.Single(response.Headers.GetValues("X-Content-Type-Options")));
        Assert.Equal("no-referrer", Assert.Single(response.Headers.GetValues("Referrer-Policy")));

        Assert.Contains("frame-ancestors 'none'",
            string.Join(',', response.Headers.GetValues("Content-Security-Policy")));
    }

    private static async Task<HttpStatusCode> ConnectHubAsync(
        CleanarrE2EHost host,
        CookieContainer cookies,
        string connectionToken,
        string? origin,
        Action<ClientWebSocketOptions>? configure = null)
    {
        using var socket = new ClientWebSocket();
        socket.Options.CollectHttpResponseDetails = true;
        socket.Options.Cookies = cookies;
        configure?.Invoke(socket.Options);

        if (origin is not null)
            socket.Options.SetRequestHeader("Origin", origin);

        var uri = new UriBuilder(host.BaseAddress)
        {
            Scheme = "ws",
            Path = "_blazor",
            Query = $"id={Uri.EscapeDataString(connectionToken)}",
        }.Uri;

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));

        try
        {
            await socket.ConnectAsync(uri, timeout.Token);
        }
        catch (WebSocketException) { }

        return socket.HttpStatusCode;
    }

    [GeneratedRegex("<input[^>]*name=\"__RequestVerificationToken\"[^>]*value=\"(?<token>[^\"]+)\"")]
    private static partial Regex AntiforgeryField();

    /// <summary>
    ///     A cookie-keeping client that never follows redirects. With <c>forwardedHttps</c>, it acts as the
    ///     browser behind a TLS proxy: every request carries <c>X-Forwarded-Proto: https</c>, and cookies are kept by
    ///     <see cref="ForwardedCookies" />, because <see cref="CookieContainer" /> never sends a <c>Secure</c> cookie
    ///     back over <c>http://</c>.
    /// </summary>
    private sealed class TestClient : IDisposable
    {
        public TestClient(CleanarrE2EHost host, bool forwardedHttps = false)
        {
            var transport = new SocketsHttpHandler
            {
                AllowAutoRedirect = false,
                CookieContainer = Cookies,
                UseCookies = !forwardedHttps,
            };

            if (forwardedHttps)
                ForwardedCookies = new(transport);

            Http = new(ForwardedCookies ?? (HttpMessageHandler)transport)
            {
                BaseAddress = host.BaseAddress,
            };
        }

        public CookieContainer Cookies { get; } = new();

        /// <summary>The hand-kept cookies of a forwarded client; null for a direct one.</summary>
        public ForwardedCookieHandler? ForwardedCookies { get; }

        public HttpClient Http { get; }

        public void Dispose() =>
            Http.Dispose();

        public static async Task<TestClient> SignedInAsync(CleanarrE2EHost host, bool forwardedHttps = false)
        {
            var client = new TestClient(host, forwardedHttps);

            using var response = await client.PostLoginAsync(host.AdminUsername, host.AdminPassword);

            Assert.Equal("/", Location(response));

            return client;
        }

        public async Task<string> GetFormTokenAsync(string path)
        {
            using var response = await Http.GetAsync(path);

            Assert.Equal(HttpStatusCode.OK, response.StatusCode);

            var match = AntiforgeryField().Match(await response.Content.ReadAsStringAsync());

            Assert.True(match.Success, $"{path} has no antiforgery field.");

            return WebUtility.HtmlDecode(match.Groups["token"].Value);
        }

        public Task<HttpResponseMessage> PostFormAsync(string path, params (string Name, string Value)[] fields) =>
            Http.PostAsync(path,
                new FormUrlEncodedContent(fields.Select(field => KeyValuePair.Create(field.Name, field.Value))));

        public async Task<HttpResponseMessage> PostLoginAsync(
            string username,
            string password,
            string returnUrl = "/") =>
            await PostFormAsync("/account/login",
                ("__RequestVerificationToken", await GetFormTokenAsync("/login")),
                ("username", username),
                ("password", password),
                ("returnUrl", returnUrl));

        public async Task<string> NegotiateAsync()
        {
            using var response = await Http.PostAsync(NegotiatePath, null);

            Assert.Equal(HttpStatusCode.OK, response.StatusCode);

            using var document = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync());

            return document
                .RootElement
                .GetProperty("connectionToken")
                .GetString()!;
        }
    }
}
