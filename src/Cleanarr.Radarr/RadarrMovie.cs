namespace Cleanarr.Radarr;

public sealed class RadarrMovie
{
    [JsonRequired]
    [JsonPropertyName("title")]
    public string Title { get; init; } = string.Empty;

    [JsonPropertyName("originalTitle")]
    public string? OriginalTitle { get; init; }

    [JsonPropertyName("originalLanguage")]
    public RadarrLanguage? OriginalLanguage { get; init; }

    [JsonPropertyName("alternateTitles")]
    public IReadOnlyList<RadarrAlternateTitle> AlternateTitles { get; init; } = [];

    [JsonPropertyName("sortTitle")]
    public string? SortTitle { get; init; }

    [JsonPropertyName("sizeOnDisk")]
    public long? SizeOnDisk { get; init; }

    [JsonPropertyName("status")]
    public string? Status { get; init; }

    [JsonPropertyName("overview")]
    public string? Overview { get; init; }

    [JsonPropertyName("inCinemas")]
    public DateTimeOffset? InCinemas { get; init; }

    [JsonPropertyName("physicalRelease")]
    public DateTimeOffset? PhysicalRelease { get; init; }

    [JsonPropertyName("digitalRelease")]
    public DateTimeOffset? DigitalRelease { get; init; }

    [JsonPropertyName("releaseDate")]
    public DateTimeOffset? ReleaseDate { get; init; }

    [JsonPropertyName("images")]
    public IReadOnlyList<RadarrImage> Images { get; init; } = [];

    [JsonPropertyName("website")]
    public string? Website { get; init; }

    [JsonPropertyName("year")]
    public int Year { get; init; }

    [JsonPropertyName("youTubeTrailerId")]
    public string? YouTubeTrailerId { get; init; }

    [JsonPropertyName("studio")]
    public string? Studio { get; init; }

    [JsonPropertyName("path")]
    public string? Path { get; init; }

    [JsonPropertyName("qualityProfileId")]
    public int QualityProfileId { get; init; }

    [JsonPropertyName("hasFile")]
    public bool HasFile { get; init; }

    [JsonPropertyName("movieFileId")]
    public int? MovieFileId { get; init; }

    [JsonPropertyName("monitored")]
    public bool Monitored { get; init; }

    [JsonPropertyName("minimumAvailability")]
    public string? MinimumAvailability { get; init; }

    [JsonPropertyName("isAvailable")]
    public bool IsAvailable { get; init; }

    [JsonPropertyName("folderName")]
    public string? FolderName { get; init; }

    [JsonPropertyName("runtime")]
    public int Runtime { get; init; }

    [JsonPropertyName("cleanTitle")]
    public string? CleanTitle { get; init; }

    [JsonPropertyName("imdbId")]
    public string? ImdbId { get; init; }

    [JsonPropertyName("tmdbId")]
    public int TmdbId { get; init; }

    [JsonPropertyName("titleSlug")]
    public string? TitleSlug { get; init; }

    [JsonPropertyName("rootFolderPath")]
    public string? RootFolderPath { get; init; }

    [JsonPropertyName("certification")]
    public string? Certification { get; init; }

    [JsonPropertyName("genres")]
    public IReadOnlyList<string> Genres { get; init; } = [];

    [JsonPropertyName("keywords")]
    public IReadOnlyList<string> Keywords { get; init; } = [];

    [JsonPropertyName("tags")]
    public IReadOnlyList<int> Tags { get; init; } = [];

    [JsonPropertyName("added")]
    public DateTimeOffset? Added { get; init; }

    [JsonPropertyName("ratings")]
    public RadarrRatings? Ratings { get; init; }

    [JsonPropertyName("movieFile")]
    public RadarrMovieFile? MovieFile { get; init; }

    [JsonPropertyName("collection")]
    public RadarrCollection? Collection { get; init; }

    [JsonPropertyName("popularity")]
    public decimal Popularity { get; init; }

    [JsonPropertyName("statistics")]
    public RadarrMovieStatistics? Statistics { get; init; }

    [JsonRequired]
    [JsonPropertyName("id")]
    public int Id { get; init; }
}

public sealed class RadarrLanguage
{
    public int Id { get; init; }

    public string? Name { get; init; }
}

public sealed class RadarrAlternateTitle
{
    public string? SourceType { get; init; }

    public int MovieMetadataId { get; init; }

    public string? Title { get; init; }

    public int Id { get; init; }
}

public sealed class RadarrImage
{
    public string? CoverType { get; init; }

    public string? Url { get; init; }

    public string? RemoteUrl { get; init; }
}

public sealed class RadarrRatings
{
    public RadarrRating? Imdb { get; init; }

    public RadarrRating? Tmdb { get; init; }

    public RadarrRating? Metacritic { get; init; }

    public RadarrRating? RottenTomatoes { get; init; }

    public RadarrRating? Trakt { get; init; }
}

public sealed class RadarrRating
{
    public int Votes { get; init; }

    public decimal Value { get; init; }

    public string? Type { get; init; }
}

public sealed class RadarrMovieFile
{
    public int MovieId { get; init; }

    public string? RelativePath { get; init; }

    public string? Path { get; init; }

    public long Size { get; init; }

    /// <summary>When Radarr imported this file; null when Radarr did not report it.</summary>
    public DateTimeOffset? DateAdded { get; init; }

    public string? SceneName { get; init; }

    public string? ReleaseGroup { get; init; }

    public string? Edition { get; init; }

    public IReadOnlyList<RadarrLanguage> Languages { get; init; } = [];

    public RadarrQualityModel? Quality { get; init; }

    public int IndexerFlags { get; init; }

    public bool QualityCutoffNotMet { get; init; }

    public int Id { get; init; }
}

public sealed class RadarrQualityModel
{
    public RadarrQuality? Quality { get; init; }

    public RadarrQualityRevision? Revision { get; init; }
}

public sealed class RadarrQuality
{
    public int Id { get; init; }

    public string? Name { get; init; }

    public string? Source { get; init; }

    public int Resolution { get; init; }

    public string? Modifier { get; init; }
}

public sealed class RadarrQualityRevision
{
    public int Version { get; init; }

    public int Real { get; init; }

    public bool IsRepack { get; init; }
}

public sealed class RadarrCollection
{
    public string? Title { get; init; }

    public int TmdbId { get; init; }
}

public sealed class RadarrMovieStatistics
{
    public int MovieFileCount { get; init; }

    public long SizeOnDisk { get; init; }

    public IReadOnlyList<string> ReleaseGroups { get; init; } = [];
}
