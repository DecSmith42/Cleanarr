using Cleanarr.Application.Automation;

namespace Cleanarr.Components.Settings;

/// <summary>
///     The routes of the tabbed settings page, and the redirects that keep the old settings routes working. Each tab
///     has its own route, so a link or a reload opens the same tab.
/// </summary>
public static class SettingsRoutes
{
    /// <summary>The settings page. It opens the movie ranking tab.</summary>
    public const string Root = "/settings";

    /// <summary>The movie ranking tab: scoring policy and protection rules.</summary>
    public const string MovieRanking = "/settings/movies";

    /// <summary>The TV ranking tab: TV policy, normalization caps, season candidates and protection rules.</summary>
    public const string TvRanking = "/settings/tv";

    /// <summary>The movie automation policy tab.</summary>
    public const string MovieAutomation = "/settings/automation/movies";

    /// <summary>The TV automation policy tab.</summary>
    public const string TvAutomation = "/settings/automation/tv";

    /// <summary>The notifications tab: channel status, event switches, test send and delivery history.</summary>
    public const string Notifications = "/settings/notifications";

    /// <summary>Each route of the former separate settings pages, and the tab it now redirects to.</summary>
    public static IReadOnlyDictionary<string, string> LegacyRedirects { get; } = new Dictionary<string, string>
    {
        ["/ranking/settings"] = MovieRanking,
        ["/ranking/movies/settings"] = MovieRanking,
        ["/ranking/tv/settings"] = TvRanking,
        ["/automation/settings/movies"] = MovieAutomation,
        ["/automation/settings/tv"] = TvAutomation,
    };

    /// <summary>The automation tab for <paramref name="library" />.</summary>
    public static string Automation(AutomationLibrary library) =>
        library == AutomationLibrary.Television
            ? TvAutomation
            : MovieAutomation;

    /// <summary>
    ///     Maps a <c>GET</c> for each old settings route that redirects to its tab. A server redirect keeps the
    ///     <c>Location</c> header path-relative, which a component's <c>NavigateTo</c> during static rendering would not.
    ///     The endpoints stay under the fallback authorization policy, so an anonymous request is sent to sign-in
    ///     first, with the old route as its return URL.
    /// </summary>
    public static IEndpointRouteBuilder MapCleanarrLegacySettingsRedirects(this IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);

        foreach (var (legacy, target) in LegacyRedirects)
            endpoints.MapGet(legacy, () => Results.Redirect(target));

        return endpoints;
    }
}
