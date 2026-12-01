namespace Cleanarr.E2E.Tests.Infrastructure;

/// <summary>The application routes the browser suite covers.</summary>
public static class AppRoutes
{
    /// <summary>The overview/home page.</summary>
    public const string Home = "/";

    /// <summary>The independent service-status page.</summary>
    public const string Status = "/status";

    /// <summary>The Radarr movie inventory page.</summary>
    public const string Radarr = "/radarr";

    /// <summary>The cleanup ranking page.</summary>
    public const string Ranking = "/ranking/movies";

    /// <summary>The ranking settings (scoring policy and protection rules) page.</summary>
    public const string RankingSettings = "/ranking/movies/settings";

    public const string LegacyRanking = "/ranking";
    public const string LegacyRankingSettings = "/ranking/settings";
    public const string TvRanking = "/ranking/tv";
    public const string TvRankingSettings = "/ranking/tv/settings";

    /// <summary>The deletion audit trail and its Needs review section.</summary>
    public const string DeletionHistory = "/deletions";

    /// <summary>The automation overview, its library cards and run history.</summary>
    public const string Automation = "/automation";

    /// <summary>The movie automation policy page.</summary>
    public const string AutomationMovieSettings = "/automation/settings/movies";

    /// <summary>The TV automation policy page.</summary>
    public const string AutomationTvSettings = "/automation/settings/tv";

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
        Radarr,
        Ranking,
        RankingSettings,
        LegacyRanking,
        LegacyRankingSettings,
        TvRanking,
        TvRankingSettings,
        DeletionHistory,
        Automation,
        AutomationMovieSettings,
        AutomationTvSettings,
        AutomationUnknownRun,
        Unknown,
    ];

    /// <summary>The document title each route is expected to publish.</summary>
    public static string GetExpectedTitle(string route) =>
        route switch
        {
            Home => "Overview",
            Status => "Service status",
            Radarr => "Radarr",
            Ranking or LegacyRanking => "Movie ranking",
            RankingSettings or LegacyRankingSettings => "Movie ranking settings",
            TvRanking => "TV ranking",
            TvRankingSettings => "TV ranking settings",
            DeletionHistory => "Deletion history",
            Automation => "Automation",
            AutomationMovieSettings => "Movie automation settings",
            AutomationTvSettings => "TV automation settings",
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
            Radarr => "Radarr movies",
            Ranking or LegacyRanking => "Movie ranking",
            RankingSettings or LegacyRankingSettings => "Movie ranking settings",
            TvRanking => "TV ranking",
            TvRankingSettings => "TV ranking settings",
            DeletionHistory => "Deletion history",
            Automation => "Automation",
            AutomationMovieSettings => "Movie automation settings",
            AutomationTvSettings => "TV automation settings",
            AutomationUnknownRun => "Automation run",
            Unknown => "Page not found",
            _ => throw new ArgumentOutOfRangeException(nameof(route), route, "Unknown route."),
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
