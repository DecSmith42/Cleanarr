using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using Cleanarr.Application.Deletion;
using Cleanarr.Authentication;
using Cleanarr.E2E.Tests.Infrastructure;
using Cleanarr.E2EHost;
using Cleanarr.E2EHost.Fakes;
using Cleanarr.Radarr;
using Cleanarr.Sonarr;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Cleanarr.E2E.Tests.Tests;

/// <summary>
///     The sign-in, sign-out, and session-ending experience in a real browser. Every test owns its host: signing out
///     ends every session on a host, and login attempts are rate limited per host.
/// </summary>
[Collection(Collections.Isolated)]
public sealed partial class AuthenticationTests(IsolatedHostFixture fixture) : E2ETestBase
{
    private const string MovieDeleteButton = "Delete Silent Foundry (2020) from Radarr and delete its files";
    private const string WrongPassword = "wrong-password-12345";

    [Theory]
    [InlineData(Viewport.Desktop)]
    [InlineData(Viewport.Mobile)]
    public Task AnonymousRoute_SignsInAndReturnsToTarget(Viewport viewport) =>
        RunAnonymousHostAsync(E2EScenario.Empty,
            viewport,
            AppRoutes.Status,
            async (session, host) =>
            {
                var page = session.Page;

                Assert.Matches(LoginWithReturnUrl(), page.Url);

                await SubmitLoginAsync(page, host.AdminUsername, host.AdminPassword);

                await page.WaitForURLAsync(Absolute(host, AppRoutes.Status));
                await session.WaitForInteractiveAsync();

                await Expect(Ui.Heading(page, AppRoutes.GetExpectedHeading(AppRoutes.Status)))
                    .ToBeVisibleAsync();
            });

    [Fact]
    public Task LoginPage_OpensNoCircuit() =>
        RunAnonymousHostAsync(E2EScenario.Empty,
            Viewport.Desktop,
            AppRoutes.Login,
            async (session, _) => await AssertStaticAsync(session, AppRoutes.Login, "Sign in to Cleanarr"));

    [Fact]
    public Task ErrorPage_RendersStaticWhenAnonymous() =>
        RunAnonymousHostAsync(E2EScenario.Empty,
            Viewport.Desktop,
            AppRoutes.Login,
            async (session, _) => await AssertStaticAsync(session, "/Error", "Something went wrong"));

    [Fact]
    public Task WrongPassword_ShowsGenericError() =>
        RunAnonymousHostAsync(E2EScenario.Empty,
            Viewport.Desktop,
            AppRoutes.Login,
            async (session, host) =>
            {
                var page = session.Page;

                await SubmitLoginAsync(page, host.AdminUsername, WrongPassword);

                await Expect(page.GetByTestId("login-error"))
                    .ToHaveTextAsync("Incorrect username or password.");

                Assert.DoesNotContain(WrongPassword, page.Url);
                Assert.DoesNotContain(host.AdminUsername, page.Url);

                await Expect(page.GetByTestId("login-password"))
                    .ToHaveValueAsync("");
            });

    [Fact]
    public Task HostileReturnUrl_EndsAtHome() =>
        RunAnonymousHostAsync(E2EScenario.Empty,
            Viewport.Desktop,
            "/login?returnUrl=//evil.example/",
            async (session, host) =>
            {
                var page = session.Page;

                await SubmitLoginAsync(page, host.AdminUsername, host.AdminPassword);

                await page.WaitForURLAsync(Absolute(host, AppRoutes.Home));
                await session.WaitForInteractiveAsync();

                Assert.Equal(new Uri(host.BaseAddress, AppRoutes.Home).ToString(), page.Url);
            });

    [Fact]
    public Task SignOut_ReturnsToLoginAndBackShowsNoData() =>
        RunHostAsync(E2EScenario.Populated,
            Viewport.Desktop,
            AppRoutes.Ranking,
            async (session, _) =>
            {
                var page = session.Page;

                // Leaving the page beacons the circuit's disconnect, which the ended session no longer authorizes.
                session.ExpectStatusCode(401);

                await Expect(page.GetByTestId("ranking-snapshot-table"))
                    .ToContainTextAsync("Silent Foundry");

                await page
                    .GetByTestId("sign-out")
                    .ClickAsync();

                await page.WaitForURLAsync(LoginUrl());

                await page.GoBackAsync();

                await Expect(page.GetByTestId("login-submit"))
                    .ToBeVisibleAsync();

                Assert.Matches(LoginUrl(), page.Url);

                await Expect(page.Locator("body"))
                    .Not
                    .ToContainTextAsync("Silent Foundry");
            });

    [Fact]
    public Task SignOutButton_FitsMobileViewport() =>
        RunHostAsync(E2EScenario.Empty,
            Viewport.Mobile,
            AppRoutes.Home,
            async (session, _) =>
            {
                var page = session.Page;
                var signOut = page.GetByTestId("sign-out");

                await Expect(signOut)
                    .ToBeVisibleAsync();

                await Expect(signOut)
                    .ToHaveAccessibleNameAsync("Sign out");

                var box = await signOut.BoundingBoxAsync();

                Assert.NotNull(box);
                Assert.True(box.X >= 0, $"The sign-out button starts at {box.X}.");
                Assert.True(box.X + box.Width <= 390, $"The sign-out button ends at {box.X + box.Width}.");

                var overflow = await page.EvaluateAsync<bool>(
                    "() => document.documentElement.scrollWidth > document.documentElement.clientWidth");

                Assert.False(overflow, "The app bar pushes the page wider than the viewport.");
            });

    [Fact]
    public Task RevokedSession_DeleteClickDoesNothingAndRedirects() =>
        RunHostAsync(E2EScenario.Populated,
            Viewport.Desktop,
            AppRoutes.Ranking,
            async (session, host) =>
            {
                var page = session.Page;
                var radarr = Assert.IsType<FakeRadarrClient>(host.Services.GetRequiredService<IRadarrClient>());
                var confirmations = CountConfirmations(page);
                session.ExpectStatusCode(401);

                var delete = page.GetByRole(AriaRole.Button,
                    new()
                    {
                        Name = MovieDeleteButton,
                        Exact = true,
                    });

                await Expect(delete)
                    .ToBeVisibleAsync();

                await SignOutElsewhereAsync(host);
                await delete.ClickAsync();

                await page.WaitForURLAsync(LoginUrl());

                Assert.Equal(0, confirmations.Count);
                Assert.Empty(radarr.DeletedMovieIds);
                Assert.Empty(await ReadAuditTrailAsync(host));
                Assert.Matches(LoginWithReturnUrl(), page.Url);
            });

    [Fact]
    public Task RevokedSession_TvDeleteClickDoesNothingAndRedirects() =>
        RunHostAsync(E2EScenario.Populated,
            Viewport.Desktop,
            AppRoutes.TvRanking,
            async (session, host) =>
            {
                var page = session.Page;
                var sonarr = Assert.IsType<FakeSonarrClient>(host.Services.GetRequiredService<ISonarrClient>());
                var confirmations = CountConfirmations(page);
                session.ExpectStatusCode(401);

                var delete = TvDeleteButton(page);

                await Expect(delete)
                    .ToBeVisibleAsync();

                await SignOutElsewhereAsync(host);
                await delete.ClickAsync();

                await page.WaitForURLAsync(LoginUrl());

                Assert.Equal(0, confirmations.Count);
                Assert.Empty(sonarr.DeletedSeriesIds);
                Assert.Empty(await ReadAuditTrailAsync(host));
            });

    [Fact]
    public Task RevokedSession_IdleTabRedirectsWithinRevalidation() =>
        RunHostAsync(E2EScenario.Empty,
            Viewport.Desktop,
            AppRoutes.Status,
            async (session, host) =>
            {
                var page = session.Page;
                session.ExpectStatusCode(401);

                await SignOutElsewhereAsync(host);

                // The revalidation interval is 30 seconds. Nothing touches the page until then.
                await page.WaitForURLAsync(LoginUrl(),
                    new()
                    {
                        Timeout = 45_000,
                    });

                await Expect(page.GetByTestId("login-submit"))
                    .ToBeVisibleAsync();
            });

    [Fact]
    public Task ExpiredSession_ClickRedirects()
    {
        var time = new ManualTimeProvider();

        return RunHostAsync(E2EScenario.Populated,
            Viewport.Desktop,
            AppRoutes.Ranking,
            async (session, host) =>
            {
                var page = session.Page;
                var radarr = Assert.IsType<FakeRadarrClient>(host.Services.GetRequiredService<IRadarrClient>());
                var confirmations = CountConfirmations(page);
                session.ExpectStatusCode(401);

                var delete = page.GetByRole(AriaRole.Button,
                    new()
                    {
                        Name = MovieDeleteButton,
                        Exact = true,
                    });

                await Expect(delete)
                    .ToBeVisibleAsync();

                time.Advance(AdminSessions.Lifetime + TimeSpan.FromMinutes(1));
                await delete.ClickAsync();

                await page.WaitForURLAsync(LoginUrl());

                Assert.Equal(0, confirmations.Count);
                Assert.Empty(radarr.DeletedMovieIds);
                Assert.Empty(await ReadAuditTrailAsync(host));
            },
            new()
            {
                TimeProvider = time,
            });
    }

    [Fact]
    public Task SessionEndedDuringDroppedConnection_ReloadsToLogin() =>
        RunHostAsync(E2EScenario.Empty,
            Viewport.Desktop,
            AppRoutes.Status,
            async (session, host) =>
            {
                var page = session.Page;
                session.ExpectStatusCode(401);
                session.ExpectRequestFailure("/_blazor");
                session.ExpectRequestFailure(AppRoutes.Status);

                // The retry and failed states can both trigger a reload, and the second aborts the first.
                session.ExpectRequestFailure(AppRoutes.Login);
                session.ExpectConsoleError("WebSocket");
                session.ExpectConsoleError("Connection disconnected");
                session.ExpectConsoleError("Failed to complete negotiation");
                session.ExpectConsoleError("Failed to start the connection");
                session.ExpectConsoleError("ERR_INTERNET_DISCONNECTED");

                await page.Context.SetOfflineAsync(true);

                // Chromium keeps an open socket alive when it goes offline, so the socket is closed by hand.
                await page.EvaluateAsync("() => globalThis.__cleanarrSockets.forEach(socket => socket.close())");

                await Expect(page.Locator("dialog#components-reconnect-modal[open]"))
                    .ToBeVisibleAsync();

                await SignOutElsewhereAsync(host);
                await page.Context.SetOfflineAsync(false);

                await page.WaitForURLAsync(LoginUrl(),
                    new()
                    {
                        // Reconnect retries back off, and this must beat the 30 second revalidation of a live circuit.
                        Timeout = 25_000,
                    });

                await Expect(page.GetByTestId("login-submit"))
                    .ToBeVisibleAsync();
            },
            beforeNavigation: TrackSocketsAsync);

    [Fact]
    public Task PausedCircuit_AfterRevocation_CannotResume() =>
        RunHostAsync(E2EScenario.Empty,
            Viewport.Desktop,
            AppRoutes.Status,
            async (session, host) =>
            {
                var page = session.Page;
                session.ExpectStatusCode(401);
                session.ExpectConsoleError("Failed to complete negotiation");
                session.ExpectConsoleError("Failed to start the connection");
                session.ExpectConsoleError("Unauthorized");

                Assert.True(await page.EvaluateAsync<bool>("() => Blazor.pauseCircuit()"));

                await SignOutElsewhereAsync(host);

                var resumed = await page.EvaluateAsync<bool>(
                    "() => Blazor.resumeCircuit().catch(() => false)");

                Assert.False(resumed);

                await page.ReloadAsync();

                Assert.Matches(LoginUrl(), page.Url);
            });

    [Fact]
    public Task SecondTabLogin_StaleTabSubmitSucceeds() =>
        RunAnonymousHostAsync(E2EScenario.Empty,
            Viewport.Desktop,
            AppRoutes.Login,
            async (session, host) =>
            {
                var staleTab = session.Page;
                var secondTab = await staleTab.Context.NewPageAsync();

                await secondTab.GotoAsync(AppRoutes.Login);
                await SubmitLoginAsync(secondTab, host.AdminUsername, host.AdminPassword);
                await secondTab.WaitForURLAsync(Absolute(host, AppRoutes.Home));
                await secondTab.CloseAsync();

                await SubmitLoginAsync(staleTab, host.AdminUsername, host.AdminPassword);

                await staleTab.WaitForURLAsync(Absolute(host, AppRoutes.Home));
                await session.WaitForInteractiveAsync();

                await Expect(staleTab.GetByTestId("sign-out"))
                    .ToBeVisibleAsync();
            });

    [GeneratedRegex(@"/login(\?|$)")]
    private static partial Regex LoginUrl();

    [GeneratedRegex(@"/login\?returnUrl=%2F")]
    private static partial Regex LoginWithReturnUrl();

    private static string Absolute(CleanarrE2EHost host, string route) =>
        new Uri(host.BaseAddress, route).ToString();

    private static ILocator TvDeleteButton(IPage page) =>
        page
            .GetByTestId("tv-ranking-snapshot-table")
            .Locator("tr")
            .Filter(new()
            {
                Has = page.Locator("[aria-controls=\"tv-series-details-100002\"]"),
            })
            .GetByTestId("delete-ranking-series");

    private static async Task SubmitLoginAsync(IPage page, string username, string password)
    {
        await page
            .GetByTestId("login-username")
            .FillAsync(username);

        await page
            .GetByTestId("login-password")
            .FillAsync(password);

        await page
            .GetByTestId("login-submit")
            .ClickAsync();
    }

    /// <summary>Loads <paramref name="route" /> again with listeners attached, and proves no circuit was attempted.</summary>
    private static async Task AssertStaticAsync(PageSession session, string route, string heading)
    {
        var page = session.Page;
        var sockets = 0;
        var hubRequests = 0;

        page.WebSocket += (_, _) => Interlocked.Increment(ref sockets);

        page.Request += (_, request) =>
        {
            if (request.Url.Contains("/_blazor", StringComparison.OrdinalIgnoreCase))
                Interlocked.Increment(ref hubRequests);
        };

        await session.GotoStaticAsync(route);
        await page.WaitForLoadStateAsync(LoadState.NetworkIdle);

        await Expect(Ui.Heading(page, heading))
            .ToBeVisibleAsync();

        Assert.Equal(0, sockets);
        Assert.Equal(0, hubRequests);
    }

    private static ConfirmationCounter CountConfirmations(IPage page)
    {
        var counter = new ConfirmationCounter();

        page.Dialog += async (_, dialog) =>
        {
            counter.Increment();
            await dialog.AcceptAsync();
        };

        return counter;
    }

    private static async Task<IReadOnlyList<DeletionAuditEntry>> ReadAuditTrailAsync(CleanarrE2EHost host)
    {
        await using var scope = host.Services.CreateAsyncScope();

        return await scope
            .ServiceProvider
            .GetRequiredService<IDeletionAuditHistory>()
            .GetRecentAsync(50);
    }

    /// <summary>Records every WebSocket the page opens, so a test can drop one the way a failed network would.</summary>
    private static Task TrackSocketsAsync(IPage page) =>
        page.AddInitScriptAsync("""
            globalThis.__cleanarrSockets = [];
            const NativeWebSocket = globalThis.WebSocket;
            globalThis.WebSocket = class extends NativeWebSocket {
                constructor(...args) {
                    super(...args);
                    globalThis.__cleanarrSockets.push(this);
                }
            };
            """);

    /// <summary>Signs out through the real sign-out control in another browser context with the same session.</summary>
    private async Task SignOutElsewhereAsync(CleanarrE2EHost host)
    {
        var context = await fixture.Browser.NewContextAsync(new()
        {
            BaseURL = host.BaseAddress.ToString(),
            StorageState = await AdminSession.GetStorageStateAsync(fixture.Browser, host),
        });

        try
        {
            var page = await context.NewPageAsync();

            await page.GotoAsync(AppRoutes.Home);

            await page
                .GetByTestId("sign-out")
                .ClickAsync();

            await page.WaitForURLAsync(LoginUrl());
        }
        finally
        {
            await context.CloseAsync();
        }
    }

    private async Task RunHostAsync(
        E2EScenario scenario,
        Viewport viewport,
        string route,
        Func<PageSession, CleanarrE2EHost, Task> body,
        E2EHostOptions? options = null,
        Func<IPage, Task>? beforeNavigation = null,
        [CallerMemberName] string testName = "")
    {
        await using var host = await fixture.StartHostAsync(scenario, options);

        await RunAsync(fixture.Browser,
            host.Host,
            viewport,
            route,
            session => body(session, host.Host),
            testName,
            beforeNavigation);
    }

    private async Task RunAnonymousHostAsync(
        E2EScenario scenario,
        Viewport viewport,
        string route,
        Func<PageSession, CleanarrE2EHost, Task> body,
        [CallerMemberName] string testName = "")
    {
        await using var host = await fixture.StartHostAsync(scenario);

        await RunAnonymousAsync(fixture.Browser,
            host.Host,
            viewport,
            route,
            session => body(session, host.Host),
            testName);
    }

    private sealed class ConfirmationCounter
    {
        private int _count;

        public int Count => Volatile.Read(ref _count);

        public void Increment() =>
            Interlocked.Increment(ref _count);
    }
}
