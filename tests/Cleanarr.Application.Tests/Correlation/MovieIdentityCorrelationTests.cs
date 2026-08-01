using Cleanarr.Application.Correlation;
using Cleanarr.Domain.Movies;

namespace Cleanarr.Application.Tests.Correlation;

public sealed class MovieIdentityCorrelationTests
{
    private static SourceMovieReference CreateReference() =>
        new()
        {
            Source = MovieSource.Tautulli,
            SourceId = "12345",
        };

    [Fact]
    public void Unresolved_HasNoIdentity()
    {
        var correlation = MovieIdentityCorrelation.Unresolved(CreateReference());

        Assert.Equal(CorrelationConfidence.Unresolved, correlation.Confidence);
        Assert.Null(correlation.Identity);
    }

    [Theory]
    [InlineData(CorrelationConfidence.Confirmed)]
    [InlineData(CorrelationConfidence.LowConfidenceFallback)]
    public void Resolved_WithResolvedConfidence_CarriesTheIdentity(CorrelationConfidence confidence)
    {
        var identity = new MovieIdentity
        {
            TmdbId = 1,
        };

        var correlation = MovieIdentityCorrelation.Resolved(CreateReference(), identity, confidence);

        Assert.Same(identity, correlation.Identity);
        Assert.Equal(confidence, correlation.Confidence);
    }

    [Fact]
    public void Resolved_WithUnresolvedConfidence_Throws()
    {
        var identity = new MovieIdentity
        {
            TmdbId = 1,
        };

        Assert.Throws<ArgumentException>(() =>
            MovieIdentityCorrelation.Resolved(CreateReference(), identity, CorrelationConfidence.Unresolved));
    }

    [Fact]
    public void Resolved_WithNullIdentity_Throws() =>
        Assert.Throws<ArgumentNullException>(() =>
            MovieIdentityCorrelation.Resolved(CreateReference(), null!, CorrelationConfidence.Confirmed));
}
