using Cleanarr.Application.Radarr;
using Cleanarr.Application.Storage;
using Cleanarr.Application.Television;
using Cleanarr.Application.Tests.Television;
using Cleanarr.Radarr;
using Cleanarr.Sonarr;

namespace Cleanarr.Application.Tests.Storage;

/// <summary>Radarr and Sonarr paths mapped to application-owned storage locations. Every path is a placeholder.</summary>
public sealed class StorageLocationMappingTests
{
    [Fact]
    public void Radarr_WithNoMovieFile_ReportsTheFolderAndNoFiles()
    {
        var location = RadarrMovieMapper.MapStorageLocation(new()
        {
            TmdbId = 1,
            Path = "/remote/movies/Sample Film A (2001)",
        });

        Assert.Equal("/remote/movies/Sample Film A (2001)", location.FolderPath);
        Assert.Empty(location.FilePaths);
    }

    [Fact]
    public void Radarr_WithAMovieFileWithoutAPath_KeepsTheNullFilePath()
    {
        var location = RadarrMovieMapper.MapStorageLocation(new()
        {
            TmdbId = 1,
            Path = "/remote/movies/Sample Film A (2001)",
            HasFile = true,
            MovieFile = new RadarrMovieFile(),
        });

        Assert.Equal([null], location.FilePaths);
    }

    [Fact]
    public void Radarr_WithAFolderAndAFilePath_ReportsBoth()
    {
        var location = RadarrMovieMapper.MapStorageLocation(new()
        {
            TmdbId = 1,
            Path = "/remote/movies/Sample Film A (2001)",
            HasFile = true,
            MovieFile = new RadarrMovieFile
            {
                Path = "/remote/movies/Sample Film A (2001)/a.mkv",
            },
        });

        Assert.Equal("/remote/movies/Sample Film A (2001)", location.FolderPath);
        Assert.Equal(["/remote/movies/Sample Film A (2001)/a.mkv"], location.FilePaths);
    }

    [Fact]
    public void Radarr_WithNoFolder_ReportsANullFolder() =>
        Assert.Null(RadarrMovieMapper
            .MapStorageLocation(new()
            {
                TmdbId = 1,
            })
            .FolderPath);

    [Fact]
    public async Task Sonarr_ReportsTheSeriesFolderAndEachDeduplicatedEpisodeFilePath()
    {
        var (series, client) = SonarrSeriesWithTwoFiles();

        var (input, location) = await new SonarrInventoryProvider(client).GetInputAsync(series, TvTestData.Now);

        Assert.True(input.InventoryComplete);
        Assert.Equal("/remote/tv/Sample Series", location.FolderPath);
        Assert.Equal(["/remote/tv/Sample Series/s01e01.mkv", null], location.FilePaths);
    }

    [Fact]
    public async Task Sonarr_SameFileIdWithTwoPaths_IsIncompleteAndKeepsOnlyTheFolder()
    {
        var (series, client) = SonarrSeriesWithTwoFiles();

        client.Files =
        [
            client.Files[0],
            client.Files[0] with
            {
                Path = "/remote/tv/Other/s01e01.mkv",
            },
            client.Files[1],
        ];

        var (input, location) = await new SonarrInventoryProvider(client).GetInputAsync(series, TvTestData.Now);

        Assert.False(input.InventoryComplete);
        Assert.Contains(input.SourceFindings, finding => finding.Code == "sonarr-series-incomplete");
        Assert.Equal("/remote/tv/Sample Series", location.FolderPath);
        Assert.Empty(location.FilePaths);
    }

    [Fact]
    public void Location_ToString_PrintsNoPath()
    {
        var text = new ArrStorageLocation("/remote/movies/Sample Film A", ["/remote/movies/Sample Film A/a.mkv"])
            .ToString();

        Assert.DoesNotContain("/remote", text, StringComparison.Ordinal);
        Assert.DoesNotContain("Sample Film", text, StringComparison.Ordinal);
    }

    private static (SonarrSeries Series, TvSonarrClient Client) SonarrSeriesWithTwoFiles()
    {
        var series = new SonarrSeries
        {
            Id = 1,
            Status = "ended",
            Path = "/remote/tv/Sample Series",
        };

        var client = new TvSonarrClient
        {
            Series = [series],
            Files =
            [
                new()
                {
                    Id = 10,
                    SeriesId = 1,
                    Size = 100,
                    DateAdded = TvTestData.Now.AddDays(-1),
                    Path = "/remote/tv/Sample Series/s01e01.mkv",
                },
                new()
                {
                    Id = 11,
                    SeriesId = 1,
                    Size = 200,
                    DateAdded = TvTestData.Now.AddDays(-1),
                },
            ],
            Episodes =
            [
                new()
                {
                    Id = 1,
                    SeriesId = 1,
                    SeasonNumber = 1,
                    EpisodeNumber = 1,
                    EpisodeFileId = 10,
                    HasFile = true,
                },
                new()
                {
                    Id = 2,
                    SeriesId = 1,
                    SeasonNumber = 1,
                    EpisodeNumber = 2,
                    EpisodeFileId = 11,
                    HasFile = true,
                },
            ],
        };

        return (series, client);
    }
}
