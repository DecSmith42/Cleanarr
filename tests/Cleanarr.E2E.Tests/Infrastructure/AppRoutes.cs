namespace Cleanarr.E2E.Tests.Infrastructure;

/// <summary>The application routes the browser suite covers.</summary>
public static class AppRoutes
{
    /// <summary>The overview/home page.</summary>
    public const string Home = "/";

    /// <summary>The independent service-status page.</summary>
    public const string Status = "/status";

    /// <summary>The cleanup ranking page.</summary>
    public const string Ranking = "/ranking/movies";

    /// <summary>The tabbed settings page, which opens the movie ranking tab.</summary>
    public const string Settings = "/settings";

    /// <summary>The movie ranking settings tab (scoring policy and protection rules).</summary>
    public const string RankingSettings = "/settings/movies";

    public const string LegacyRanking = "/ranking";
    public const string TvRanking = "/ranking/tv";

    /// <summary>The read-only storage overview.</summary>
    public const string Storage = "/storage";

    /// <summary>The TV ranking settings tab.</summary>
    public const string TvRankingSettings = "/settings/tv";

    /// <summary>The old movie ranking settings alias, which redirects to <see cref="RankingSettings" />.</summary>
    public const string LegacyRankingSettings = "/ranking/settings";

    /// <summary>The old movie ranking settings page, which redirects to <see cref="RankingSettings" />.</summary>
    public const string LegacyMovieRankingSettings = "/ranking/movies/settings";

    /// <summary>The old TV ranking settings page, which redirects to <see cref="TvRankingSettings" />.</summary>
    public const string LegacyTvRankingSettings = "/ranking/tv/settings";

    /// <summary>The old movie automation settings page, which redirects to <see cref="AutomationMovieSettings" />.</summary>
    public const string LegacyAutomationMovieSettings = "/automation/settings/movies";

    /// <summary>The old TV automation settings page, which redirects to <see cref="AutomationTvSettings" />.</summary>
    public const string LegacyAutomationTvSettings = "/automation/settings/tv";

    /// <summary>The deletion audit trail and its Needs review section.</summary>
    public const string DeletionHistory = "/deletions";

    /// <summary>The automation overview, its library cards and run history.</summary>
    public const string Automation = "/automation";

    /// <summary>The movie automation policy tab.</summary>
    public const string AutomationMovieSettings = "/settings/automation/movies";

    /// <summary>The TV automation policy tab.</summary>
    public const string AutomationTvSettings = "/settings/automation/tv";

    /// <summary>The notifications tab.</summary>
    public const string NotificationSettings = "/settings/notifications";

    /// <summary>The run detail route for a run ID no scenario records, so it renders the not-found message.</summary>
    public const string AutomationUnknownRun = "/automation/runs/00000000-0000-0000-0000-000000000001";

    /// <summary>The detail route of one automation run.</summary>
    public static string AutomationRun(Guid runId) =>
        $"/automation/runs/{runId:D}";

    /// <summary>An intentionally unknown route, used to exercise the not-found experience.</summary>
    public const string Unknown = "/this-route-does-not-exist";

    /// <summary>The static sign-in page. It opens no circuit, so it stays out of the route-rendering matrix.</summary>
    public const string Login = "/login";

    /// <summary>Every route covered by the route-rendering matrix.</summary>
    public static IReadOnlyList<string> All { get; } =
    [
        Home,
        Status,
        Ranking,
        Settings,
        RankingSettings,
        LegacyRanking,
        LegacyRankingSettings,
        LegacyMovieRankingSettings,
        TvRanking,
        TvRankingSettings,
        LegacyTvRankingSettings,
        Storage,
        DeletionHistory,
        Automation,
        AutomationMovieSettings,
        AutomationTvSettings,
        NotificationSettings,
        LegacyAutomationMovieSettings,
        LegacyAutomationTvSettings,
        AutomationUnknownRun,
        Unknown,
    ];

    /// <summary>The document title each route is expected to publish.</summary>
    public static string GetExpectedTitle(string route) =>
        route switch
        {
            Home => "Overview",
            Status => "Service status",
            Ranking or LegacyRanking => "Movie ranking",
            Settings or RankingSettings or LegacyRankingSettings or LegacyMovieRankingSettings => "Movie ranking settings",
            TvRanking => "TV ranking",
            Storage => "Storage",
            TvRankingSettings or LegacyTvRankingSettings => "TV ranking settings",
            DeletionHistory => "Deletion history",
            Automation => "Automation",
            AutomationMovieSettings or LegacyAutomationMovieSettings => "Movie automation settings",
            AutomationTvSettings or LegacyAutomationTvSettings => "TV automation settings",
            NotificationSettings => "Notification settings",
            AutomationUnknownRun => "Automation run",
            Unknown => "Not found",
            _ => throw new ArgumentOutOfRangeException(nameof(route), route, "Unknown route."),
        };

    /// <summary>The primary page heading each route is expected to render.</summary>
    public static string GetExpectedHeading(string route) =>
        route switch
        {
            Home => "Your media library, under control.",
            Status => "Service status",
            Ranking or LegacyRanking => "Movie ranking",
            Settings or RankingSettings or LegacyRankingSettings or LegacyMovieRankingSettings => "Movie ranking settings",
            TvRanking => "TV ranking",
            Storage => "Storage",
            TvRankingSettings or LegacyTvRankingSettings => "TV ranking settings",
            DeletionHistory => "Deletion history",
            Automation => "Automation",
            AutomationMovieSettings or LegacyAutomationMovieSettings => "Movie automation settings",
            AutomationTvSettings or LegacyAutomationTvSettings => "TV automation settings",
            NotificationSettings => "Notification settings",
            AutomationUnknownRun => "Automation run",
            Unknown => "Page not found",
            _ => throw new ArgumentOutOfRangeException(nameof(route), route, "Unknown route."),
        };

    /// <summary>The route a browser ends on after loading <paramref name="route" />: an old settings route redirects to its tab.</summary>
    public static string GetFinalRoute(string route) =>
        route switch
        {
            LegacyRankingSettings or LegacyMovieRankingSettings => RankingSettings,
            LegacyTvRankingSettings => TvRankingSettings,
            LegacyAutomationMovieSettings => AutomationMovieSettings,
            LegacyAutomationTvSettings => AutomationTvSettings,
            _ => route,
        };

    /// <summary>A filesystem-safe artifact name for <paramref name="route" />.</summary>
    public static string GetArtifactName(string route)
    {
        if (route is Home)
            return "root";

        var trimmed = route.Trim('/');

        return string.IsNullOrEmpty(trimmed)
            ? "root"
            : trimmed.Replace('/', '-');
    }
}
