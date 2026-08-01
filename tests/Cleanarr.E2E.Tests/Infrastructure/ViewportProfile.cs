using Microsoft.Playwright;

namespace Cleanarr.E2E.Tests.Infrastructure;

/// <summary>The two Chromium form factors every route is reviewed at.</summary>
public enum Viewport
{
    /// <summary>Desktop Chromium, 1440 x 1000.</summary>
    Desktop,

    /// <summary>Mobile Chromium, 390 x 844, with mobile/touch emulation enabled.</summary>
    Mobile,
}

/// <summary>
///     Builds fully explicit, deterministic browser-context options for a viewport. Locale, timezone,
///     colour scheme, reduced motion, forced colours, and device scale factor are all pinned so a
///     screenshot only changes when the UI actually changes - never because of the host machine's
///     regional settings or accessibility preferences.
/// </summary>
internal static class ViewportProfile
{
    /// <summary>The stable, filesystem-safe artifact name for <paramref name="viewport" />.</summary>
    public static string GetName(Viewport viewport) =>
        viewport switch
        {
            Viewport.Desktop => "desktop",
            Viewport.Mobile => "mobile",
            _ => throw new ArgumentOutOfRangeException(nameof(viewport), viewport, "Unknown viewport."),
        };

    /// <summary>Creates the context options for <paramref name="viewport" /> against <paramref name="baseAddress" />.</summary>
    public static BrowserNewContextOptions CreateContextOptions(Viewport viewport, Uri baseAddress)
    {
        var options = new BrowserNewContextOptions
        {
            BaseURL = baseAddress.ToString(),
            Locale = "en-US",
            TimezoneId = "UTC",
            ColorScheme = ColorScheme.Light,
            ReducedMotion = ReducedMotion.Reduce,
            ForcedColors = ForcedColors.None,
            DeviceScaleFactor = 1,
            JavaScriptEnabled = true,
            AcceptDownloads = false,
            // Loopback HTTP only: an unexpected redirect to HTTPS must fail the test rather than be
            // silently accepted with a development certificate.
            IgnoreHTTPSErrors = false,
            ServiceWorkers = ServiceWorkerPolicy.Block,
        };

        switch (viewport)
        {
            case Viewport.Desktop:
                options.ViewportSize = new()
                {
                    Width = 1440,
                    Height = 1000,
                };

                options.IsMobile = false;
                options.HasTouch = false;

                break;

            case Viewport.Mobile:
                options.ViewportSize = new()
                {
                    Width = 390,
                    Height = 844,
                };

                options.IsMobile = true;
                options.HasTouch = true;

                break;

            default:
                throw new ArgumentOutOfRangeException(nameof(viewport), viewport, "Unknown viewport.");
        }

        return options;
    }
}
