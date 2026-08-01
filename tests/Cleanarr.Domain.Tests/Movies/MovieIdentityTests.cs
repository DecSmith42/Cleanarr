using Cleanarr.Domain.Movies;

namespace Cleanarr.Domain.Tests.Movies;

public sealed class MovieIdentityTests
{
    [Fact]
    public void Constructor_WithValidValues_SetsProperties()
    {
        var identity = new MovieIdentity
        {
            TmdbId = 454640,
            ImdbId = "tt1234567",
            RadarrId = 2,
            PlexRatingKey = "12345",
        };

        Assert.Equal(454640, identity.TmdbId);
        Assert.Equal("tt1234567", identity.ImdbId);
        Assert.Equal(2, identity.RadarrId);
        Assert.Equal("12345", identity.PlexRatingKey);
    }

    [Fact]
    public void Constructor_WithOnlyTmdbId_LeavesOptionalIdentifiersNull()
    {
        var identity = new MovieIdentity
        {
            TmdbId = 1,
        };

        Assert.Null(identity.ImdbId);
        Assert.Null(identity.RadarrId);
        Assert.Null(identity.PlexRatingKey);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void Constructor_WithNonPositiveTmdbId_Throws(int tmdbId) =>
        Assert.Throws<ArgumentOutOfRangeException>(() => new MovieIdentity
        {
            TmdbId = tmdbId,
        });

    [Theory]
    [InlineData("1234567")]
    [InlineData("tt")]
    [InlineData("ttabc")]
    [InlineData(" ")]
    public void Constructor_WithInvalidImdbId_Throws(string imdbId) =>
        Assert.Throws<ArgumentException>(() => new MovieIdentity
        {
            TmdbId = 1,
            ImdbId = imdbId,
        });

    [Theory]
    [InlineData(0)]
    [InlineData(-5)]
    public void Constructor_WithNonPositiveRadarrId_Throws(int radarrId) =>
        Assert.Throws<ArgumentOutOfRangeException>(() => new MovieIdentity
        {
            TmdbId = 1,
            RadarrId = radarrId,
        });

    [Fact]
    public void Constructor_WithWhitespacePlexRatingKey_Throws() =>
        Assert.Throws<ArgumentException>(() => new MovieIdentity
        {
            TmdbId = 1,
            PlexRatingKey = "   ",
        });
}
