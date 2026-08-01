using Cleanarr.Application.Correlation;
using Cleanarr.Application.Protection;
using Cleanarr.Domain.Movies;
using Cleanarr.Domain.Protection;
using Cleanarr.Domain.Scoring;

namespace Cleanarr.Application.Tests.Protection;

public sealed class MovieProtectionEvaluatorTests
{
    private static readonly DateTimeOffset AsOfUtc = new(2024, 6, 15, 0, 0, 0, TimeSpan.Zero);

    private readonly MovieProtectionEvaluator _evaluator = new(new ProtectionEvaluator());

    private static SourceMovieReference CreateReference() =>
        new()
        {
            Source = MovieSource.Radarr,
            SourceId = "99",
        };

    private static ScoringPolicyContext CreatePolicy() =>
        new()
        {
            PolicyVersion = 1,
            PostReleaseGracePeriod = TimeSpan.FromDays(30),
            WatchLookbackWindow = TimeSpan.FromDays(365),
            DataFreshnessThreshold = TimeSpan.FromDays(7),
            RecentlyAddedGracePeriod = TimeSpan.FromDays(14),
            FreeSpaceBufferBytes = 0,
        };

    private static MovieScoringInput CreateUnprotectedInput(int tmdbId = 1) =>
        new()
        {
            Identity = new()
            {
                TmdbId = tmdbId,
            },
            Release = new()
            {
                DigitalReleaseUtc = AsOfUtc.AddYears(-2),
            },
            File = new()
            {
                HasFile = true,
                AddedUtc = AsOfUtc.AddYears(-1),
            },
            Watch = new(3, 2, AsOfUtc.AddDays(-5), AsOfUtc.AddDays(-365), AsOfUtc, AsOfUtc),
        };

    [Fact]
    public void Evaluate_WithUnresolvedCorrelation_IsProtectedWithUnresolvedIdentity()
    {
        var correlation = MovieIdentityCorrelation.Unresolved(CreateReference());

        var result = _evaluator.Evaluate(correlation, null, CreatePolicy(), new(), AsOfUtc);

        Assert.True(result.IsProtected);
        Assert.Single(result.Findings);
        Assert.Equal(ProtectionReason.UnresolvedIdentity, result.Findings[0].Reason);
    }

    [Fact]
    public void Evaluate_WithConfirmedCorrelationAndNoDomainFindings_IsNotProtected()
    {
        var identity = new MovieIdentity
        {
            TmdbId = 1,
        };

        var correlation =
            MovieIdentityCorrelation.Resolved(CreateReference(), identity, CorrelationConfidence.Confirmed);

        var result = _evaluator.Evaluate(correlation, CreateUnprotectedInput(), CreatePolicy(), new(), AsOfUtc);

        Assert.False(result.IsProtected);
        Assert.Empty(result.Findings);
    }

    [Fact]
    public void Evaluate_WithLowConfidenceFallback_IsProtectedWithAmbiguousCorrelation()
    {
        var identity = new MovieIdentity
        {
            TmdbId = 1,
        };

        var correlation = MovieIdentityCorrelation.Resolved(
            CreateReference(),
            identity,
            CorrelationConfidence.LowConfidenceFallback);

        var result = _evaluator.Evaluate(correlation, CreateUnprotectedInput(), CreatePolicy(), new(), AsOfUtc);

        Assert.True(result.IsProtected);
        Assert.Single(result.Findings);
        Assert.Equal(ProtectionReason.AmbiguousCorrelation, result.Findings[0].Reason);
    }

    [Fact]
    public void Evaluate_WithLowConfidenceFallbackAndDomainFinding_MergesBothFindings()
    {
        var identity = new MovieIdentity
        {
            TmdbId = 42,
        };

        var correlation = MovieIdentityCorrelation.Resolved(
            CreateReference(),
            identity,
            CorrelationConfidence.LowConfidenceFallback);

        var protectionPolicy = new ProtectionPolicy
        {
            AllowlistedMovieTmdbIds = [42],
        };

        var result = _evaluator.Evaluate(correlation,
            CreateUnprotectedInput(42),
            CreatePolicy(),
            protectionPolicy,
            AsOfUtc);

        Assert.True(result.IsProtected);
        Assert.Equal(2, result.Findings.Count);
        Assert.Contains(result.Findings, f => f.Reason == ProtectionReason.AmbiguousCorrelation);
        Assert.Contains(result.Findings, f => f.Reason == ProtectionReason.AllowlistedMovie);
    }

    [Fact]
    public void Evaluate_WithConfirmedCorrelationAndDomainFinding_ReturnsOnlyDomainFinding()
    {
        var identity = new MovieIdentity
        {
            TmdbId = 42,
        };

        var correlation =
            MovieIdentityCorrelation.Resolved(CreateReference(), identity, CorrelationConfidence.Confirmed);

        var protectionPolicy = new ProtectionPolicy
        {
            AllowlistedMovieTmdbIds = [42],
        };

        var result = _evaluator.Evaluate(correlation,
            CreateUnprotectedInput(42),
            CreatePolicy(),
            protectionPolicy,
            AsOfUtc);

        Assert.True(result.IsProtected);
        Assert.Single(result.Findings);
        Assert.Equal(ProtectionReason.AllowlistedMovie, result.Findings[0].Reason);
    }

    [Fact]
    public void Evaluate_WithResolvedCorrelationAndNullInput_Throws()
    {
        var identity = new MovieIdentity
        {
            TmdbId = 1,
        };

        var correlation =
            MovieIdentityCorrelation.Resolved(CreateReference(), identity, CorrelationConfidence.Confirmed);

        Assert.Throws<ArgumentException>(() => _evaluator.Evaluate(correlation, null, CreatePolicy(), new(), AsOfUtc));
    }

    [Fact]
    public void Evaluate_WithNullCorrelation_Throws() =>
        Assert.Throws<ArgumentNullException>(() =>
            _evaluator.Evaluate(null!, CreateUnprotectedInput(), CreatePolicy(), new(), AsOfUtc));

    [Fact]
    public void Constructor_WithNullDomainEvaluator_Throws() =>
        Assert.Throws<ArgumentNullException>(() => new MovieProtectionEvaluator(null!));
}
