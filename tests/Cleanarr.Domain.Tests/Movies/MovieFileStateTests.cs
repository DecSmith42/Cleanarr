using Cleanarr.Domain.Movies;

namespace Cleanarr.Domain.Tests.Movies;

public sealed class MovieFileStateTests
{
    [Fact]
    public void Constructor_WithNoFile_AllowsNullSize()
    {
        var state = new MovieFileState
        {
            HasFile = false,
        };

        Assert.False(state.HasFile);
        Assert.Null(state.FileSizeBytes);
    }

    [Fact]
    public void Constructor_WithNegativeFileSize_Throws() =>
        Assert.Throws<ArgumentOutOfRangeException>(() => new MovieFileState
        {
            HasFile = true,
            FileSizeBytes = -1,
        });
}

public sealed class MovieReleaseInfoTests
{
    [Fact]
    public void HasAnyReleaseDate_WithNoDates_IsFalse()
    {
        var release = new MovieReleaseInfo();

        Assert.False(release.HasAnyReleaseDate);
    }

    [Theory]
    [InlineData(true, false, false, false)]
    [InlineData(false, true, false, false)]
    [InlineData(false, false, true, false)]
    [InlineData(false, false, false, true)]
    public void HasAnyReleaseDate_WithAnySingleDateSet_IsTrue(bool inCinemas, bool physical, bool digital, bool generic)
    {
        var now = DateTimeOffset.UtcNow;

        var release = new MovieReleaseInfo
        {
            InCinemasUtc = inCinemas
                ? now
                : null,
            PhysicalReleaseUtc = physical
                ? now
                : null,
            DigitalReleaseUtc = digital
                ? now
                : null,
            GenericReleaseDateUtc = generic
                ? now
                : null,
        };

        Assert.True(release.HasAnyReleaseDate);
    }
}
