using Cleanarr.Domain.Eligibility;
using Cleanarr.Domain.Movies;

namespace Cleanarr.Domain.Tests.Eligibility;

public sealed class EligibilityEvaluatorTests
{
    private static readonly DateTimeOffset AsOfUtc = new(2024, 6, 15, 0, 0, 0, TimeSpan.Zero);

    private readonly EligibilityEvaluator _evaluator = new();

    private static MovieScoringInput CreateInput(MovieFileState file, MovieReleaseInfo release) =>
        new()
        {
            Identity = new()
            {
                TmdbId = 1,
            },
            Release = release,
            File = file,
        };

    private static MovieFileState HasFile() =>
        new()
        {
            HasFile = true,
        };

    private static MovieFileState NoFile() =>
        new()
        {
            HasFile = false,
        };

    [Fact]
    public void Evaluate_WithFileAndPastDigitalRelease_IsEligible()
    {
        var release = new MovieReleaseInfo
        {
            DigitalReleaseUtc = AsOfUtc.AddDays(-30),
        };

        var result = _evaluator.Evaluate(CreateInput(HasFile(), release), AsOfUtc);

        Assert.True(result.IsEligible);
        Assert.Empty(result.Findings);
    }

    [Fact]
    public void Evaluate_WithNoFile_IsIneligibleWithNoFileReason()
    {
        var release = new MovieReleaseInfo
        {
            DigitalReleaseUtc = AsOfUtc.AddDays(-30),
        };

        var result = _evaluator.Evaluate(CreateInput(NoFile(), release), AsOfUtc);

        Assert.False(result.IsEligible);
        Assert.Contains(result.Findings, f => f.Reason == EligibilityReason.NoFile);
    }

    [Fact]
    public void Evaluate_WithNoReleaseDateAtAll_IsIneligibleWithUnreleasedReason()
    {
        var result = _evaluator.Evaluate(CreateInput(HasFile(), new()), AsOfUtc);

        Assert.False(result.IsEligible);
        Assert.Contains(result.Findings, f => f.Reason == EligibilityReason.Unreleased);
    }

    [Fact]
    public void Evaluate_WithOnlyCinemaDate_IsIneligibleWithUnreleasedReason()
    {
        // Theatrical-only release info is intentionally excluded from the effective-release fallback chain
        // (digital -> physical -> generic), since a cinema release does not imply a file worth keeping.
        var release = new MovieReleaseInfo
        {
            InCinemasUtc = AsOfUtc.AddDays(-30),
        };

        var result = _evaluator.Evaluate(CreateInput(HasFile(), release), AsOfUtc);

        Assert.False(result.IsEligible);
        Assert.Contains(result.Findings, f => f.Reason == EligibilityReason.Unreleased);
    }

    [Fact]
    public void Evaluate_WithFutureDigitalRelease_IsIneligibleWithUnreleasedReason()
    {
        var release = new MovieReleaseInfo
        {
            DigitalReleaseUtc = AsOfUtc.AddDays(1),
        };

        var result = _evaluator.Evaluate(CreateInput(HasFile(), release), AsOfUtc);

        Assert.False(result.IsEligible);
        Assert.Contains(result.Findings, f => f.Reason == EligibilityReason.Unreleased);
    }

    [Fact]
    public void Evaluate_WithReleaseExactlyAtAsOfUtc_IsEligible()
    {
        var release = new MovieReleaseInfo
        {
            DigitalReleaseUtc = AsOfUtc,
        };

        var result = _evaluator.Evaluate(CreateInput(HasFile(), release), AsOfUtc);

        Assert.True(result.IsEligible);
    }

    [Fact]
    public void Evaluate_WithNoDigitalButPastPhysicalRelease_IsEligible()
    {
        var release = new MovieReleaseInfo
        {
            DigitalReleaseUtc = null,
            PhysicalReleaseUtc = AsOfUtc.AddDays(-10),
        };

        var result = _evaluator.Evaluate(CreateInput(HasFile(), release), AsOfUtc);

        Assert.True(result.IsEligible);
    }

    [Fact]
    public void Evaluate_WithOnlyFutureGenericRelease_IsIneligibleWithUnreleasedReason()
    {
        var release = new MovieReleaseInfo
        {
            GenericReleaseDateUtc = AsOfUtc.AddDays(5),
        };

        var result = _evaluator.Evaluate(CreateInput(HasFile(), release), AsOfUtc);

        Assert.False(result.IsEligible);
        Assert.Contains(result.Findings, f => f.Reason == EligibilityReason.Unreleased);
    }

    [Fact]
    public void Evaluate_PrefersDigitalOverPhysicalWhenBothPresent()
    {
        // Physical release is in the future but digital (which takes priority) is in the past, so the
        // movie must be eligible.
        var release = new MovieReleaseInfo
        {
            DigitalReleaseUtc = AsOfUtc.AddDays(-1),
            PhysicalReleaseUtc = AsOfUtc.AddDays(30),
        };

        var result = _evaluator.Evaluate(CreateInput(HasFile(), release), AsOfUtc);

        Assert.True(result.IsEligible);
    }

    [Fact]
    public void Evaluate_WithNoFileAndUnreleased_ReturnsBothFindings()
    {
        var result = _evaluator.Evaluate(CreateInput(NoFile(), new()), AsOfUtc);

        Assert.False(result.IsEligible);
        Assert.Equal(2, result.Findings.Count);
        Assert.Contains(result.Findings, f => f.Reason == EligibilityReason.NoFile);
        Assert.Contains(result.Findings, f => f.Reason == EligibilityReason.Unreleased);
    }

    [Fact]
    public void Evaluate_WithNullInput_Throws() =>
        Assert.Throws<ArgumentNullException>(() => _evaluator.Evaluate(null!, AsOfUtc));
}
