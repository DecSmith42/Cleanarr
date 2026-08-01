using Cleanarr.E2E.Tests.Infrastructure;

namespace Cleanarr.E2E.Tests.Tests;

/// <summary>The route x viewport matrix every scenario is rendered at.</summary>
public static class RouteMatrix
{
    /// <summary>Every covered route at both the desktop and mobile Chromium viewports.</summary>
    public static TheoryData<string, Viewport> All
    {
        get
        {
            var data = new TheoryData<string, Viewport>();

            foreach (var route in AppRoutes.All)
            {
                data.Add(route, Viewport.Desktop);
                data.Add(route, Viewport.Mobile);
            }

            return data;
        }
    }
}
