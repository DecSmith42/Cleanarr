using Cleanarr.Domain.Eligibility;

namespace Cleanarr.Domain.Tests.Eligibility;

public sealed class EligibilityResultTests
{
    [Fact]
    public void Eligible_HasNoFindings()
    {
        var result = EligibilityResult.Eligible();

        Assert.True(result.IsEligible);
        Assert.Empty(result.Findings);
    }

    [Fact]
    public void Ineligible_WithFindings_IsNotEligible()
    {
        var finding = new EligibilityFinding
        {
            Reason = EligibilityReason.NoFile,
            Explanation = "No file on disk.",
        };

        var result = EligibilityResult.Ineligible(finding);

        Assert.False(result.IsEligible);
        Assert.Single(result.Findings);
        Assert.Equal(EligibilityReason.NoFile, result.Findings[0].Reason);
    }

    [Fact]
    public void Ineligible_WithNoFindings_Throws() =>
        Assert.Throws<ArgumentException>(() => EligibilityResult.Ineligible());
}
