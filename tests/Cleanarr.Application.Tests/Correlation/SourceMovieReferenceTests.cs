using Cleanarr.Application.Correlation;

namespace Cleanarr.Application.Tests.Correlation;

public sealed class SourceMovieReferenceTests
{
    [Fact]
    public void Constructor_WithValidSourceId_Succeeds()
    {
        var reference = new SourceMovieReference
        {
            Source = MovieSource.Radarr,
            SourceId = "42",
        };

        Assert.Equal(MovieSource.Radarr, reference.Source);
        Assert.Equal("42", reference.SourceId);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void Constructor_WithEmptyOrWhitespaceSourceId_Throws(string sourceId) =>
        Assert.Throws<ArgumentException>(() => new SourceMovieReference
        {
            Source = MovieSource.Plex,
            SourceId = sourceId,
        });
}
