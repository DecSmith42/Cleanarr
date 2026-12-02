using System.Text.RegularExpressions;
using Cleanarr.E2E.Tests.Infrastructure;
using static Microsoft.Playwright.Assertions;

namespace Cleanarr.E2E.Tests.Tests;

/// <summary>
///     Renders every route at both viewports for one scenario and captures a full review artifact set
///     (screenshot, HTML, console, page errors, request failures, trace, manifest) for each. The
///     assertions stay deliberately structural - title, primary heading, and a usable application bar -
///     because the strongest signal in these tests is the harness's own failure policy: any unexpected
///     console error, uncaught page error, failed request, failed static asset, or broken Blazor circuit
///     fails the test.
/// </summary>
/// <typeparam name="TFixture">The scenario fixture supplying the seeded host.</typeparam>
public abstract class RouteRenderingTests<TFixture> : ScenarioTestBase<TFixture>
    where TFixture : ScenarioFixture
{
    /// <summary>Creates the test class for <paramref name="fixture" />.</summary>
    protected RouteRenderingTests(TFixture fixture) : base(fixture) { }

    /// <summary>Renders <paramref name="route" /> at <paramref name="viewport" /> and captures artifacts.</summary>
    [Theory]
    [MemberData(nameof(RouteMatrix.All), MemberType = typeof(RouteMatrix))]
    public Task Route_RendersWithoutBrowserErrors(string route, Viewport viewport) =>
        RunAsync(viewport,
            route,
            async session =>
            {
                // The unknown route is served by ASP.NET Core's status-code re-execution, so the document
                // legitimately carries a 404 while rendering the application's not-found page.
                if (route == AppRoutes.Unknown)
                    session.ExpectStatusCode(404);

                // An old settings route redirects to its tab, so the browser must end on the tab route.
                await Expect(session.Page)
                    .ToHaveURLAsync(new Regex($"{Regex.Escape(AppRoutes.GetFinalRoute(route))}$"));

                await Expect(session.Page)
                    .ToHaveTitleAsync(AppRoutes.GetExpectedTitle(route));

                await Expect(Ui.Heading(session.Page, AppRoutes.GetExpectedHeading(route)))
                    .ToBeVisibleAsync();

                await Expect(Ui.DrawerToggle(session.Page))
                    .ToBeVisibleAsync();
            });
}

/// <inheritdoc />
[Collection(Collections.Populated)]
public sealed class PopulatedRouteRenderingTests(PopulatedScenarioFixture fixture)
    : RouteRenderingTests<PopulatedScenarioFixture>(fixture);

/// <inheritdoc />
[Collection(Collections.Empty)]
public sealed class EmptyRouteRenderingTests(EmptyScenarioFixture fixture)
    : RouteRenderingTests<EmptyScenarioFixture>(fixture);

/// <inheritdoc />
[Collection(Collections.ProtectedIncomplete)]
public sealed class ProtectedIncompleteRouteRenderingTests(ProtectedIncompleteScenarioFixture fixture)
    : RouteRenderingTests<ProtectedIncompleteScenarioFixture>(fixture);

/// <inheritdoc />
[Collection(Collections.IntegrationErrors)]
public sealed class IntegrationErrorsRouteRenderingTests(IntegrationErrorsScenarioFixture fixture)
    : RouteRenderingTests<IntegrationErrorsScenarioFixture>(fixture);

/// <inheritdoc />
[Collection(Collections.Loading)]
public sealed class LoadingRouteRenderingTests(LoadingScenarioFixture fixture)
    : RouteRenderingTests<LoadingScenarioFixture>(fixture);

/// <inheritdoc />
[Collection(Collections.Automation)]
public sealed class AutomationRouteRenderingTests(AutomationScenarioFixture fixture)
    : RouteRenderingTests<AutomationScenarioFixture>(fixture);

/// <inheritdoc />
[Collection(Collections.MultiVolume)]
public sealed class MultiVolumeRouteRenderingTests(MultiVolumeScenarioFixture fixture)
    : RouteRenderingTests<MultiVolumeScenarioFixture>(fixture);
