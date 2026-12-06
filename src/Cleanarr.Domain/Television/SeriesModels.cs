namespace Cleanarr.Domain.Television;

public enum SeriesLifecycle
{
    Unknown,
    Continuing,
    Ended,
    Upcoming,
    Deleted,
}

public enum SeriesCreditRole
{
    Creator,
    Cast,
    Director,
    Writer,
    OtherCrew,
}

public enum SeriesProtectionKind
{
    Series,
    Manual,
    Person,
    Company,
    SonarrTag,

    /// <summary>
    ///     One season of a series, by series TVDb ID and Sonarr season number. It vetoes that season and every
    ///     whole-series deletion of its series. Appended last, so the ordinal cast from the application enum holds.
    /// </summary>
    Season,
}

public sealed record SeriesIdentity(int SonarrId, int? TvdbId, int? TmdbId, string? ImdbId);

public sealed record SeriesPersonCredit(int PersonId, string Name, SeriesCreditRole Role);

public sealed record SeriesCompany(int CompanyId, string Name);

public sealed record SeriesFinding(string Code, string Message);

/// <summary>One episode file of a series.</summary>
/// <param name="FileId">Sonarr's episode file ID.</param>
/// <param name="SizeBytes">The file's size in bytes.</param>
/// <param name="AddedUtc">When Sonarr imported the file, or null when unknown.</param>
/// <param name="SeasonNumber">
///     Sonarr's season number for the file, used only to cross-check the seasons of the episodes that reference it.
///     Null when Sonarr did not report one.
/// </param>
public sealed record SeriesFile(int FileId, long SizeBytes, DateTimeOffset? AddedUtc, int? SeasonNumber = null);

public sealed record SeriesEpisode(
    int EpisodeId,
    int SeasonNumber,
    int EpisodeNumber,
    DateTimeOffset? AirDateUtc,
    int? FileId
);

public sealed record SeriesWatchAggregate(
    int EpisodePlays,
    int DistinctViewers,
    DateTimeOffset? LastWatchedUtc,
    DateTimeOffset WindowStartUtc,
    DateTimeOffset AsOfUtc
);

/// <summary>An active TV protection rule.</summary>
/// <param name="Id">The rule ID.</param>
/// <param name="Kind">What the rule matches.</param>
/// <param name="ExternalId">
///     The TVDb ID for Series and Season (the series TVDb ID), the Sonarr ID for Manual, the TMDb ID for Person and
///     Company, or the Sonarr tag ID.
/// </param>
/// <param name="Role">The credit role of a Person rule; null for every other kind.</param>
/// <param name="Label">The display label, used as the finding message.</param>
/// <param name="SeasonNumber">The Sonarr season number of a Season rule; null for every other kind.</param>
public sealed record SeriesProtectionRule(
    Guid Id,
    SeriesProtectionKind Kind,
    int ExternalId,
    SeriesCreditRole? Role,
    string Label,
    int? SeasonNumber = null
);

public sealed record SeriesRecommendationCandidate(
    int SonarrId,
    double Score,
    long StoredBytes,
    bool IsEligible,
    bool IsProtected
);

public sealed record SeriesScoringInput
{
    public required SeriesIdentity Identity { get; init; }

    public required string Title { get; init; }

    public int Year { get; init; }

    public SeriesLifecycle Lifecycle { get; init; }

    /// <summary>
    ///     Sonarr's series type (<c>standard</c>, <c>daily</c> or <c>anime</c>), unvalidated. Only season candidates
    ///     read it; whole-series ranking never does.
    /// </summary>
    public string? SeriesType { get; init; }

    public DateTimeOffset? SeriesAddedUtc { get; init; }

    public IReadOnlyList<SeriesEpisode> Episodes { get; init; } = [];

    public IReadOnlyList<SeriesFile> Files { get; init; } = [];

    public bool InventoryComplete { get; init; }

    public bool IdentityResolved { get; init; }

    public DateTimeOffset InventoryAsOfUtc { get; init; }

    public SeriesWatchAggregate? Watch { get; init; }

    public double? AudienceRating { get; init; }

    public int? AudienceVotes { get; init; }

    public bool MetadataComplete { get; init; }

    public DateTimeOffset? MetadataAsOfUtc { get; init; }

    public IReadOnlyList<SeriesPersonCredit> Credits { get; init; } = [];

    public IReadOnlyList<SeriesCompany> Companies { get; init; } = [];

    public IReadOnlyList<int> Tags { get; init; } = [];

    public IReadOnlyList<SeriesFinding> SourceFindings { get; init; } = [];

    /// <summary>
    ///     The series' aggregate Seerr request history. Null means it was unavailable, incomplete, not gathered, or
    ///     unverifiable for this series, and must be handled conservatively when request protection is enabled.
    /// </summary>
    public RequestHistorySummary? Requests { get; init; }

    /// <summary>
    ///     Whether a Seerr request inside the request window has TVDb and TMDb TV identities that point at different
    ///     series, one of which is this one.
    /// </summary>
    public bool RequestIdentityConflict { get; init; }

    /// <summary>
    ///     Whether the series' Seerr requesters have played any of its episodes, as counts only (design 09). Null means
    ///     Seerr history, a user list needed for a requested series, watch activity, or a verifiable request match was
    ///     unavailable, or the requester rule is off; it is never the same as zero requesters.
    /// </summary>
    public RequesterWatchSummary? RequesterWatch { get; init; }

    public long StoredBytes =>
        Files
            .DistinctBy(f => f.FileId)
            .Sum(f => f.SizeBytes);

    public int StoredEpisodeCount => Episodes.Count(e => e.FileId is > 0);

    public DateTimeOffset? EffectiveAddedUtc =>
        SeriesAddedUtc is null || Files.Any(f => f.AddedUtc is null)
            ? null
            : Files
                .Select(f => f.AddedUtc)
                .Append(SeriesAddedUtc)
                .Max();

    public DateTimeOffset? LatestAiredUtc(DateTimeOffset now) =>
        Episodes
            .Where(e => e.AirDateUtc <= now)
            .Select(e => e.AirDateUtc)
            .Max();
}

public sealed record SeriesEvaluation
{
    public required SeriesScoringInput Input { get; init; }

    public required int PolicyVersion { get; init; }

    public required DateTimeOffset EvaluatedUtc { get; init; }

    public required IReadOnlyList<SeriesFinding> EligibilityFindings { get; init; }

    public required IReadOnlyList<SeriesFinding> ProtectionFindings { get; init; }

    public required IReadOnlyList<SeriesFinding> ScoringFindings { get; init; }

    public required IReadOnlyList<ScoreContribution> Contributions { get; init; }

    public double? TotalScore { get; init; }

    public bool IsEligible => EligibilityFindings.Count == 0;

    public bool IsProtected => ProtectionFindings.Count != 0;

    public bool CanRecommend => IsEligible && !IsProtected && TotalScore.HasValue && Input.StoredBytes > 0;
}
