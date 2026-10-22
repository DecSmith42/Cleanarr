using Cleanarr.Application.Radarr;
using Cleanarr.Domain.Movies;
using Cleanarr.Domain.Protection;
using Cleanarr.Domain.Scoring;
using Cleanarr.Radarr;

namespace Cleanarr.Application.Tests.Radarr;

public sealed class RadarrMovieMapperTests
{
    private static readonly DateTimeOffset Now = new(2026, 8, 3, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void MapFileState_WhenTheFileWasImportedAfterTheRecordWasCreated_UsesTheImportDate()
    {
        var file = RadarrMovieMapper.MapFileState(Movie(Now.AddYears(-3), Now.AddDays(-1)));

        Assert.Equal(Now.AddDays(-1), file.AddedUtc);
    }

    [Fact]
    public void MapFileState_WhenTheRecordWasCreatedAfterTheFileWasImported_UsesTheRecordDate()
    {
        var file = RadarrMovieMapper.MapFileState(Movie(Now.AddDays(-5), Now.AddYears(-1)));

        Assert.Equal(Now.AddDays(-5), file.AddedUtc);
    }

    [Fact]
    public void MapFileState_WhenTheFileImportDateIsUnknown_LeavesTheAddedDateUnknown()
    {
        var file = RadarrMovieMapper.MapFileState(Movie(Now.AddYears(-3), null));

        Assert.Null(file.AddedUtc);
    }

    [Fact]
    public void MapFileState_WhenRadarrReportsAFileWithoutFileDetails_LeavesTheAddedDateUnknown()
    {
        var file = RadarrMovieMapper.MapFileState(new()
        {
            Id = 1,
            Title = "Has File",
            TmdbId = 603,
            HasFile = true,
            Added = Now.AddYears(-3),
        });

        Assert.Null(file.AddedUtc);
    }

    [Fact]
    public void MapFileState_WhenTheRecordDateIsUnknown_LeavesTheAddedDateUnknown()
    {
        var file = RadarrMovieMapper.MapFileState(Movie(null, Now.AddYears(-1)));

        Assert.Null(file.AddedUtc);
    }

    [Fact]
    public void MapFileState_WithoutAFile_UsesTheRecordDate()
    {
        var file = RadarrMovieMapper.MapFileState(new()
        {
            Id = 1,
            Title = "No File",
            TmdbId = 603,
            Added = Now.AddYears(-3),
        });

        Assert.False(file.HasFile);
        Assert.Equal(Now.AddYears(-3), file.AddedUtc);
    }

    [Fact]
    public void MappedFileState_GivesARecentDownloadOfAnOldRecordTheRecentlyAddedGracePeriod()
    {
        var movie = Movie(Now.AddYears(-3), Now.AddDays(-1));

        var input = new MovieScoringInput
        {
            Identity = RadarrMovieMapper.TryMapIdentity(movie)!,
            Release = RadarrMovieMapper.MapRelease(movie),
            File = RadarrMovieMapper.MapFileState(movie),
            Watch = new(0, 0, null, Now.AddDays(-30), Now, Now),
        };

        var policy = new ScoringPolicyContext
        {
            PolicyVersion = 1,
            PostReleaseGracePeriod = TimeSpan.Zero,
            WatchLookbackWindow = TimeSpan.FromDays(30),
            DataFreshnessThreshold = TimeSpan.FromDays(1),
            RecentlyAddedGracePeriod = TimeSpan.FromDays(14),
            FreeSpaceBufferBytes = 0,
        };

        var result = new ProtectionEvaluator().Evaluate(input, policy, new(), Now);

        var finding = Assert.Single(result.Findings);
        Assert.Equal(ProtectionReason.RecentlyAddedGracePeriod, finding.Reason);
    }

    private static RadarrMovie Movie(DateTimeOffset? added, DateTimeOffset? fileImported) =>
        new()
        {
            Id = 1,
            Title = "Downloaded Late",
            TmdbId = 603,
            HasFile = true,
            Added = added,
            MovieFile = new()
            {
                Size = 1_000,
                DateAdded = fileImported,
            },
        };
}
